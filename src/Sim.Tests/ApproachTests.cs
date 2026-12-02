using AtcSim.Sim.Data;

namespace AtcSim.Sim.Tests;

public class ApproachTests
{
    private static readonly DataCatalog Catalog = DataCatalog.LoadEmbedded();
    private static readonly AirportData Airport = Catalog.Airports["ZKES"];
    private static readonly Runway Rwy = Airport.Runways[0];
    private static readonly AircraftType B738 = Catalog.AircraftTypes["B738"];

    /// <summary>跑道頭前 alongNm、偏右 rightNm 的位置（以進場方向看）。</summary>
    private static Vec2 OnApproach(double alongNm, double rightNm = 0) =>
        Rwy.Threshold.Move(Rwy.CourseDeg + 180, alongNm).Move(Rwy.CourseDeg + 90, rightNm);

    private static (World, Aircraft) Setup(Vec2 pos, double headingDeg, double altitudeFt, double iasKt, string callsign = "KTR1")
    {
        var world = new World(Airport);
        var aircraft = new Aircraft(callsign, B738, pos, headingDeg, altitudeFt, iasKt);
        world.Add(aircraft);
        return (world, aircraft);
    }

    /// <summary>跑到條件成立或時間到，回傳經過的每一步的偏離量。</summary>
    private static List<double> Fly(World world, Aircraft aircraft, double seconds)
    {
        var crossTrack = new List<double>();
        for (double t = 0; t < seconds && world.Aircraft.Contains(aircraft); t += World.TickSeconds)
        {
            world.Advance(World.TickSeconds);
            if (aircraft.LocalizerCaptured)
            {
                crossTrack.Add(Ils.CrossTrackNm(Rwy, aircraft.Position));
            }
        }

        return crossTrack;
    }

    [Fact]
    public void A_30_degree_intercept_below_the_glideslope_captures_both_and_lands()
    {
        // 標準引導：30° 切入、在下滑道下方，LOC 截獲後幾乎不衝過頭，接著從下方截獲下滑道。
        var (world, aircraft) = Setup(OnApproach(14, rightNm: 2), Rwy.CourseDeg - 30, 3000, 180);
        world.Issue(new ClearedApproach(aircraft.Callsign, "05"));
        world.Issue(new ClearedToLand(aircraft.Callsign, "05"));

        var crossTrack = Fly(world, aircraft, 900);

        Assert.True(crossTrack.Min() > -0.1, $"overshot to {crossTrack.Min():F2}nm");
        Assert.Contains(world.Events, e => e is { Kind: SimEventKind.Landed, Callsign: "KTR1" });
        Assert.DoesNotContain(world.Events, e => e.Kind == SimEventKind.GoAround);
    }

    [Fact]
    public void A_90_degree_intercept_close_in_overshoots_the_localizer()
    {
        // 真實的後果：切入角太大，轉彎半徑來不及，會衝過中線再修回來。
        var (world, aircraft) = Setup(OnApproach(8, rightNm: 3), Rwy.CourseDeg - 90, 3000, 210);
        world.Issue(new ClearedApproach(aircraft.Callsign, "05"));

        var crossTrack = Fly(world, aircraft, 240);

        Assert.True(crossTrack.Min() < -0.3, $"only overshot to {crossTrack.Min():F2}nm");
        // 修回來之後要穩定在中線上，不能一直 S 形擺盪。
        Assert.True(crossTrack.TakeLast(40).All(x => Math.Abs(x) < 0.05), $"still at {crossTrack[^1]:F2}nm");
    }

    [Fact]
    public void The_localizer_is_not_captured_flying_away_from_the_runway()
    {
        var (world, aircraft) = Setup(OnApproach(5), Rwy.CourseDeg + 180, 3000, 180);
        world.Issue(new ClearedApproach(aircraft.Callsign, "05"));

        Fly(world, aircraft, 60);

        Assert.False(aircraft.LocalizerCaptured);
    }

    [Fact]
    public void Without_landing_clearance_the_pilot_goes_around_at_decision_height()
    {
        var (world, aircraft) = Setup(OnApproach(8), Rwy.CourseDeg, 2000, 160);
        world.Issue(new ClearedApproach(aircraft.Callsign, "05"));

        Fly(world, aircraft, 400);

        var ga = Assert.Single(world.Events, e => e.Kind == SimEventKind.GoAround);
        Assert.Equal("no landing clearance", ga.Detail);
        Assert.Equal(Rwy.MissedApproachAltFt, aircraft.AltitudeFt, 1e-6);
        Assert.Equal(Rwy.CourseDeg, aircraft.HeadingDeg, 1e-6);
        Assert.Null(aircraft.ApproachRunway);
        Assert.Contains("Going around", world.Radio[^1].Text);
    }

