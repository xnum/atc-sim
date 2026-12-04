using AtcSim.Sim.Data;

namespace AtcSim.Sim.Tests;

/// <summary>
/// 油量：每架到場機有一個「從進來起還能飛幾分鐘」的預算。讓它等太久，先喊 MINIMUM FUEL（告知，不扣分），
/// 再等就喊 MAYDAY FUEL，變成緊急機（−30，之後插隊照扣）。這是懲罰「一直叫飛機等卻不處理」的機制。
/// </summary>
public class FuelTests
{
    private static readonly DataCatalog Catalog = DataCatalog.LoadEmbedded();
    private static readonly AirportData Airport = Catalog.Airports["ZKES"];
    private static readonly Runway Rwy = Airport.Runways[0];
    private static readonly AircraftType B738 = Catalog.AircraftTypes["B738"];
    private static readonly PilotModel Pilot = Catalog.Pilot.WithMistakes(0);

    private static Aircraft Add(World world, Aircraft a)
    {
        world.Add(a);
        return a;
    }

    /// <summary>在延長線上、下滑道下方 400 呎平飛，許可進場後從下方截獲。</summary>
    private static Aircraft OnCenterline(World world, string callsign, double alongNm) =>
        Add(world, new Aircraft(callsign, B738, Rwy.Threshold.Move(Rwy.CourseDeg + 180, alongNm), Rwy.CourseDeg,
            Math.Min(3000, Ils.GlidepathFt(Rwy, alongNm) - 400), 160));

    private static void AdvanceUntil(World world, Func<bool> done, double maxSec)
    {
        double end = world.TimeSeconds + maxSec;
        while (!done())
        {
            Assert.True(world.TimeSeconds < end, "timed out; events: "
                + string.Join(", ", world.Events.Select(e => $"{e.Tick * World.TickSeconds:0}s {e.Kind} {e.Callsign} {e.Other} {e.Detail}")));
            world.Advance(World.TickSeconds);
        }
    }

    /// <summary>許可進場，跑道能給就許可落地，直到這幾架都落地。</summary>
    private static void LandInOrder(World world, params string[] callsigns)
    {
        foreach (string c in callsigns)
        {
            world.Issue(new ClearedApproach(c, Rwy.Id));
        }

        var cleared = new HashSet<string>();
        AdvanceUntil(world, () =>
        {
            foreach (var a in world.Aircraft.Where(a => callsigns.Contains(a.Callsign) && !cleared.Contains(a.Callsign)))
            {
                if (SpecialCommands.IsAvailable(world, a, SpecialCommand.ClearedToLand))
                {
                    world.Issue(new ClearedToLand(a.Callsign, Rwy.Id));
                    cleared.Add(a.Callsign);
                }
            }

            return world.Events.Count(e => e.Kind == SimEventKind.Landed && callsigns.Contains(e.Callsign)) == callsigns.Length;
        }, 900);
    }

    [Fact]
    public void Minimum_fuel_is_a_free_warning_and_mayday_fuel_costs_points()
    {
        var world = new World(Airport, Pilot, seed: 1);
        var a = Add(world, new Aircraft("FUL1", B738, new Vec2(-20, 20), 90, 9000, 250));
        world.SetFuel("FUL1", minimumFuelAtSec: 10, maydayAtSec: 40);

        world.Advance(20);
        Assert.True(a.MinimumFuel);
        Assert.Null(a.Emergency);
        Assert.Contains(world.Radio, m => m is { Callsign: "FUL1", Speaker: Speaker.Pilot } && m.Text.EndsWith("MINIMUM FUEL"));
        Assert.Equal(0, world.Score);

        world.Advance(30);
        Assert.Equal(EmergencyReason.Fuel, a.Emergency?.Reason);
        Assert.Contains(world.Radio, m => m.Callsign == "FUL1" && m.Text.StartsWith("MAYDAY MAYDAY MAYDAY FUEL"));
        Assert.True(world.Score < 0, "running an aircraft out of fuel is the controller's fault and has to cost points");
    }

