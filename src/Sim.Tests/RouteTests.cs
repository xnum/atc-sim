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
}