    [Fact]
    public void Staying_above_the_glideslope_is_unstable_and_ends_in_a_go_around()
    {
        // 「維持 6000 直到建立」卻一直沒下降：下滑道永遠在下面，到 1000 呎檢查點就重飛。
        var (world, aircraft) = Setup(OnApproach(15), Rwy.CourseDeg, 6000, 180);
        world.Issue(new ClearedApproach(aircraft.Callsign, "05"));
        world.Issue(new ClearedToLand(aircraft.Callsign, "05"));

        Fly(world, aircraft, 400);

        var ga = Assert.Single(world.Events, e => e.Kind == SimEventKind.GoAround);
        Assert.Contains("too high", ga.Detail);
    }

    [Fact]
    public void Descending_through_the_glideslope_from_above_captures_it()
    {
        // 太高的飛機，管制員叫它下降，穿過下滑道時會截獲，還有機會救回來。
        var (world, aircraft) = Setup(OnApproach(15), Rwy.CourseDeg, 6000, 180);
        world.Issue(new ClearedApproach(aircraft.Callsign, "05"));
        world.Issue(new ClearedToLand(aircraft.Callsign, "05"));
        world.Issue(new Transmit(aircraft.Callsign, AltitudeFt: 2000));

        Fly(world, aircraft, 600);

        Assert.DoesNotContain(world.Events, e => e.Kind == SimEventKind.GoAround);
        Assert.Contains(world.Events, e => e.Kind == SimEventKind.Landed);
    }

    [Fact]
    public void Too_fast_at_the_gate_is_unstable()
    {
        // 管制員要它保持 250 節：飛行員五海浬才開始減速，到 1000 呎還減不下來。
        var (world, aircraft) = Setup(OnApproach(9), Rwy.CourseDeg, 2800, 250);
        world.Issue(new Transmit(aircraft.Callsign, SpeedKt: 250));
        world.Issue(new ClearedApproach(aircraft.Callsign, "05"));
        world.Issue(new ClearedToLand(aircraft.Callsign, "05"));

        Fly(world, aircraft, 400);

        var ga = Assert.Single(world.Events, e => e.Kind == SimEventKind.GoAround);
        Assert.Contains("too fast", ga.Detail);
    }

    [Fact]
    public void Assigned_speed_is_cancelled_at_five_miles_and_the_aircraft_lands_at_approach_speed()
    {
        var (world, aircraft) = Setup(OnApproach(12), Rwy.CourseDeg, 3000, 180);
        world.Issue(new Transmit(aircraft.Callsign, SpeedKt: 180));
        world.Issue(new ClearedApproach(aircraft.Callsign, "05"));
        world.Issue(new ClearedToLand(aircraft.Callsign, "05"));

        double speedAtSix = 0;
        while (aircraft.Phase == FlightPhase.Airborne)
        {
            world.Advance(World.TickSeconds);
            if (aircraft.DistanceToThresholdNm is > 5.9 and < 6)
            {
                speedAtSix = aircraft.IasKt;
            }
        }

        Assert.Equal(180, speedAtSix, 1e-6);
        Assert.Equal(B738.ApproachSpeedKt, aircraft.IasKt, 1);
        Assert.Null(aircraft.Pilot.Speed);
    }

    [Fact]
    public void Without_a_speed_instruction_the_pilot_slows_down_once_established()
    {
        // 從程序上直接切入、沒給速度的飛機，不會用 250 節衝到五海浬才減速而重飛。
        var (world, aircraft) = Setup(OnApproach(16), Rwy.CourseDeg, 3000, 250);
        world.Issue(new ClearedApproach(aircraft.Callsign, "05"));
        world.Issue(new ClearedToLand(aircraft.Callsign, "05"));

        Fly(world, aircraft, 600);

        Assert.DoesNotContain(world.Events, e => e.Kind == SimEventKind.GoAround);
        Assert.Contains(world.Events, e => e.Kind == SimEventKind.Landed);
    }

    [Fact]
    public void An_aircraft_still_on_the_runway_makes_the_next_one_go_around()
    {
        // 間隔太近：前機還在跑道上減速，後機到決斷高度時跑道仍被占用。
        var world = new World(Airport);
        var lead = new Aircraft("LEAD", B738, OnApproach(4), Rwy.CourseDeg, Ils.GlidepathFt(Rwy, 4), 145);
        var trail = new Aircraft("TRAIL", B738, OnApproach(5.5), Rwy.CourseDeg, Ils.GlidepathFt(Rwy, 5.5), 145);
        world.Add(lead);
        world.Add(trail);
        foreach (var a in new[] { lead, trail })
        {
            world.Issue(new ClearedApproach(a.Callsign, "05"));
            world.Issue(new ClearedToLand(a.Callsign, "05"));
        }

        world.Advance(300);

        Assert.Contains(world.Events, e => e is { Kind: SimEventKind.Landed, Callsign: "LEAD" });
        var ga = Assert.Single(world.Events, e => e.Kind == SimEventKind.GoAround);
        Assert.Equal(("TRAIL", "runway occupied"), (ga.Callsign, ga.Detail));
    }

