using AtcSim.Sim.Data;
using static AtcSim.Sim.Tests.TestAircraft;

namespace AtcSim.Sim.Tests;

public class SeparationTests
{
    private static Aircraft Plane(string callsign, Vec2 pos, double heading, double alt, double ias = 250, AircraftType? type = null) =>
        new(callsign, type ?? Jet, pos, heading, alt, ias);

    [Fact]
    public void Converging_aircraft_trigger_stca_before_losing_separation_and_count_one_loss()
    {
        // 對頭飛、同高度：STCA 要在失隔之前響，失隔只記一次，不是每一步都記。
        var world = new World();
        world.Add(Plane("AAA1", new Vec2(0, 0), 90, 5000));
        world.Add(Plane("BBB2", new Vec2(14, 0), 270, 5000));

        double stcaAt = -1;
        double lossAt = -1;
        while (world.TimeSeconds < 180)
        {
            world.Advance(World.TickSeconds);
            if (stcaAt < 0 && world.Separation.StcaAlerts.Count > 0) stcaAt = world.TimeSeconds;
            if (lossAt < 0 && world.Separation.Conflicts.Count > 0) lossAt = world.TimeSeconds;
        }

        Assert.InRange(lossAt - stcaAt, 30, SeparationMonitor.StcaLookaheadSec + 1);
        Assert.Single(world.Events, e => e.Kind == SimEventKind.LossOfSeparation);
    }

    [Fact]
    public void Descending_together_just_under_1000ft_apart_counts_one_loss_not_one_per_altitude_flicker()
    {
        // 2026-12-06 試玩：兩架一起下降、高度差在 950 呎上下，回報高度（取到百呎）在 900 和 1000 之間跳，
        // 每跳回 1000 就算「拉開了」，28 秒內扣了四次 −50。同一次靠近只能算一次。
        var world = new World();
        var high = Plane("HIGH1", new Vec2(0, 0), 90, 5950, ias: 220);
        var low = Plane("LOW22", new Vec2(0, 1), 90, 5000, ias: 220);
        world.Add(high);
        world.Add(low);
        world.Issue(new AssignAltitude(high.Callsign, 3000));
        world.Issue(new AssignAltitude(low.Callsign, 2000));

        while (world.TimeSeconds < 120)
        {
            world.Advance(World.TickSeconds);
        }

        Assert.Single(world.Events, e => e.Kind == SimEventKind.LossOfSeparation);
    }

    [Fact]
    public void A_pair_that_levels_off_1000ft_apart_after_a_loss_is_no_longer_shown_as_lost()
    {
        // 失隔後叫一架爬 1000 呎是教的解法：剛好 1000 呎就合法，紅線和告警要消失（重複扣分的餘裕只管扣分）。
        var world = new World();
        var a = Plane("AAA1", new Vec2(0, 0), 90, 5000, ias: 220);
        var b = Plane("BBB2", new Vec2(0, 1), 90, 5000, ias: 220);
        world.Add(a);
        world.Add(b);
        world.Advance(1);
        Assert.NotEmpty(world.Separation.Conflicts);

        world.Issue(new AssignAltitude(a.Callsign, 6000));
        while (world.TimeSeconds < 120)
        {
            world.Advance(World.TickSeconds);
        }

        Assert.Equal(6000, a.AltitudeFt, 0.5);
        Assert.Empty(world.Separation.Conflicts);
        Assert.False(world.Separation.IsAlerting(a.Callsign));
        Assert.Single(world.Events, e => e.Kind == SimEventKind.LossOfSeparation);
    }

    [Fact]
    public void Levelling_off_1000ft_apart_is_not_an_stca_alert()
    {
        // 一架從 8000 下到 4000，另一架在 3000 平飛、在它正下方：預測要停在許可高度，不能預測穿過去。
        var world = new World();
        var high = Plane("HIGH1", new Vec2(0, 0), 90, 8000, ias: 200);
        var low = Plane("LOW22", new Vec2(0, 0.5), 90, 3000, ias: 200);
        world.Add(high);
        world.Add(low);
        world.Issue(new AssignAltitude(high.Callsign, 4000));

        world.Advance(1);
        Assert.True(high.VerticalSpeedFpm < 0);
        bool alerted = false;
        while (world.TimeSeconds < 200)
        {
            world.Advance(World.TickSeconds);
            alerted |= world.Separation.StcaAlerts.Count > 0;
        }

        Assert.False(alerted);
        Assert.DoesNotContain(world.Events, e => e.Kind == SimEventKind.LossOfSeparation);
    }

