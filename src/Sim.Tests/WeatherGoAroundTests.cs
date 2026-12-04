using AtcSim.Sim.Data;

namespace AtcSim.Sim.Tests;

/// <summary>
/// 不是管制員造成的重飛（風切、到決斷點看不到跑道）：遊戲沒模擬天氣，用亂數代替。
/// 不扣分；同一刻管制員造成的原因也成立時算管制員的；只發生在第一次進場。
/// </summary>
public class WeatherGoAroundTests
{
    private static readonly DataCatalog Catalog = DataCatalog.LoadEmbedded();
    private static readonly AirportData Airport = Catalog.Airports["ZKES"];
    private static readonly Runway Rwy = Airport.Runways[0];
    private static readonly AircraftType B738 = Catalog.AircraftTypes["B738"];
    private static readonly PilotModel Pilot = Catalog.Pilot.WithMistakes(0);

    private static Aircraft OnCenterline(World world, string callsign, double alongNm)
    {
        var a = new Aircraft(callsign, B738, Rwy.Threshold.Move(Rwy.CourseDeg + 180, alongNm), Rwy.CourseDeg,
            Math.Min(3000, Ils.GlidepathFt(Rwy, alongNm) - 400), 160);
        world.Add(a);
        return a;
    }

    private static void AdvanceUntil(World world, Func<bool> done, double maxSec)
    {
        double end = world.TimeSeconds + maxSec;
        while (!done())
        {
            Assert.True(world.TimeSeconds < end, "timed out; events: "
                + string.Join(", ", world.Events.Select(e => $"{e.Tick * World.TickSeconds:0}s {e.Kind} {e.Callsign} {e.Detail}")));
            world.Advance(World.TickSeconds);
        }
    }

    /// <summary>許可進場，跑道能給就許可落地，直到落地或重飛。</summary>
    private static SimEvent FlyApproach(World world, Aircraft a)
    {
        int seen = world.Events.Count;
        world.Issue(new ClearedApproach(a.Callsign, Rwy.Id));
        bool cleared = false;
        AdvanceUntil(world, () =>
        {
            if (!cleared && SpecialCommands.IsAvailable(world, a, SpecialCommand.ClearedToLand))
            {
                world.Issue(new ClearedToLand(a.Callsign, Rwy.Id));
                cleared = true;
            }

            return world.Events.Skip(seen).Any(e => e.Callsign == a.Callsign && e.Kind is SimEventKind.Landed or SimEventKind.GoAround);
        }, 600);
        return world.Events.Skip(seen).First(e => e.Callsign == a.Callsign && e.Kind is SimEventKind.Landed or SimEventKind.GoAround);
    }

    [Fact]
    public void Windshear_on_short_final_costs_nothing_and_happens_only_on_the_first_approach()
    {
        var world = new World(Airport, Pilot, seed: 1);
        var a = OnCenterline(world, "WX1", 10);
        world.PlanGoAround("WX1", RandomGoAroundReason.Windshear);

        var first = FlyApproach(world, a);
        Assert.Equal((SimEventKind.GoAround, "windshear"), (first.Kind, first.Detail));
        Assert.InRange(Ils.AlongTrackNm(Rwy, a.Position), 1.2, 1.5);
        Assert.Contains(world.Radio, m => m.Callsign == "WX1" && m.Text.StartsWith("Going around, windshear"));
        Assert.Equal(0, world.Score);

        // 帶回五邊：先背台飛到延長線旁 12 海浬外，再 30° 切入。這次要落得了地。
        var gate = Rwy.Threshold.Move(Rwy.CourseDeg + 180, 12).Move(Rwy.CourseDeg + 90, 3);
        AdvanceUntil(world, () =>
        {
            if ((long)(world.TimeSeconds * 4) % 40 == 0)
            {
                world.Issue(new Transmit("WX1", HeadingDeg: Math.Round(a.Position.BearingTo(gate) / 5) * 5, AltitudeFt: 3000, SpeedKt: 180));
            }

            return Vec2.Distance(a.Position, gate) < 1.5;
        }, 900);
        world.Issue(new Transmit("WX1", HeadingDeg: Heading.Normalize(Rwy.CourseDeg - 30)));
        world.Advance(10);

        var second = FlyApproach(world, a);
        Assert.Equal(SimEventKind.Landed, second.Kind);
        Assert.Equal(10, world.Score);
    }

    [Fact]
    public void A_controller_caused_reason_at_the_same_moment_is_still_scored_as_the_controllers()
    {
        // 決斷點上沒有落地許可，同時也看不到跑道：不能讓天氣替管制員的失誤免扣分。
        var world = new World(Airport, Pilot, seed: 1);
        var a = OnCenterline(world, "WX1", 8);
        world.PlanGoAround("WX1", RandomGoAroundReason.RunwayNotInSight);
        world.Issue(new ClearedApproach("WX1", Rwy.Id));
        AdvanceUntil(world, () => world.Events.Any(e => e.Kind == SimEventKind.GoAround), 600);

        var goAround = Assert.Single(world.Events, e => e.Kind == SimEventKind.GoAround);
        Assert.Equal("no landing clearance", goAround.Detail);
        Assert.True(world.Score < 0);
    }

    [Fact]
    public void Runway_not_in_sight_happens_at_the_decision_point_even_when_cleared_to_land()
    {
        var world = new World(Airport, Pilot, seed: 1);
        var a = OnCenterline(world, "WX1", 8);
        world.PlanGoAround("WX1", RandomGoAroundReason.RunwayNotInSight);

        var e = FlyApproach(world, a);
        Assert.Equal((SimEventKind.GoAround, "runway not in sight"), (e.Kind, e.Detail));
        Assert.True(a.Pilot.Landing is null, "the landing clearance is void after the go-around");
        Assert.InRange(Ils.AlongTrackNm(Rwy, a.Position), 0.3, Ils.DecisionDistanceNm);
        Assert.Equal(0, world.Score);
    }
}
