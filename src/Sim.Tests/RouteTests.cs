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

    [Theory]
    // 航點在側邊、比轉彎半徑還近：一直朝它轉只會繞著它打轉（250 節、11000 呎時半徑約 2.9 海浬）。
    [InlineData(11000, 250, 2.5, -0.5)]
    [InlineData(11000, 250, -2.5, -0.5)]
    [InlineData(11000, 250, 2.0, 1.0)]
    [InlineData(6000, 210, 1.6, -0.3)]
    [InlineData(6000, 210, -1.6, -0.3)]
    // 航點在身後 2 海浬內：剛叫它直飛，它要轉回去，不能當作已經飛過、照原航向飛走。
    [InlineData(11000, 250, 0.5, -1.5)]
    [InlineData(6000, 210, -0.4, -1.0)]
    public void Direct_to_a_fix_inside_the_turn_or_just_behind_reaches_it_with_one_loop_at_most(double altitudeFt, double iasKt, double x, double y)
    {
        // 真實的噴射機不會在航點旁一圈圈打轉：飛出去、轉一次回來，總共轉不到一圈。
        var fix = new Vec2(x, y);
        var route = new[] { new RoutePoint("A", new Vec2(0, 30), null, null), new RoutePoint("X", fix, null, null) };
        var aircraft = At(altitudeFt, iasKt, headingDeg: 0, route: route);
        var world = WorldWith(aircraft);
        world.Issue(new ProceedDirect(aircraft.Callsign, "X"));
        double turned = 0, previous = aircraft.HeadingDeg, closest = double.MaxValue;

        while (aircraft.NextFix is not null && world.TimeSeconds < 600)
        {
            world.Advance(World.TickSeconds);
            turned += Math.Abs(Heading.ShortestDelta(previous, aircraft.HeadingDeg));
            previous = aircraft.HeadingDeg;
            closest = Math.Min(closest, Vec2.Distance(aircraft.Position, fix));
        }

        Assert.Null(aircraft.NextFix);
        Assert.True(closest < 0.5, $"closest to the fix was {closest:F2}nm");
        Assert.True(turned < 360, $"turned {turned:F0}° to get there");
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

        // ICAO：回到程序要給高度（「descend via STAR」沒帶高度是不完整的許可），高度是程序最後的限制 C 6000。
        Assert.Contains(world.Radio, m => m.Text == "TST1, resume own navigation direct B, descend via STAR to 6000 feet");
        Assert.Contains(world.Radio, m => m.Text == "Own navigation direct B, descend via STAR to 6000 feet, TST1");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Once_past_the_fix_it_was_sent_to_the_tag_shows_the_procedure_again(bool resume)
    {
        // 2026-12-06 文字試玩：直飛 RUSKO 的飛機早已飛過 RUSKO、照程序往 FINOR 飛，標籤還寫 >RUSKO，
        // 玩家以為它還在往回飛。飛過那一點之後，標籤要和沒被引導過一樣寫程序上的下一點。
        var aircraft = OnRoute();
        var world = WorldWith(aircraft);
        world.Advance(5);
        world.Issue(new AssignHeading(aircraft.Callsign, 20));
        world.Advance(30);
        world.Issue(resume ? new ResumeOwnNavigation(aircraft.Callsign) : new ProceedDirect(aircraft.Callsign, "B"));
        world.Advance(30);
        Assert.Equal("B", aircraft.NextFix?.Name);
        Assert.Equal(resume ? new OwnNavigationClearance("B") : new DirectClearance("B"), aircraft.Pilot.Lateral?.ReadBack);

        while (aircraft.NextFix?.Name == "B" && world.TimeSeconds < 900)
        {
            world.Advance(World.TickSeconds);
        }

        world.Advance(World.TickSeconds);
        Assert.Equal("C", aircraft.NextFix?.Name);
        Assert.Null(aircraft.Pilot.Lateral);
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

    [Fact]
    public void Holding_at_a_fix_circles_it_at_the_present_altitude_until_resumed()
    {
        // 等待是爆量時的緩衝：飛機要留在航點附近、高度不變，恢復程序後從原本的航點接回去。
        var aircraft = OnRoute();
        var world = WorldWith(aircraft);
        world.Advance(5); // 已經飛過起點 A，往 B 飛
        world.Issue(new HoldAt(aircraft.Callsign, "B"));
        world.Advance(1);
        Assert.Contains(world.Radio, m => m.Text.StartsWith("Hold at B, inbound 360, right hand pattern"));

        int passes = 0;
        bool near = false;
        double farthestAfterArrival = 0;
        bool arrived = false;
        while (world.TimeSeconds < 20 * 60)
        {
            world.Advance(World.TickSeconds);
            double d = Vec2.Distance(aircraft.Position, Route[1].Pos);
            arrived |= d < 0.5;
            if (arrived)
            {
                farthestAfterArrival = Math.Max(farthestAfterArrival, d);
            }

            if (d < 0.6 && !near) passes++;
            near = d < 0.6;
        }

        // 等待速度 230 節，11000 呎約 280 節真空速、坡度限制下轉率約 1.8°/s：一圈約 4 分鐘，飛到 B 要 4 分鐘。
        Assert.InRange(passes, 3, 6);
        Assert.True(farthestAfterArrival < 9, $"wandered {farthestAfterArrival:F1}nm from the fix");
        Assert.Equal(11000, aircraft.AltitudeFt, 1);
        Assert.Equal(230, aircraft.IasKt, 1);
        Assert.True(aircraft.IsOffProcedure);

        Assert.Equal("B", aircraft.ResumeFix?.Name);
        world.Issue(new ResumeOwnNavigation(aircraft.Callsign));
        double closestToC = double.MaxValue;
        while (world.TimeSeconds < 35 * 60)
        {
            world.Advance(World.TickSeconds);
            closestToC = Math.Min(closestToC, Vec2.Distance(aircraft.Position, Route[2].Pos));
        }

        Assert.False(aircraft.IsHolding);
        Assert.True(closestToC < 1, $"closest to C {closestToC:F1}nm");
        Assert.Equal(6000, aircraft.AltitudeFt, 1); // 程序高度重新生效
    }

    [Fact]
    public void A_heading_cancels_the_hold()
    {
        var aircraft = OnRoute();
        var world = WorldWith(aircraft);
        world.Issue(new HoldAt(aircraft.Callsign, "B"));
        world.Advance(10);
        world.Issue(new AssignHeading(aircraft.Callsign, 90));
        world.Advance(60);

        Assert.False(aircraft.IsHolding);
        Assert.Equal(90, aircraft.HeadingDeg, 1);
    }
}