    [Fact]
    public void A_medium_four_miles_behind_a_heavy_on_final_violates_wake_separation()
    {
        // 4 海浬已經超過一般的 3 海浬，但 Heavy 後面的 Medium 要 5 海浬。
        var catalog = DataCatalog.LoadEmbedded();
        var airport = catalog.Airports["ZKES"];
        var rwy = airport.Runways[0];
        Vec2 OnFinal(double nm) => rwy.Threshold.Move(rwy.CourseDeg + 180, nm);

        var world = new World(airport);
        var heavy = new Aircraft("HVY1", catalog.AircraftTypes["A333"], OnFinal(8), rwy.CourseDeg, Ils.GlidepathFt(rwy, 8), 160);
        var medium = new Aircraft("MED1", catalog.AircraftTypes["B738"], OnFinal(12), rwy.CourseDeg, Ils.GlidepathFt(rwy, 12), 160);
        world.Add(heavy);
        world.Add(medium);
        world.Issue(new ClearedApproach("HVY1", "05"));
        world.Issue(new ClearedApproach("MED1", "05"));

        world.Advance(10);

        var wake = Assert.Single(world.Events, e => e.Kind == SimEventKind.WakeViolation);
        Assert.Equal(("MED1", "HVY1"), (wake.Callsign, wake.Other));
        Assert.DoesNotContain(world.Events, e => e.Kind == SimEventKind.LossOfSeparation);
    }

    [Theory]
    [InlineData("A333", "B738", 5, true, -0.3, true)]
    [InlineData("A333", "B738", 5, true, 0.3, false)]
    [InlineData("B738", "B738", 3, false, -0.3, true)]
    [InlineData("B738", "B738", 3, false, 0.3, false)]
    public void The_final_spacing_marker_is_where_the_follower_starts_being_too_close(
        string leaderType, string followerType, double minimum, bool wake, double behindMarkerNm, bool penalised)
    {
        // 後機在標記前面一點就扣分（尾流或失隔），在後面一點就不扣：標記畫的就是規則的界線。
        var catalog = DataCatalog.LoadEmbedded();
        var airport = catalog.Airports["ZKES"];
        var rwy = airport.Runways[0];
        Vec2 OnFinal(double nm) => rwy.Threshold.Move(rwy.CourseDeg + 180, nm);
        double followerNm = 8 + minimum + behindMarkerNm;

        var world = new World(airport);
        world.Add(new Aircraft("LEAD1", catalog.AircraftTypes[leaderType], OnFinal(8), rwy.CourseDeg, Ils.GlidepathFt(rwy, 8), 160));
        world.Add(new Aircraft("FOLL1", catalog.AircraftTypes[followerType], OnFinal(followerNm), rwy.CourseDeg, Ils.GlidepathFt(rwy, followerNm), 160));
        world.Issue(new ClearedApproach("LEAD1", "05"));
        world.Issue(new ClearedApproach("FOLL1", "05"));
        world.Advance(1);

        var marker = Assert.Single(world.FinalSpacingMarkers());
        Assert.Equal(("LEAD1", "FOLL1", minimum, wake), (marker.Leader, marker.Follower, marker.MinimumNm, marker.Wake));
        var follower = world.Aircraft.Single(a => a.Callsign == "FOLL1");
        Assert.Equal(behindMarkerNm, Ils.AlongTrackNm(rwy, follower.Position) - marker.AlongNm, 1);

        world.Advance(5);
        var kind = wake ? SimEventKind.WakeViolation : SimEventKind.LossOfSeparation;
        Assert.Equal(penalised, world.Events.Any(e => e.Kind == kind));
    }

