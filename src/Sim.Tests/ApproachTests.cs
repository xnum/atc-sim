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
        // 對準後管制員又叫它維持 6000：飛行員照做、不照進場圖下降，下滑道永遠在下面，到 1000 呎檢查點就重飛。
        var (world, aircraft) = Setup(OnApproach(15), Rwy.CourseDeg, 6000, 180);
        world.Issue(new ClearedApproach(aircraft.Callsign, "05"));
        world.Issue(new ClearedToLand(aircraft.Callsign, "05"));
        world.Advance(5);
        Assert.True(aircraft.LocalizerCaptured);
        world.Issue(new Transmit(aircraft.Callsign, AltitudeFt: 6000));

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
    public void High_and_fast_on_final_cannot_dive_onto_the_glideslope_in_time()
    {
        // 8 海浬、比下滑道高 900 呎、220 節：要追下滑道就減不了速，飛得快每呎下降吃掉的距離更多，
        // 降到 1500 呎時下滑道已經在下面了。沒有能量耦合時邊降邊減到 175 節，追得上、落得了地。
        var (world, aircraft) = Setup(OnApproach(8), Rwy.CourseDeg, Ils.GlidepathFt(Rwy, 8) + 900, 220);
        world.Issue(new ClearedApproach(aircraft.Callsign, "05"));
        world.Issue(new ClearedToLand(aircraft.Callsign, "05"));
        world.Issue(new Transmit(aircraft.Callsign, AltitudeFt: 1500));

        Fly(world, aircraft, 400);

        var ga = Assert.Single(world.Events, e => e.Kind == SimEventKind.GoAround);
        Assert.Contains("too high", ga.Detail);
    }

    [Fact]
    public void Slightly_high_on_final_with_room_to_spare_still_lands()
    {
        // 同樣 220 節、高 900 呎，但在 10 海浬就叫下降：距離夠，從上方截獲下滑道再減速。
        var (world, aircraft) = Setup(OnApproach(10), Rwy.CourseDeg, Ils.GlidepathFt(Rwy, 10) + 900, 220);
        world.Issue(new ClearedApproach(aircraft.Callsign, "05"));
        world.Issue(new ClearedToLand(aircraft.Callsign, "05"));
        world.Issue(new Transmit(aircraft.Callsign, AltitudeFt: 1500));

        Fly(world, aircraft, 400);

        Assert.DoesNotContain(world.Events, e => e.Kind == SimEventKind.GoAround);
        Assert.Contains(world.Events, e => e.Kind == SimEventKind.Landed);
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
    public void An_altitude_on_the_glideslope_is_unable_and_the_approach_continues()
    {
        // 截獲下滑道後高度由下滑道決定：飛行員回 Unable 並繼續進場，不會默默放棄落地、沿跑道航向飛出去。
        // 要中斷進場就用重飛。
        var (world, aircraft) = Setup(OnApproach(10), Rwy.CourseDeg, 3000, 180);
        world.Issue(new ClearedApproach(aircraft.Callsign, "05"));
        world.Issue(new ClearedToLand(aircraft.Callsign, "05"));
        for (int i = 0; i < 400 && !aircraft.GlideslopeCaptured; i++)
        {
            world.Advance(World.TickSeconds);
        }

        Assert.True(aircraft.GlideslopeCaptured);
        world.Issue(new Transmit(aircraft.Callsign, AltitudeFt: 2000));
        world.Advance(1);

        Assert.Equal("Unable 2000 feet, established on the glide path, KTR1", world.Radio[^1].Text);
        Assert.Equal(ClearancePhase.Unable, aircraft.Pilot.Altitude!.Phase);
        Fly(world, aircraft, 600);
        Assert.Contains(world.Events, e => e is { Kind: SimEventKind.Landed, Callsign: "KTR1" });
    }

    /// <summary>複誦 4 秒、執行再 3 秒：截獲前幾秒說的話，執行時已經截獲了。</summary>
    private static readonly PilotModel SlowPilot = PilotModel.Instant with { ReadbackDelayMinSec = 4, ReadbackDelayMaxSec = 4, ExecutionDelayMinSec = 3, ExecutionDelayMaxSec = 3 };

    [Fact]
    public void An_altitude_said_just_before_glideslope_capture_does_not_cancel_the_approach()
    {
        // 玩家回報的 bug：下降指令在截獲下滑道前說出，執行時已經截獲，以前被當成「截獲後給高度」而取消進場，飛機飛過機場。
        var world = new World(Airport, SlowPilot);
        var aircraft = new Aircraft("KTR1", B738, OnApproach(14), Rwy.CourseDeg, 4000, 180);
        world.Add(aircraft);
        world.Issue(new ClearedApproach(aircraft.Callsign, "05"));
        world.Issue(new ClearedToLand(aircraft.Callsign, "05"));
        while (Ils.GlidepathFt(Rwy, Ils.AlongTrackNm(Rwy, aircraft.Position)) - aircraft.AltitudeFt > 100)
        {
            world.Advance(World.TickSeconds);
        }

        Assert.True(aircraft.LocalizerCaptured && !aircraft.GlideslopeCaptured);
        world.Issue(new Transmit(aircraft.Callsign, AltitudeFt: 3000));
        double? capturedAt = null, executedAt = null;
        for (int i = 0; i < 80; i++)
        {
            world.Advance(World.TickSeconds);
            capturedAt ??= aircraft.GlideslopeCaptured ? world.TimeSeconds : null;
            executedAt ??= aircraft.Pilot.Altitude is null or { Phase: ClearancePhase.Executing } ? world.TimeSeconds : null;
        }

        Assert.True(capturedAt < executedAt, $"the race needs capture ({capturedAt}) before execution ({executedAt})");
        Fly(world, aircraft, 600);
        Assert.Contains(world.Events, e => e is { Kind: SimEventKind.Landed, Callsign: "KTR1" });
    }

    [Fact]
    public void An_intercept_heading_said_just_before_localizer_capture_does_not_cancel_the_approach()
    {
        // 同一個時間差：「左轉 030 切入」說完、飛行員還沒執行就截獲了 localizer，那仍然是切入航向，不是中斷進場。
        double interceptHeading = Rwy.CourseDeg - 30;
        World Start(out Aircraft aircraft)
        {
            var world = new World(Airport, SlowPilot);
            aircraft = new Aircraft("KTR1", B738, OnApproach(14, rightNm: 2), interceptHeading, 3000, 180);
            world.Add(aircraft);
            world.Issue(new ClearedApproach(aircraft.Callsign, "05"));
            world.Issue(new ClearedToLand(aircraft.Callsign, "05"));
            return world;
        }

        // 先試飛一次找出截獲時間，再在截獲前 5 秒說航向。
        var probe = Start(out var probeAircraft);
        while (!probeAircraft.LocalizerCaptured)
        {
            probe.Advance(World.TickSeconds);
        }

        var world = Start(out var aircraft);
        world.Advance(probe.TimeSeconds - 5);
        Assert.False(aircraft.LocalizerCaptured);
        world.Issue(new Transmit(aircraft.Callsign, HeadingDeg: interceptHeading));
        world.Advance(10);

        Assert.True(aircraft.LocalizerCaptured, "the heading must not break off the approach");
        Fly(world, aircraft, 600);
        Assert.Contains(world.Events, e => e is { Kind: SimEventKind.Landed, Callsign: "KTR1" });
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

    [Fact]
    public void Keeping_the_altitude_with_the_approach_clearance_is_maintain_until_established_and_changing_it_is_descend_to()
    {
        // ICAO：maintain 不能拿來代替 climb / descend。高度不變時才說「maintain 3000 feet until established on the localizer」，
        // 要下降就是「descend to」；複誦照同樣的字念回來。
        var (world, aircraft) = Setup(OnApproach(16, rightNm: 4), 0, 3000, 210);
        world.Issue(new Transmit(aircraft.Callsign, HeadingDeg: 20, AltitudeFt: 3000));
        world.Issue(new ClearedApproach(aircraft.Callsign, "05"));
        world.Advance(10);

        Assert.Contains(world.Radio, m => m.Speaker == Speaker.Controller
            && m.Text == "KTR1, turn right heading 020, maintain 3000 feet until established on the localizer, cleared ILS approach runway 05");
        Assert.Contains(world.Radio, m => m.Speaker == Speaker.Pilot
            && m.Text == "Right heading 020, maintain 3000 feet until established, cleared ILS approach runway 05, KTR1");
    }

    [Fact]
    public void The_intercept_vector_and_the_approach_clearance_go_out_as_one_call_like_a_real_controller_says_it()
    {
        // 真實管制員一句講完：「turn left heading 020, descend to 3000 feet, cleared ILS approach」
        // （紐約、Buffalo、布拉格的逐字稿都是這樣，見 docs/transcript-research.md）。面板同時送出航向、高度、速度和進場許可，
        // 要只占一次頻率；而且同一句裡的航向是切入用的，不能把剛給的進場許可當成被中斷。
        var (world, aircraft) = Setup(OnApproach(16, rightNm: 4), 0, 5000, 210);
        world.Issue(new Transmit(aircraft.Callsign, HeadingDeg: 20, AltitudeFt: 3000, SpeedKt: 180));
        world.Issue(new ClearedApproach(aircraft.Callsign, "05"));
        world.Issue(new ClearedToLand(aircraft.Callsign, "05"));
        world.Advance(World.TickSeconds);
        world.Advance(5);

        var calls = world.Radio.Where(m => m.Speaker == Speaker.Controller).ToList();
        Assert.Matches(
            "^KTR1, turn right heading 020, descend to 3000 feet, cleared ILS approach runway 05, "
            + $"reduce speed to 180 knots, runway 05, cleared to land, {WeatherTests.WindPattern}$",
            Assert.Single(calls).Text);
        Assert.Contains(world.Radio, m => m.Speaker == Speaker.Pilot && m.Text
            == "Right heading 020, descend to 3000 feet, cleared ILS approach runway 05, speed 180 knots, cleared to land runway 05, KTR1");

        Fly(world, aircraft, 900);
        Assert.Contains(world.Events, e => e is { Kind: SimEventKind.Landed, Callsign: "KTR1" });
        Assert.DoesNotContain(world.Events, e => e.Kind == SimEventKind.GoAround);
    }
}
