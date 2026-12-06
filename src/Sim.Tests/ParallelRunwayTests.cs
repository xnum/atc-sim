using AtcSim.Sim.Data;

namespace AtcSim.Sim.Tests;

/// <summary>
/// 平行跑道（docs/design.md「平行跑道」）：兩條跑道同時用，靠的是 ICAO 的平行跑道規則，不是 3 海浬或 1000 呎。
/// 用 Kestrel 的航點做一座測試機場：05L 是 Kestrel 的 05，05R 在它右邊，重飛往左、05R 的離場往右。
/// </summary>
public class ParallelRunwayTests
{
    private static readonly DataCatalog Catalog = DataCatalog.LoadEmbedded();
    private static readonly AirportData Kestrel = Catalog.Airports["ZKES"];

    /// <summary>右邊那條在 <paramref name="spacingNm"/> 海浬外。05L 重飛左轉 30°；05R 的離場程序往東。</summary>
    private static AirportData Parallel(double spacingNm = 0.81)
    {
        var left = Kestrel.Runways[0] with { Id = "05L", MissedApproachHeadingDeg = 20 };
        var right = left with { Id = "05R", Threshold = left.Threshold.Move(left.CourseDeg + 90, spacingNm), MissedApproachHeadingDeg = 80 };
        return Kestrel with
        {
            Runways = new[] { left, right },
            Stars = Kestrel.Stars.Select(s => s with { Runway = "05L" }).ToList(),
            Sids = new[] { new Sid("ESKER1D", "05R", new[] { new StarFix("ESKER", 7000) }) },
        };
    }

    private static Aircraft OnFinal(string callsign, Runway rwy, double nm, double altitudeFt, string type = "B738", double iasKt = 180) =>
        new(callsign, Catalog.AircraftTypes[type], rwy.Threshold.Move(rwy.CourseDeg + 180, nm), rwy.CourseDeg, altitudeFt, iasKt);

    private static int Losses(World world) => world.Events.Count(e => e.Kind == SimEventKind.LossOfSeparation);

    [Theory]
    [InlineData(0.81, false)] // 約 1500 公尺：可以獨立進場
    [InlineData(0.45, true)] // 約 830 公尺：不到 1035 公尺，兩條五邊之間還是要 3 海浬或 1000 呎
    public void Two_arrivals_established_on_parallel_localizers_side_by_side_are_separated_only_if_the_runways_are_far_enough_apart(
        double spacingNm, bool lossExpected)
    {
        // 兩架並排在兩條五邊上，先差 1000 呎，各自截獲 localizer、跟著下滑道下降，高度差就沒了。
        var airport = Parallel(spacingNm);
        var world = new World(airport);
        world.Add(OnFinal("LEFT1", airport.Runways[0], 13, 3000));
        world.Add(OnFinal("RIGHT2", airport.Runways[1], 13, 4000));
        world.Issue(new ClearedApproach("LEFT1", "05L"));
        world.Issue(new ClearedApproach("RIGHT2", "05R"));

        bool everTogether = false;
        while (world.TimeSeconds < 240)
        {
            world.Advance(World.TickSeconds);
            var (l, r) = (world.Aircraft[0], world.Aircraft[1]);
            everTogether |= l.LocalizerCaptured && r.LocalizerCaptured && Math.Abs(l.AltitudeFt - r.AltitudeFt) < 500;
            if (!lossExpected)
            {
                Assert.Empty(world.Separation.StcaAlerts);
            }
        }

        Assert.True(everTogether, "both should be established and descending side by side");
        Assert.Equal(lossExpected, Losses(world) > 0);
    }

    [Fact]
    public void An_arrival_still_turning_onto_the_parallel_localizer_needs_1000ft_from_the_one_already_established()
    {
        // ICAO：切進平行五邊之前要差 1000 呎（或 3 海浬），對準了才靠獨立進場的規則。同高度切進去就是失隔。
        var airport = Parallel();
        var (left, right) = (airport.Runways[0], airport.Runways[1]);
        var world = new World(airport);
        world.Add(OnFinal("LEFT1", left, 12.5, 3000));
        var start = right.Threshold.Move(right.CourseDeg + 180, 12).Move(right.CourseDeg + 90, 2.5);
        var turning = new Aircraft("RIGHT2", Catalog.AircraftTypes["B738"], start, right.CourseDeg - 30, 3000, 180);
        world.Add(turning);
        world.Issue(new ClearedApproach("LEFT1", "05L"));
        world.Issue(new ClearedApproach("RIGHT2", "05R"));

        bool lostWhileTurningIn = false;
        while (world.TimeSeconds < 150)
        {
            world.Advance(World.TickSeconds);
            lostWhileTurningIn |= world.Separation.Conflicts.Count > 0 && turning is { ApproachRunway.Id: "05R", LocalizerCaptured: false };
        }

        Assert.True(world.Aircraft.All(a => a.LocalizerCaptured), string.Join(", ", world.Aircraft.Select(a => $"{a.Callsign} {a.LocalizerCaptured} {Ils.CrossTrackNm(a.ApproachRunway ?? left, a.Position):0.00}")));
        Assert.True(lostWhileTurningIn, "lost only after both were established");
        Assert.Equal(1, Losses(world));
    }