    [Fact]
    public void A_heading_after_localizer_capture_breaks_off_the_approach()
    {
        var (world, aircraft) = Setup(OnApproach(10), Rwy.CourseDeg, 3000, 180);
        world.Issue(new ClearedApproach(aircraft.Callsign, "05"));
        world.Advance(5);
        Assert.True(aircraft.LocalizerCaptured);

        world.Issue(new Transmit(aircraft.Callsign, HeadingDeg: 360));
        world.Advance(60);

        Assert.Null(aircraft.ApproachRunway);
        Assert.Null(aircraft.Pilot.Approach);
        Assert.Equal(0, aircraft.HeadingDeg, 1e-6);
    }

    [Fact]
    public void An_altitude_after_localizer_capture_keeps_the_approach_and_descends_onto_the_glideslope()
    {
        // 從延長線上直進（SENDA）：飛機一許可 ILS 就截獲 localizer，但還在下滑道上方 1200 呎。
        // 這時叫它下降是正常做法，進場許可不能因此作廢，否則它會沿跑道航向飛出去。
        var (world, aircraft) = Setup(OnApproach(17), Rwy.CourseDeg, 6000, 180);
        world.Issue(new ClearedApproach(aircraft.Callsign, "05"));
        world.Advance(5);
        Assert.True(aircraft.LocalizerCaptured);

        world.Issue(new Transmit(aircraft.Callsign, AltitudeFt: 3000));
        world.Issue(new ClearedToLand(aircraft.Callsign, "05"));
        Fly(world, aircraft, 900);

        Assert.Contains(world.Events, e => e is { Kind: SimEventKind.Landed, Callsign: "KTR1" });
        Assert.DoesNotContain(world.Events, e => e.Kind == SimEventKind.GoAround);
    }

    [Fact]
    public void An_altitude_after_glideslope_capture_breaks_off_the_approach()
    {
        var (world, aircraft) = Setup(OnApproach(10), Rwy.CourseDeg, 3000, 180);
        world.Issue(new ClearedApproach(aircraft.Callsign, "05"));
        for (int i = 0; i < 400 && !aircraft.GlideslopeCaptured; i++)
        {
            world.Advance(World.TickSeconds);
        }

        Assert.True(aircraft.GlideslopeCaptured);
        world.Issue(new Transmit(aircraft.Callsign, AltitudeFt: 3000));
        world.Advance(10);

        Assert.Null(aircraft.ApproachRunway);
        Assert.Null(aircraft.Pilot.Approach);
    }

    [Fact]
    public void A_heading_before_capture_keeps_the_approach_armed()
    {
        // 「左轉 020，許可 ILS 進場」的先後順序不影響：截獲前給航向只是調整切入角。
        var (world, aircraft) = Setup(OnApproach(14, rightNm: 3), Rwy.CourseDeg - 10, 3000, 180);
        world.Issue(new ClearedApproach(aircraft.Callsign, "05"));
        world.Advance(2);
        world.Issue(new Transmit(aircraft.Callsign, HeadingDeg: Rwy.CourseDeg - 30));

        Fly(world, aircraft, 240);

        Assert.True(aircraft.LocalizerCaptured);
    }

    [Fact]
    public void Controller_go_around_flies_the_missed_approach()
    {
        var (world, aircraft) = Setup(OnApproach(6), Rwy.CourseDeg, 2000, 160);
        world.Issue(new ClearedApproach(aircraft.Callsign, "05"));
        world.Issue(new ClearedToLand(aircraft.Callsign, "05"));
        world.Advance(10);
        world.Issue(new GoAround(aircraft.Callsign));
        world.Advance(120);

        var ga = Assert.Single(world.Events, e => e.Kind == SimEventKind.GoAround);
        Assert.Null(ga.Detail);
        Assert.Equal(Rwy.MissedApproachAltFt, aircraft.AltitudeFt, 1e-6);
        Assert.Equal(aircraft.GoAroundSpeedKt, aircraft.IasKt, 1e-6);
        Assert.Equal(Rwy.CourseDeg, ((HeadingClearance)aircraft.Pilot.Lateral!.ReadBack).HeadingDeg);
        Assert.Contains(world.Radio, m => m.Text == "Going around, KTR1");
    }

    [Fact]
    public void Landing_clearance_is_only_offered_once_cleared_for_the_approach()
    {
        var (world, aircraft) = Setup(OnApproach(14), Rwy.CourseDeg, 3000, 180);
        Assert.False(SpecialCommands.IsAvailable(world, aircraft, SpecialCommand.ClearedToLand));
        Assert.True(SpecialCommands.IsAvailable(world, aircraft, SpecialCommand.ClearedIlsApproach));

        world.Issue(new ClearedApproach(aircraft.Callsign, "05"));
        world.Advance(1);

        Assert.True(SpecialCommands.IsAvailable(world, aircraft, SpecialCommand.ClearedToLand));
        Assert.True(SpecialCommands.IsAvailable(world, aircraft, SpecialCommand.GoAround));
        Assert.False(SpecialCommands.IsAvailable(world, aircraft, SpecialCommand.ClearedIlsApproach));
    }

    [Fact]
    public void A_command_to_an_aircraft_that_already_landed_is_ignored()
    {
        var world = new World(Airport);
        world.Issue(new Transmit("GONE1", HeadingDeg: 90));

        world.Advance(1);

        Assert.Empty(world.Radio);
    }
}
