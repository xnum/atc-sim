using static AtcSim.Sim.Tests.TestAircraft;

namespace AtcSim.Sim.Tests;

public class RouteTests
{
    // 往北 20 海浬到 B，再往東北到 C；B、C 有高度限制，C 有速度限制。
    private static readonly IReadOnlyList<RoutePoint> Route = new[]
    {
        new RoutePoint("A", new Vec2(0, 0), 11000, 250),
        new RoutePoint("B", new Vec2(0, 20), 8000, null),
        new RoutePoint("C", new Vec2(10, 30), 6000, 210),
    };

    private static Aircraft OnRoute() => At(altitudeFt: 11000, iasKt: 250, headingDeg: 0, route: Route);

    [Fact]
    public void Flies_the_route_and_keeps_its_heading_after_the_last_fix()
    {
        var aircraft = OnRoute();
        var world = WorldWith(aircraft);
        double closestToB = double.MaxValue;

        while (aircraft.NextFix is not null && world.TimeSeconds < 900)
        {
            world.Advance(World.TickSeconds);
            closestToB = Math.Min(closestToB, Vec2.Distance(aircraft.Position, Route[1].Pos));
        }

        Assert.Null(aircraft.NextFix);
        Assert.True(closestToB < 1.0, $"closest to B was {closestToB:F2}nm");
        Assert.True(Vec2.Distance(aircraft.Position, Route[2].Pos) < 0.5);

        double headingAtEnd = aircraft.HeadingDeg;
        world.Advance(60);
        Assert.Equal(headingAtEnd, aircraft.HeadingDeg, 1e-6); // 程序結束後維持航向，等待引導
    }

    [Fact]
    public void Once_descent_starts_it_continues_at_full_rate_to_the_restriction()
    {
        // 飛行員開始下降後會一路降到限制高度，不會降一下、平飛一下。
        // 下降率忽大忽小，管制員就無法預估飛機何時到達指定高度。
        var aircraft = OnRoute();
        var world = WorldWith(aircraft);
        var levelTicksDuringDescent = 0;
        bool started = false;

        while (aircraft.AltitudeFt > 8000 && world.TimeSeconds < 900)
        {
            world.Advance(World.TickSeconds);
            if (aircraft.VerticalSpeedFpm < 0)
            {
                started = true;
            }
            else if (started && aircraft.AltitudeFt > 8000)
            {
                levelTicksDuringDescent++;
            }
        }

        Assert.True(started);
        Assert.Equal(0, levelTicksDuringDescent);
    }

    [Fact]
    public void Vector_takes_aircraft_off_the_route_and_stops_its_descent()
    {
        // 雷達引導會取消程序上的高度限制；管制員沒給高度，飛行員就維持目前高度。
        var aircraft = OnRoute();
        var world = WorldWith(aircraft);
        while (aircraft.AltitudeFt > 10000)
        {
            world.Advance(World.TickSeconds);
        }

        world.Issue(new AssignHeading(aircraft.Callsign, 270));
        world.Advance(World.TickSeconds);
        double altitudeWhenVectored = aircraft.AltitudeFt;
        world.Advance(120);

        Assert.Null(aircraft.NextFix);
        Assert.Equal(altitudeWhenVectored, aircraft.AltitudeFt, 1e-6);
        Assert.Equal(270, aircraft.HeadingDeg, 1e-6);
    }

    [Fact]
    public void Assigned_altitude_overrides_the_route_altitude_restrictions()
    {
        var aircraft = OnRoute();
        var world = WorldWith(aircraft);
        world.Issue(new AssignAltitude(aircraft.Callsign, 9000));

        world.Advance(600);

        Assert.Equal(9000, aircraft.AltitudeFt, 1e-6);
    }

    [Fact]
    public void Direct_to_a_later_fix_on_the_route_rejoins_the_procedure_from_there()
    {
        var aircraft = OnRoute();
        var world = WorldWith(aircraft);
        world.Issue(new AssignHeading(aircraft.Callsign, 270));
        world.Advance(60);

        world.Issue(new ProceedDirect(aircraft.Callsign, "C"));
        world.Advance(World.TickSeconds);

        Assert.Equal("C", aircraft.NextFix?.Name);
        Assert.Null(aircraft.AssignedHeadingDeg);
    }

    [Fact]
    public void Resume_own_navigation_flies_back_to_the_fix_it_left_and_descends_via_again()
    {
        // 被引導時高度鎖在當下；恢復程序後，程序上的高度限制重新生效，飛機要能繼續下降。
        var aircraft = OnRoute();
        var world = WorldWith(aircraft);
        world.Advance(60);
        world.Issue(new AssignHeading(aircraft.Callsign, 300));
        world.Advance(60);
        double altitudeWhenResumed = aircraft.AltitudeFt;
        Assert.True(SpecialCommands.IsAvailable(world, aircraft, SpecialCommand.ResumeOwnNavigation));

        world.Issue(new ResumeOwnNavigation(aircraft.Callsign));
        world.Advance(World.TickSeconds);
        Assert.Equal("B", aircraft.NextFix?.Name);
        Assert.False(aircraft.IsOffProcedure);

        world.Advance(400);
        Assert.True(aircraft.AltitudeFt < altitudeWhenResumed - 1000,
            $"still at {aircraft.AltitudeFt:F0}ft, resumed at {altitudeWhenResumed:F0}ft");
    }

    [Fact]
    public void Resume_is_unavailable_while_already_on_the_procedure()
    {
        // 選單上停用的意思是「說不出口」：飛機本來就在程序上，沒有東西可恢復。
        var aircraft = OnRoute();
        var world = WorldWith(aircraft);

        Assert.False(SpecialCommands.IsAvailable(world, aircraft, SpecialCommand.ResumeOwnNavigation));
        Assert.True(SpecialCommands.IsAvailable(world, aircraft, SpecialCommand.ProceedDirect));
    }
}
