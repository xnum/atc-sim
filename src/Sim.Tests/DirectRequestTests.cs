using AtcSim.Sim.Data;
using Xunit.Abstractions;

namespace AtcSim.Sim.Tests;

/// <summary>
/// 飛行員要求直飛（docs/design.md「到場程序」）：照程序飛到三邊、直飛四邊點能少飛一段時開口要。
/// 批准就是平常的直飛；直飛下去要真的飛得下來，不然玩家批准了反而重飛。不理它也沒事，它照程序飛、不再問。
/// </summary>
public class DirectRequestTests(ITestOutputHelper output)
{
    private static readonly DataCatalog Catalog = DataCatalog.LoadEmbedded();
    private static readonly AirportData Airport = Catalog.Airports["ZKES"];
    private static readonly Runway Rwy = Airport.Runways[0];

    private static Vec2 FixPos(string name) => Airport.Fixes.First(f => f.Name == name).Pos;

    /// <summary>照程序飛的到場機，從程序第一個點開始，用那一點公告的高度、速度。</summary>
    private static Aircraft AtEntry(string starName, string type = "B738", bool checksIn = false)
    {
        var star = Airport.Stars.Single(s => s.Name == starName);
        var route = star.Fixes.Select(f => new RoutePoint(f.Fix, FixPos(f.Fix), f.AltFt, f.SpeedKt)).ToList();
        var t = Catalog.AircraftTypes[type];
        return new Aircraft("KTR1", t, route[0].Pos, route[0].Pos.BearingTo(route[1].Pos), route[0].AltFt!.Value,
            Math.Min(route[0].SpeedKt!.Value, t.MaxSpeedKt - Aircraft.VmoMarginKt), route) { Procedure = star.Name, ChecksIn = checksIn };
    }

    private static World NewWorld(Aircraft aircraft, bool planned = true)
    {
        var world = new World(Airport, Catalog.Pilot.WithMistakes(0), seed: 1);
        world.Add(aircraft);
        if (planned)
        {
            world.PlanDirectRequest(aircraft.Callsign);
        }

        return world;
    }

    private static List<RadioMessage> Requests(World world) => world.Radio.Where(m => m.Text.Contains("request direct")).ToList();

    private static void RunUntil(World world, Func<bool> done, double maxSec)
    {
        double end = world.TimeSeconds + maxSec;
        while (!done() && world.TimeSeconds < end)
        {
            world.Advance(World.TickSeconds);
        }
    }

    public static TheoryData<string> Stars() => new(Airport.Stars.Select(s => s.Name));

    [Theory]
    [MemberData(nameof(Stars))]
    public void It_asks_once_on_the_downwind_and_only_where_the_shortcut_saves_real_distance(string starName)
    {
        // HOLMA1A 的三邊約 8 海浬，直飛四邊的 BALDA 少飛約 3.5 海浬；MIRRA1A、TALON1A 直飛四邊只少 1–2 海浬，SENDA1A 本來就直進。
        var aircraft = AtEntry(starName);
        var world = NewWorld(aircraft);
        string? nextWhenAsked = null;
        RunUntil(world, () =>
        {
            if (nextWhenAsked is null && Requests(world).Count > 0)
            {
                nextWhenAsked = aircraft.NextFix?.Name;
            }

            return aircraft.RouteComplete;
        }, 1800);

        Assert.True(aircraft.RouteComplete);
        var requests = Requests(world);
        if (starName == "HOLMA1A")
        {
            var request = Assert.Single(requests);
            Assert.EndsWith("request direct BALDA", request.Text);
            Assert.Equal("HOLMA", nextWhenAsked); // 在三邊上（GENTA 之後）問；程序前段還高還遠，不問
        }
        else
        {
            Assert.Empty(requests);
        }
    }

    [Theory]
    [InlineData("B738", false)]
    [InlineData("AT76", false)]
    [InlineData("A333", false)]
    [InlineData("B738", true)]
    [InlineData("AT76", true)]
    [InlineData("A333", true)]
    public void Approving_the_request_gets_it_down_and_landed_sooner(string type, bool approachFirst)
    {
        // 批准（直飛 BALDA）後許可進場，或已經許可進場、照公告路線飛時才問：都要在路線高度上飛得下來、落地，比照程序飛完早到。
        double Fly(bool approve)
        {
            var aircraft = AtEntry("HOLMA1A", type);
            var world = NewWorld(aircraft);
            if (approachFirst)
            {
                world.Issue(new ClearedApproach("KTR1", Rwy.Id));
            }

            RunUntil(world, () => Requests(world).Count > 0 && world.FrequencyIdle, 1800);
            Assert.Single(Requests(world));
            if (approve)
            {
                world.Issue(new ProceedDirect("KTR1", "BALDA"));
                world.Advance(15);
            }

            if (!approachFirst)
            {
                world.Issue(new ClearedApproach("KTR1", Rwy.Id));
            }

            world.Issue(new ClearedToLand("KTR1", Rwy.Id));
            var finor = (Nm: double.MaxValue, Alt: 0.0);
            RunUntil(world, () =>
            {
                double d = Vec2.Distance(aircraft.Position, FixPos("FINOR"));
                if (d < finor.Nm)
                {
                    finor = (d, aircraft.AltitudeFt);
                }

                return world.Events.Any(e => e.Kind is SimEventKind.Landed or SimEventKind.GoAround);
            }, 1800);

            Assert.DoesNotContain(world.Events, e => e.Kind == SimEventKind.GoAround);
            Assert.Contains(world.Events, e => e.Kind == SimEventKind.Landed);
            Assert.DoesNotContain(world.Radio, m => m.Text.Contains("unable") || m.Text.Contains("request lower"));
            Assert.True(finor.Nm < 1.5 && Math.Abs(finor.Alt - 3000) <= 200, $"FINOR: {finor.Nm:F2} nm, {finor.Alt:F0} ft");
            Assert.Single(Requests(world)); // 不理它、照程序飛的也不會再問
            return world.TimeSeconds;
        }

        double approved = Fly(true), ignored = Fly(false);
        output.WriteLine($"{type} approach first {approachFirst}: approved {approved / 60:F1} min, ignored {ignored / 60:F1} min");
        Assert.True(ignored - approved > 30, $"saved only {ignored - approved:F0} s");
    }