    [Fact]
    public void The_spacing_marker_follows_the_landing_order_the_player_set_on_the_strip_board()
    {
        // 玩家把後面那架 Heavy 排到 Medium 前面：前機後方的標記要改量 Heavy 該保持的 4 海浬，
        // 不然進度條上排的是一架、五邊上量的是另一架，標記會教錯間隔。
        var catalog = DataCatalog.LoadEmbedded();
        var airport = catalog.Airports["ZKES"];
        var rwy = airport.Runways[0];
        Vec2 OnFinal(double nm) => rwy.Threshold.Move(rwy.CourseDeg + 180, nm);
        var world = new World(airport);
        world.Add(new Aircraft("LEAD1", catalog.AircraftTypes["A333"], OnFinal(8), rwy.CourseDeg, Ils.GlidepathFt(rwy, 8), 160));
        world.Add(new Aircraft("MED1", catalog.AircraftTypes["B738"], OnFinal(14), rwy.CourseDeg, Ils.GlidepathFt(rwy, 14), 160));
        world.Add(new Aircraft("HVY2", catalog.AircraftTypes["A333"], OnFinal(16).Move(rwy.CourseDeg + 90, 6), rwy.CourseDeg, 6000, 200));
        // 快飛出空域的一架：玩家排過它，它離開後順序裡不能還留著它。
        world.Add(new Aircraft("LOST1", catalog.AircraftTypes["B738"], default(Vec2).Move(0, World.RemovalRangeNm - 0.5), 0, 9000, 250));
        world.Issue(new ClearedApproach("LEAD1", "05"));
        world.Advance(1);

        FinalSpacingMarker BehindLead() => world.FinalSpacingMarkers().Single(m => m.Leader == "LEAD1");
        Assert.Equal(("MED1", 5.0), (BehindLead().Follower, BehindLead().MinimumNm));

        world.SetArrivalSequence(new[] { "LEAD1", "HVY2", "MED1", "LOST1" });
        Assert.Equal(new[] { "LEAD1", "HVY2", "MED1", "LOST1" }, world.ArrivalOrder().Select(a => a.Callsign));
        Assert.Equal(("HVY2", 4.0), (BehindLead().Follower, BehindLead().MinimumNm));

        world.Advance(10);
        Assert.DoesNotContain(world.Aircraft, a => a.Callsign == "LOST1");
        Assert.Equal(new[] { "LEAD1", "HVY2", "MED1" }, world.ArrivalOrder().Select(a => a.Callsign));

        // 之後才進來的接在最後（它比 MED1 近，自動排序會排第二）；回到自動排序就照距離。
        world.Add(new Aircraft("NEW1", catalog.AircraftTypes["B738"], OnFinal(10).Move(rwy.CourseDeg + 90, 3), rwy.CourseDeg, 5000, 200));
        Assert.Equal(new[] { "LEAD1", "HVY2", "MED1", "NEW1" }, world.ArrivalOrder().Select(a => a.Callsign));
        world.SetArrivalSequence(null);
        Assert.Equal(new[] { "LEAD1", "NEW1", "MED1", "HVY2" }, world.ArrivalOrder().Select(a => a.Callsign));
    }

    [Fact]
    public void Aircraft_already_established_keep_their_real_order_whatever_the_board_says()
    {
        // 已對準 localizer 的飛機在五邊上超不了車：扣分看的是誰真的在前面。
        // 玩家把三邊上的 Heavy 排到兩架已對準的中間，標記仍要量真正跟在後面的那架，不然標記和扣分講不同的話。
        var catalog = DataCatalog.LoadEmbedded();
        var airport = catalog.Airports["ZKES"];
        var rwy = airport.Runways[0];
        Vec2 OnFinal(double nm) => rwy.Threshold.Move(rwy.CourseDeg + 180, nm);
        var world = new World(airport);
        world.Add(new Aircraft("LEAD1", catalog.AircraftTypes["A333"], OnFinal(8), rwy.CourseDeg, Ils.GlidepathFt(rwy, 8), 160));
        world.Add(new Aircraft("MED1", catalog.AircraftTypes["B738"], OnFinal(14), rwy.CourseDeg, Ils.GlidepathFt(rwy, 14), 160));
        world.Add(new Aircraft("HVY2", catalog.AircraftTypes["A333"], rwy.Threshold.Move(rwy.CourseDeg + 90, 4), rwy.CourseDeg + 180, 4000, 200));
        world.Issue(new ClearedApproach("LEAD1", "05"));
        world.Issue(new ClearedApproach("MED1", "05"));
        world.Advance(1);
        Assert.True(world.Aircraft.Single(a => a.Callsign == "MED1").LocalizerCaptured);

        world.SetArrivalSequence(new[] { "LEAD1", "HVY2", "MED1" });

        Assert.Equal(new[] { "LEAD1", "MED1", "HVY2" }, world.ArrivalOrder().Select(a => a.Callsign));
        var marker = world.FinalSpacingMarkers().Single(m => m.Leader == "LEAD1");
        Assert.Equal(("MED1", 5.0), (marker.Follower, marker.MinimumNm));
    }

    [Fact]
    public void Pilot_initiated_go_arounds_cost_more_than_ordered_ones()
    {
        // 飛行員自己重飛代表管制員沒處理好；管制員主動下令重飛是補救。
        int pilot = Scoring.Points(new SimEvent(0, SimEventKind.GoAround, "A", Detail: "runway occupied"));
        int ordered = Scoring.Points(new SimEvent(0, SimEventKind.GoAround, "A"));

        Assert.True(pilot < ordered && ordered < 0);
    }
}