    [Fact]
    public void A_go_around_beside_a_departure_from_the_parallel_runway_turns_away_and_is_not_a_loss_of_separation()
    {
        // 05R 的離場機剛離地，05L 的到場機重飛：兩架只差 0.8 海浬、高度差不到 1000 呎，
        // 靠的是重飛航向往左、離場往右分開（ICAO 隔離式平行運轉），不是失隔。
        var airport = Parallel();
        var (left, right) = (airport.Runways[0], airport.Runways[1]);
        var world = new World(airport);
        var sid = airport.Departures[0];
        var route = sid.Fixes.Select(f => new RoutePoint(f.Fix, airport.Fixes.First(x => x.Name == f.Fix).Pos, f.AltFt, f.SpeedKt)).ToList();
        var dep = Aircraft.Departure("DEP1", Catalog.AircraftTypes["B738"], right, route, sid.Name);
        world.Add(dep);
        world.Add(OnFinal("ARR1", left, 3.5, 1200, iasKt: 140));
        world.Issue(new ClearedApproach("ARR1", "05L"));
        world.Issue(new ClearedForTakeoff("DEP1"));

        while (dep.Phase != FlightPhase.Airborne)
        {
            world.Advance(World.TickSeconds);
        }

        world.Issue(new GoAround("ARR1"));
        var arr = world.Aircraft.Single(a => a.Callsign == "ARR1");
        double closest = double.MaxValue;
        while (world.TimeSeconds < 240)
        {
            world.Advance(World.TickSeconds);
            if (world.Events.Any(e => e.Kind == SimEventKind.GoAround))
            {
                closest = Math.Min(closest, Vec2.Distance(arr.Position, dep.Position));
            }
        }

        Assert.Contains(world.Events, e => e.Kind == SimEventKind.GoAround);
        Assert.Equal(left.MissedApproachCourseDeg, arr.HeadingDeg, 1);
        Assert.True(closest < SeparationMonitor.LateralNm, $"they really were close ({closest:0.0}nm)");
        Assert.Equal(0, Losses(world));
    }

    [Fact]
    public void A_heavy_departure_on_one_runway_does_not_hold_a_medium_on_the_parallel_runway()
    {
        // 平行跑道相距 760 公尺以上，起飛尾流各算各的（ICAO Doc 4444 5.8.3）；同一條跑道照樣要等兩分鐘。
        var airport = Parallel();
        var (left, right) = (airport.Runways[0], airport.Runways[1]);
        var world = new World(airport);
        var route = new[] { new RoutePoint("ESKER", airport.Fixes.First(f => f.Name == "ESKER").Pos, 7000, null) };
        world.Add(Aircraft.Departure("HVY1", Catalog.AircraftTypes["A333"], right, route, "ESKER1D"));
        world.Add(Aircraft.Departure("MED1", Catalog.AircraftTypes["B738"], left, route, "ESKER1D"));
        world.Issue(new ClearedForTakeoff("HVY1"));
        while (world.DepartureWakeWaitSec(right) == 0 && world.TimeSeconds < 120)
        {
            world.Advance(World.TickSeconds);
        }

        Assert.Equal(0, world.DepartureWakeWaitSec(left));
        world.Issue(new ClearedForTakeoff("MED1"));
        while (world.TimeSeconds < 90)
        {
            world.Advance(World.TickSeconds);
        }

        Assert.Equal(FlightPhase.Airborne, world.Aircraft.Single(a => a.Callsign == "MED1").Phase);
        Assert.DoesNotContain(world.Events, e => e.Kind == SimEventKind.WakeViolation);
    }

    [Theory]
    [InlineData("05L", true)]
    [InlineData("05R", false)]
    public void Only_an_ils_clearance_to_the_runway_of_the_star_joins_its_published_approach_route(string runway, bool joins)
    {
        // MIRRA1A 的進場路線接到 05L 的五邊；許可 ILS 05R 要用雷達引導過去，不能沿 05L 的路線飛到別條跑道的五邊上。
        var airport = Parallel();
        var star = airport.Stars.Single(s => s.Name == "MIRRA1A");
        var route = star.Fixes.Select(f => new RoutePoint(f.Fix, airport.Fixes.First(x => x.Name == f.Fix).Pos, f.AltFt, f.SpeedKt)).ToList();
        var a = new Aircraft("KTR1", Catalog.AircraftTypes["B738"], route[0].Pos, route[0].Pos.BearingTo(route[1].Pos), 11000, 250, route)
            { Procedure = star.Name };
        var world = new World(airport);
        world.Add(a);
        world.Issue(new ClearedApproach("KTR1", runway));
        world.Advance(5);

        Assert.Equal(runway, a.ApproachRunway?.Id);
        Assert.Equal(joins, a.OnApproachRoute);
        Assert.Equal(joins, a.Route.Any(p => p.Name == "FINOR"));
    }

    [Fact]
    public void The_spacing_marker_behind_an_arrival_is_for_the_next_one_landing_on_the_same_runway()
    {
        // 到場進度條上兩條跑道的飛機排在同一張表：05L 那架後面的間隔標記量的是下一架落 05L 的，不是隔壁五邊上的。
        var airport = Parallel();
        var (left, right) = (airport.Runways[0], airport.Runways[1]);
        var world = new World(airport);
        world.Add(OnFinal("L1", left, 6, 2000));
        world.Add(OnFinal("R1", right, 7, 3000));
        world.Add(OnFinal("L2", left, 9, 4000));
        world.Issue(new ClearedApproach("L1", "05L"));
        world.Issue(new ClearedApproach("R1", "05R"));
        world.Issue(new ClearedApproach("L2", "05L"));
        world.Advance(5);

        Assert.Equal(new[] { "L1", "R1", "L2" }, world.ArrivalOrder().Select(a => a.Callsign));
        var marker = Assert.Single(world.FinalSpacingMarkers(), m => m.Leader == "L1");
        Assert.Equal("L2", marker.Follower);
        Assert.DoesNotContain(world.FinalSpacingMarkers(), m => m.Leader == "R1");
    }
}