    [Fact]
    public void An_aircraft_on_the_localizer_waits_and_declares_after_a_go_around()
    {
        // 已對準的快落地了，喊了也沒有要管制員做的；但重飛之後又要等，那時才喊。不是一次性取消（和隨機的緊急不同）。
        var world = new World(Airport, Pilot, seed: 1);
        var a = OnCenterline(world, "FUL1", 10);
        world.Issue(new ClearedApproach("FUL1", Rwy.Id));
        AdvanceUntil(world, () => a.LocalizerCaptured, 60);
        world.SetFuel("FUL1", minimumFuelAtSec: world.TimeSeconds + 1, maydayAtSec: world.TimeSeconds + 2);
        world.Advance(30);
        Assert.False(a.MinimumFuel);
        Assert.Null(a.Emergency);

        world.Issue(new GoAround("FUL1"));
        AdvanceUntil(world, () => a.Emergency is not null, 30);
        Assert.Equal(EmergencyReason.Fuel, a.Emergency!.Reason);
    }

    [Fact]
    public void A_fuel_emergency_can_join_another_and_landing_it_first_is_not_a_cut_in()
    {
        // 隨機的緊急同時只會有一架，油量不足不受這個限制：它是管制員自己造成的。
        // 兩架都在緊急時先落哪一架是管制員的判斷，不算讓別人插隊。
        var world = new World(Airport, Pilot, seed: 1);
        Add(world, new Aircraft("EMG1", B738, Rwy.Threshold.Move(Rwy.CourseDeg + 90, 20), Rwy.CourseDeg + 90, 8000, 250));
        OnCenterline(world, "FUL1", 12);
        world.DeclareEmergency("EMG1", EmergencyReason.SmokeInCabin);
        world.SetFuel("FUL1", minimumFuelAtSec: 0, maydayAtSec: 1);
        world.Advance(5);
        Assert.Equal(new[] { "EMG1", "FUL1" }, world.Aircraft.Where(a => a.Emergency is not null).Select(a => a.Callsign).OrderBy(c => c));

        LandInOrder(world, "FUL1");
        Assert.DoesNotContain(world.Events, e => e.Kind == SimEventKind.EmergencyDelayed);
    }

    [Fact]
    public void Generated_arrivals_run_low_on_fuel_only_after_a_long_wait_counted_from_when_they_entered()
    {
        // 每架一進來就叫它在入口等待，永遠不放：每架都會用完預算。
        // 緊的在進來後 20–30 分鐘喊 MINIMUM FUEL，寬的 45 分鐘；MAYDAY FUEL 一律再過 15 分鐘。
        // 一架正常進場約 12–18 分鐘，所以好好帶的飛機不會聽到 MINIMUM FUEL。
        var world = World.WithTraffic(Catalog, "ZKES", TrafficLevel.Medium, seed: 2, Pilot);
        var entered = new Dictionary<string, double>();
        while (world.TimeSeconds < 100 * 60)
        {
            world.Advance(World.TickSeconds);
            foreach (var a in world.Aircraft.Where(a => !a.IsDeparture && !entered.ContainsKey(a.Callsign)))
            {
                entered[a.Callsign] = world.TimeSeconds;
                world.Issue(new HoldAt(a.Callsign, a.Route[0].Name));
            }
        }

        double MinutesIn(SimEvent e) => (e.Tick * World.TickSeconds - entered[e.Callsign]) / 60;
        var warned = world.Events.Where(e => e.Kind == SimEventKind.MinimumFuel).ToDictionary(e => e.Callsign, MinutesIn);
        var mayday = world.Events.Where(e => e is { Kind: SimEventKind.Emergency, Detail: nameof(EmergencyReason.Fuel) })
            .ToDictionary(e => e.Callsign, MinutesIn);

        Assert.Contains(warned.Values, m => m < 31);
        Assert.Contains(warned.Values, m => m > 44);
        Assert.All(warned.Values, m => Assert.True(m is >= 20 and <= 30.1 or >= 44.9 and <= 45.1, $"minimum fuel after {m:0.0} min"));
        Assert.NotEmpty(mayday);
        Assert.All(mayday, kv => Assert.InRange(kv.Value - warned[kv.Key], 14.9, 15.1));
    }
}