    [Theory]
    [InlineData(TrafficLevel.Light)]
    [InlineData(TrafficLevel.Medium)]
    [InlineData(TrafficLevel.Heavy)]
    public void In_a_game_about_half_the_arrivals_from_behind_the_runway_ask_and_nobody_else_does(TrafficLevel level)
    {
        // 交通產生器自己排：每架都抽，但只有 HOLMA1A 的會開口。管制員只回報到、不管別的，一小時、五個種子。
        int asked = 0, holma = 0;
        for (int seed = 1; seed <= 5; seed++)
        {
            var world = World.WithTraffic(Catalog, "ZKES", level, seed, Catalog.Pilot.WithMistakes(0));
            var seen = new HashSet<string>();
            while (world.TimeSeconds < 3600)
            {
                foreach (var a in world.Aircraft.Where(a => a.Pilot.CheckInUnanswered && a.Pilot.HasQueued == false))
                {
                    world.Issue(new AcknowledgeCheckIn(a.Callsign));
                }

                foreach (var a in world.Aircraft.Where(a => a.Procedure == "HOLMA1A"))
                {
                    seen.Add(a.Callsign);
                }

                world.Advance(World.TickSeconds);
            }

            var requests = Requests(world);
            Assert.All(requests, m => Assert.EndsWith("request direct BALDA", m.Text));
            Assert.Equal(requests.Count, requests.Select(m => m.Callsign).Distinct().Count());
            Assert.All(requests, m => Assert.Contains(m.Callsign, seen));
            asked += requests.Count;
            holma += seen.Count;
        }

        output.WriteLine($"{level}: {asked} requests in 5 hours ({asked / 5.0:F1}/h), {holma} HOLMA1A arrivals");
        Assert.InRange(asked, holma * 0.2, holma * 0.8);
    }

    [Fact]
    public void An_aircraft_not_planned_to_ask_never_asks()
    {
        var aircraft = AtEntry("HOLMA1A");
        var world = NewWorld(aircraft, planned: false);
        RunUntil(world, () => aircraft.RouteComplete, 1800);
        Assert.True(aircraft.RouteComplete);
        Assert.Empty(Requests(world));
    }

    [Fact]
    public void Once_the_controller_has_vectored_it_it_does_not_ask_even_back_on_the_procedure()
    {
        // 管制員動過它的路線，就是在排它；回到程序上也不再自己要捷徑。
        var aircraft = AtEntry("HOLMA1A");
        var world = NewWorld(aircraft);
        world.Issue(new Transmit("KTR1", HeadingDeg: 200));
        world.Advance(20);
        world.Issue(new ResumeOwnNavigation("KTR1"));
        RunUntil(world, () => aircraft.RouteComplete, 1800);
        Assert.True(aircraft.RouteComplete);
        Assert.Empty(Requests(world));
    }

    [Fact]
    public void It_waits_for_its_check_in_to_be_answered_before_asking()
    {
        // 報到還沒人回，不提別的要求；回了（radar contact）才問。
        var aircraft = AtEntry("HOLMA1A", checksIn: true);
        var world = NewWorld(aircraft);
        RunUntil(world, () => aircraft.NextFix?.Name == "HOLMA", 1800);
        Assert.True(aircraft.Pilot.CheckInUnanswered);
        // 在三邊上再叫一次報到之前（約一分鐘），頻率空著也不問。
        int CheckIns() => world.Radio.Count(m => m.Text.StartsWith("Kestrel Approach"));
        int before = CheckIns();
        RunUntil(world, () => CheckIns() > before, 120);
        Assert.True(CheckIns() > before);
        Assert.Empty(Requests(world));

        world.Issue(new AcknowledgeCheckIn("KTR1")); // radar contact
        RunUntil(world, () => Requests(world).Count > 0, 60);
        Assert.Single(Requests(world));
    }
}
