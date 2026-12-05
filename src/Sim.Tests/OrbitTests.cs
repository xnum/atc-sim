using AtcSim.Sim.Data;
using static AtcSim.Sim.Tests.TestAircraft;

namespace AtcSim.Sim.Tests;

/// <summary>
/// 原地轉一圈（orbit）：塞車時讓一架晚一點到的最快辦法。轉完要回到原本在做的事——同一個航向、同一條程序——
/// 只是晚了一圈的時間；轉的時候不能因為航點跑到身後就跳過它，也不能半途截獲 localizer。
/// </summary>
public class OrbitTests
{
    private static readonly DataCatalog Catalog = DataCatalog.LoadEmbedded();
    private static readonly AirportData Airport = Catalog.Airports["ZKES"];
    private static readonly Runway Rwy = Airport.Runways[0];

    private static double RunUntil(World world, Func<bool> done, double maxSec)
    {
        double start = world.TimeSeconds;
        while (!done() && world.TimeSeconds - start < maxSec)
        {
            world.Advance(World.TickSeconds);
        }

        return world.TimeSeconds - start;
    }

    [Theory]
    [InlineData(TurnDirection.Left)]
    [InlineData(TurnDirection.Right)]
    public void An_orbit_turns_a_full_circle_the_way_it_was_told_and_carries_on_with_the_same_heading(TurnDirection direction)
    {
        var aircraft = At(altitudeFt: 6000, iasKt: 210, headingDeg: 90);
        var world = WorldWith(aircraft);
        world.Issue(new Transmit("TST1", HeadingDeg: 90));
        world.Advance(2);
        var start = aircraft.Position;
        double previous = aircraft.HeadingDeg, turned = 0;
        world.Issue(new Orbit("TST1", direction));
        world.Advance(World.TickSeconds);
        Assert.True(aircraft.IsOrbiting);
        Assert.Contains(world.Radio, m => m.Text == $"TST1, orbit {direction.ToString().ToLowerInvariant()}");
        Assert.Contains(world.Radio, m => m.Text == $"Orbit {direction.ToString().ToLowerInvariant()}, TST1");

        RunUntil(world, () =>
        {
            double delta = Heading.ShortestDelta(previous, aircraft.HeadingDeg);
            Assert.True(direction == TurnDirection.Right ? delta >= -1e-9 : delta <= 1e-9, "turned the wrong way");
            turned += Math.Abs(delta);
            previous = aircraft.HeadingDeg;
            return !aircraft.IsOrbiting;
        }, 300);

        Assert.InRange(turned, 359, 361);
        Assert.Equal(90, aircraft.HeadingDeg, 1);
        Assert.Equal(6000, aircraft.AltitudeFt, 1);
        Assert.True(Vec2.Distance(aircraft.Position, start) < 0.3, "a full circle ends where it began");
        world.Advance(World.TickSeconds);
        Assert.IsType<HeadingClearance>(aircraft.Pilot.Lateral?.ReadBack); // 標籤退回原本的航向
        world.Advance(60);
        Assert.Equal(90, aircraft.HeadingDeg, 1);
    }

    [Fact]
    public void An_orbit_on_the_procedure_delays_the_aircraft_by_one_circle_and_still_flies_every_fix()
    {
        // 離下一個航點不到 1 海浬時轉：轉到一半航點在身後，但它這段還沒飛過，不能當作飛過。
        var route = new[]
        {
            new RoutePoint("A", new Vec2(0, 0.8), null, null),
            new RoutePoint("B", new Vec2(0, 15), null, null),
        };
        double Arrive(bool orbit)
        {
            var aircraft = At(altitudeFt: 6000, iasKt: 210, headingDeg: 0, route: route);
            var world = WorldWith(aircraft);
            if (orbit)
            {
                world.Issue(new Orbit("TST1", TurnDirection.Left));
                world.Advance(World.TickSeconds);
                RunUntil(world, () => !aircraft.IsOrbiting, 300);
                Assert.Equal("A", aircraft.NextFix?.Name); // 轉的時候 A 在身後、不到 1 海浬，但它還沒飛過 A
            }

            double closestToA = double.MaxValue;
            RunUntil(world, () =>
            {
                closestToA = Math.Min(closestToA, Vec2.Distance(aircraft.Position, route[0].Pos));
                return Vec2.Distance(aircraft.Position, route[1].Pos) < 0.5;
            }, 900);
            Assert.True(closestToA < 0.5, $"skipped A, closest {closestToA:F2} nm");
            Assert.True(Vec2.Distance(aircraft.Position, route[1].Pos) < 0.5, "never reached B");
            return world.TimeSeconds;
        }

        double straight = Arrive(false);
        double withOrbit = Arrive(true);
        double circleSec = 360 / At(6000, 210).TurnRateDegPerSec;
        Assert.InRange(withOrbit - straight, circleSec - 5, circleSec + 5);
    }

    [Fact]
    public void A_cleared_approach_waits_for_the_orbit_to_finish_before_capturing_the_localizer()
    {
        // 已許可 ILS、正在截獲區裡轉：轉的時候機頭會掃過跑道方向，不能半途截獲；轉完、照原航向切入時才截獲。
        var world = new World(Airport);
        var pos = Rwy.Threshold.Move(Rwy.CourseDeg + 180, 12).Move(Rwy.CourseDeg + 90, 0.3);
        var aircraft = new Aircraft("TST1", Catalog.AircraftTypes["B738"], pos, Rwy.CourseDeg - 30, 3000, 180);
        world.Add(aircraft);
        world.Issue(new ClearedApproach("TST1", Rwy.Id));
        world.Issue(new Orbit("TST1", TurnDirection.Right));
        world.Advance(World.TickSeconds * 2);
        Assert.True(aircraft.IsOrbiting);

        RunUntil(world, () =>
        {
            Assert.False(aircraft.LocalizerCaptured && aircraft.IsOrbiting, "captured during the orbit");
            return !aircraft.IsOrbiting;
        }, 300);
        RunUntil(world, () => aircraft.LocalizerCaptured, 120);
        Assert.True(aircraft.LocalizerCaptured);
    }

    [Fact]
    public void An_orbit_can_be_given_only_to_an_aircraft_flying_on_its_own_and_not_yet_on_the_localizer()
    {
        var world = new World(Airport);
        var free = new Aircraft("FREE", Catalog.AircraftTypes["B738"], new Vec2(-10, 10), 90, 6000, 210);
        var established = new Aircraft("LOC1", Catalog.AircraftTypes["B738"], Rwy.Threshold.Move(Rwy.CourseDeg + 180, 10), Rwy.CourseDeg, 3000, 180);
        var holding = new Aircraft("HLD1", Catalog.AircraftTypes["B738"], new Vec2(-20, 0), 90, 6000, 210);
        world.Add(free);
        world.Add(established);
        world.Add(holding);
        world.Issue(new ClearedApproach("LOC1", Rwy.Id));
        world.Issue(new HoldAt("HLD1", "SENDA"));
        world.Advance(5);
        Assert.True(established.LocalizerCaptured);

        Assert.True(SpecialCommands.IsAvailable(world, free, SpecialCommand.Orbit));
        Assert.False(SpecialCommands.IsAvailable(world, established, SpecialCommand.Orbit));
        Assert.False(SpecialCommands.IsAvailable(world, holding, SpecialCommand.Orbit));
        world.Issue(new Orbit("FREE", TurnDirection.Left));
        world.Advance(2);
        Assert.False(SpecialCommands.IsAvailable(world, free, SpecialCommand.Orbit)); // 轉著的時候不能再叫一次
    }
}
