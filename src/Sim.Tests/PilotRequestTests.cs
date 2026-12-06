using AtcSim.Sim.Data;
using static AtcSim.Sim.Tests.TestAircraft;

namespace AtcSim.Sim.Tests;

/// <summary>
/// 飛行員主動發話：管制員漏了該給的指令時，飛行員用真實的方式提醒，而且要早到還來得及補救。
/// 每種提醒只講一次，不能變成噪音。
/// </summary>
public class PilotRequestTests
{
    private static readonly DataCatalog Catalog = DataCatalog.LoadEmbedded();
    private static readonly AirportData Airport = Catalog.Airports["ZKES"];
    private static readonly Runway Rwy = Airport.Runways[0];
    private static readonly AircraftType B738 = Catalog.AircraftTypes["B738"];

    private static Vec2 OnApproach(double alongNm, double rightNm = 0) =>
        Rwy.Threshold.Move(Rwy.CourseDeg + 180, alongNm).Move(Rwy.CourseDeg + 90, rightNm);

    private static (World, Aircraft) Setup(Vec2 pos, double headingDeg, double altitudeFt, double iasKt)
    {
        var world = new World(Airport);
        var aircraft = new Aircraft("KTR1", B738, pos, headingDeg, altitudeFt, iasKt);
        world.Add(aircraft);
        return (world, aircraft);
    }

    private static List<RadioMessage> Said(World world, string contains) =>
        world.Radio.Where(m => m.Speaker == Speaker.Pilot && m.Text.Contains(contains)).ToList();

    [Fact]
    public void Without_landing_clearance_the_pilot_asks_for_it_early_enough_to_avoid_the_go_around()
    {
        var (world, aircraft) = Setup(OnApproach(10), Rwy.CourseDeg, 3000, 160);
        world.Issue(new ClearedApproach(aircraft.Callsign, "05"));

        while (!world.Events.Any(e => e.Kind == SimEventKind.GoAround) && world.TimeSeconds < 600)
        {
            world.Advance(World.TickSeconds);
        }

        var ask = Assert.Single(Said(world, "miles final runway"));
        Assert.Equal("KTR1, 4 miles final runway 05", ask.Text);
        var goAround = world.Events.First(e => e.Kind == SimEventKind.GoAround);
        double warningSec = (goAround.Tick - ask.Tick) * World.TickSeconds;
        Assert.True(warningSec >= 60, $"only {warningSec:F0}s between the request and the go-around");
    }

    [Fact]
    public void A_pilot_who_did_not_hear_the_landing_clearance_still_asks_for_it()
    {
        // 落地許可沒聽到，飛行員以為還沒拿到：照樣在 4 海浬要，管制員才有機會發現、重講。
        // 找一個進場許可聽到、落地許可沒聽到的種子。
        var model = PilotModel.Instant with { NoResponseChance = 0.5 };
        for (int seed = 0; seed < 50; seed++)
        {
            var world = new World(Airport, model, seed);
            var aircraft = new Aircraft("KTR1", B738, OnApproach(10), Rwy.CourseDeg, 3000, 160);
            world.Add(aircraft);
            world.Issue(new ClearedApproach(aircraft.Callsign, Rwy.Id));
            world.Advance(10);
            if (aircraft.ApproachRunway is null)
            {
                continue;
            }

            world.Issue(new ClearedToLand(aircraft.Callsign, Rwy.Id));
            world.Advance(10);
            if (aircraft.Pilot.Landing!.Phase != ClearancePhase.NoResponse)
            {
                continue;
            }

            while (aircraft.DistanceToThresholdNm > 3)
            {
                world.Advance(World.TickSeconds);
            }

            Assert.Single(Said(world, "miles final runway"));
            return;
        }

        Assert.Fail("no seed where the approach clearance was heard and the landing clearance was not");
    }

    [Fact]
    public void The_pilot_reports_established_when_the_localizer_is_captured_and_not_before()
    {
        // 從右側 30° 切入：許可 ILS 後還要飛一段才截獲，報告不能在許可時就講（那是在騙管制員）。
        var (world, aircraft) = Setup(OnApproach(14, rightNm: 3), Rwy.CourseDeg - 30, 3000, 180);
        world.Issue(new ClearedApproach(aircraft.Callsign, "05"));
        long? capturedTick = null;
        while (world.TimeSeconds < 400)
        {
            world.Advance(World.TickSeconds);
            if (aircraft.LocalizerCaptured && capturedTick is null)
            {
                capturedTick = world.Tick;
                Assert.Empty(Said(world, "established"));
            }
        }

        Assert.NotNull(capturedTick);
        var report = Assert.Single(Said(world, "established"));
        Assert.Equal("KTR1, established localizer runway 05", report.Text);
        double lateSec = (report.Tick - capturedTick.Value) * World.TickSeconds;
        Assert.True(lateSec <= 2, $"reported {lateSec:F1}s after capture");
    }

    [Fact]
    public void With_landing_clearance_the_pilot_does_not_ask()
    {
        var (world, aircraft) = Setup(OnApproach(10), Rwy.CourseDeg, 3000, 160);
        world.Issue(new ClearedApproach(aircraft.Callsign, "05"));
        world.Issue(new ClearedToLand(aircraft.Callsign, "05"));

        world.Advance(400);

        Assert.Contains(world.Events, e => e.Kind == SimEventKind.Landed);
        Assert.Empty(Said(world, "request"));
    }

    [Fact]
    public void Crossing_the_localizer_on_a_heading_without_approach_clearance_the_pilot_asks_once()
    {
        // 新手最常見的錯：引導到延長線卻忘了許可進場，飛機就穿過去一直飛。
        double heading = Heading.Normalize(Rwy.CourseDeg - 90);
        var (world, aircraft) = Setup(OnApproach(12, rightNm: 3), heading, 3000, 180);
        world.Issue(new Transmit(aircraft.Callsign, HeadingDeg: heading));

        world.Advance(180);

        var ask = Assert.Single(Said(world, "through the localizer"));
        Assert.Equal($"KTR1, through the localizer on heading {heading:000}, request approach clearance", ask.Text);
    }

    [Fact]
    public void Already_cleared_for_the_approach_the_pilot_does_not_ask_for_it_while_crossing()
    {
        // 許可了進場、但切入角超過 110° 截不到而穿過去：飛行員手上已經有許可，不會再要一次。
        double heading = Heading.Normalize(Rwy.CourseDeg - 130);
        var (world, aircraft) = Setup(OnApproach(12, rightNm: 2), heading, 3000, 180);
        world.Issue(new Transmit(aircraft.Callsign, HeadingDeg: heading));
        world.Issue(new ClearedApproach(aircraft.Callsign, "05"));

        world.Advance(120);

        Assert.True(Ils.CrossTrackNm(Rwy, aircraft.Position) < -1, "the test needs the aircraft to cross the localizer");
        Assert.False(aircraft.LocalizerCaptured);
        Assert.Empty(Said(world, "localizer"));
    }

    [Fact]
    public void Kept_high_close_to_the_runway_the_pilot_requests_lower_once()
    {
        // 15 海浬、6000 呎還在下滑道下方的範圍內；越飛越近、一直不給下降，才會開口。
        var (world, aircraft) = Setup(OnApproach(15), Rwy.CourseDeg, 6000, 180);
        world.Issue(new Transmit(aircraft.Callsign, HeadingDeg: Rwy.CourseDeg));

        world.Advance(10);
        Assert.Empty(Said(world, "request lower"));

        world.Advance(120);
        var ask = Assert.Single(Said(world, "request lower"));
        double along = Ils.AlongTrackNm(Rwy, aircraft.Position);
        Assert.True(along > Ils.StabilizationGateNm, $"asked too late, {along:F1}nm out");
    }

    [Fact]
    public void Descending_towards_the_glidepath_the_pilot_does_not_request_lower()
    {
        // 13 海浬、6000 呎已經比下滑道高出 1500 呎以上，但正在下降，飛行員知道管制員有在處理。
        var (world, aircraft) = Setup(OnApproach(13), Rwy.CourseDeg, 6000, 180);
        world.Issue(new Transmit(aircraft.Callsign, HeadingDeg: Rwy.CourseDeg, AltitudeFt: 3000));

        world.Advance(130);

        Assert.Empty(Said(world, "request lower"));
    }

    [Fact]
    public void Held_high_on_the_localizer_the_pilot_asks_for_lower_at_once_while_there_is_still_time()
    {
        // SENDA 在延長線上、6000 呎，比下滑道高約 1200 呎（不到 1500 呎的一般門檻）。對準後飛行員本來會照進場圖自己下降，
        // 但管制員又叫它維持 6000：照這樣永遠截不到下滑道。飛行員馬上要求下降，這時叫它下去還來得及落地；原本要等到 3 海浬才因太高重飛。
        var (world, aircraft) = Setup(OnApproach(15), Rwy.CourseDeg, 6000, 210);
        world.Issue(new ClearedApproach(aircraft.Callsign, "05"));
        world.Issue(new ClearedToLand(aircraft.Callsign, "05"));
        world.Advance(5);
        world.Issue(new Transmit(aircraft.Callsign, AltitudeFt: 6000));

        while (Said(world, "request lower").Count == 0 && world.TimeSeconds < 60)
        {
            world.Advance(World.TickSeconds);
        }

        Assert.Equal("KTR1, request lower", Assert.Single(Said(world, "request lower")).Text);
        Assert.True(aircraft.DistanceToThresholdNm > 14, $"asked at {aircraft.DistanceToThresholdNm:F1}nm");

        world.Issue(new Transmit(aircraft.Callsign, AltitudeFt: ClearanceGrid.MinAltitudeFt));
        world.Advance(400);
        Assert.Contains(world.Events, e => e.Kind == SimEventKind.Landed);
        Assert.Empty(Said(world, "unable"));
    }

    [Fact]
    public void A_pilot_who_cannot_get_down_in_time_says_so_long_before_the_go_around()
    {
        // 8 海浬、比下滑道高 900 呎、220 節：就算管制員給最低的 2000 呎，全力下降也追不上下滑道。
        // 飛行員一算出來就講，管制員還有一分多鐘可以帶它出去重來，而不是飛到 3 海浬才重飛（−15）。
        var (world, aircraft) = Setup(OnApproach(8), Rwy.CourseDeg, Ils.GlidepathFt(Rwy, 8) + 900, 220);
        world.Issue(new ClearedApproach(aircraft.Callsign, "05"));
        world.Issue(new ClearedToLand(aircraft.Callsign, "05"));
        world.Issue(new Transmit(aircraft.Callsign, AltitudeFt: ClearanceGrid.MinAltitudeFt));

        while (!world.Events.Any(e => e.Kind == SimEventKind.GoAround) && world.TimeSeconds < 400)
        {
            world.Advance(World.TickSeconds);
        }

        var unable = Assert.Single(Said(world, "unable to continue the approach"));
        Assert.Equal("KTR1, unable to continue the approach, too high, request vectors", unable.Text);
        var goAround = Assert.Single(world.Events, e => e.Kind == SimEventKind.GoAround);
        Assert.Equal("unstable approach, too high", goAround.Detail); // 管制員不理它，到檢查點照樣重飛
        Assert.True((goAround.Tick - unable.Tick) * World.TickSeconds >= 60, "too little warning");
    }

    [Fact]
    public void Held_too_fast_to_five_miles_the_pilot_says_it_cannot_slow_down_in_time()
    {
        // 管制員要它 230 節保持到 5 海浬：剩 2 海浬減不到進場速度 + 20。一截獲就講。
        var (world, aircraft) = Setup(OnApproach(14, rightNm: 2), Rwy.CourseDeg - 30, 3000, 230);
        world.Issue(new Transmit(aircraft.Callsign, SpeedKt: 230));
        world.Issue(new ClearedApproach(aircraft.Callsign, "05"));
        world.Issue(new ClearedToLand(aircraft.Callsign, "05"));

        while (Said(world, "unable").Count == 0 && world.TimeSeconds < 400)
        {
            world.Advance(World.TickSeconds);
        }

        Assert.Equal("KTR1, unable to continue the approach, too fast, request vectors", Assert.Single(Said(world, "unable")).Text);
        Assert.True(aircraft.DistanceToThresholdNm > 8, $"said at {aircraft.DistanceToThresholdNm:F1}nm");
    }

    /// <summary>
    /// 邊界上的太快也要講（2026-12-06 使用者：B738 給 220 節守到 5 海浬，飛行員沒講就在 3 海浬重飛；
    /// 「我想讓它飛快一點，節奏比較適中，它辦不到我就改給 210 節而已」）。誤報的代價只是改慢一點，所以太快寧可早講。
    /// 照那一局：三邊加速到 220、轉五邊截獲。不理它就重飛；聽到就改 210 節，照樣落地。
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Just_too_fast_is_still_warned_about_and_slowing_a_little_is_enough(bool slowDown)
    {
        var (world, aircraft) = Setup(OnApproach(13, rightNm: 2), Rwy.CourseDeg - 30, 3000, 220);
        world.Issue(new Transmit(aircraft.Callsign, SpeedKt: 220));
        world.Issue(new ClearedApproach(aircraft.Callsign, "05"));
        world.Issue(new ClearedToLand(aircraft.Callsign, "05"));

        RadioMessage? unable = null;
        while (world.TimeSeconds < 600 && world.Aircraft.Contains(aircraft)
            && !world.Events.Any(e => e.Kind is SimEventKind.GoAround or SimEventKind.Landed))
        {
            world.Advance(World.TickSeconds);
            if (unable is null && Said(world, "unable").FirstOrDefault() is { } said)
            {
                unable = said;
                Assert.Equal("KTR1, unable to continue the approach, too fast, request vectors", said.Text);
                Assert.True(aircraft.DistanceToThresholdNm > 8, $"said at {aircraft.DistanceToThresholdNm:F1}nm");
                if (slowDown)
                {
                    world.Issue(new Transmit(aircraft.Callsign, SpeedKt: 210));
                }
            }
        }

        Assert.NotNull(unable);
        if (slowDown)
        {
            Assert.Contains(world.Events, e => e.Kind == SimEventKind.Landed);
        }
        else
        {
            Assert.Equal("unstable approach, too fast", Assert.Single(world.Events, e => e.Kind == SimEventKind.GoAround).Detail);
        }
    }

    [Theory]
    [InlineData("B738", 10, 900)]
    [InlineData("A333", 12, 1200)] // 剛好在邊界上：寧可不講
    [InlineData("AT76", 10, 300)]
    [InlineData("B738", 12, 600)]
    public void A_pilot_who_will_make_it_never_cries_wolf(string type, double alongNm, double aboveFt)
    {
        // 說了 unable 就要真的辦不到，不然玩家會白白把能落地的飛機帶出去。這些都是能落地、而且貼近邊界的情況。
        var world = new World(Airport);
        var aircraft = new Aircraft("KTR1", Catalog.AircraftTypes[type], OnApproach(alongNm), Rwy.CourseDeg,
            Ils.GlidepathFt(Rwy, alongNm) + aboveFt, Math.Min(220, Catalog.AircraftTypes[type].MaxSpeedKt - 20));
        world.Add(aircraft);
        world.Issue(new ClearedApproach(aircraft.Callsign, "05"));
        world.Issue(new ClearedToLand(aircraft.Callsign, "05"));
        world.Issue(new Transmit(aircraft.Callsign, AltitudeFt: ClearanceGrid.MinAltitudeFt));

        world.Advance(400);

        Assert.Contains(world.Events, e => e.Kind == SimEventKind.Landed);
        Assert.Empty(Said(world, "unable"));
    }

    [Fact]
    public void Levelling_off_within_thirty_feet_of_the_glideslope_counts_as_making_it()
    {
        // 下到 2000 呎時剛好在下滑道下方 30 呎內：實際會截獲並落地。預測若要求「完全碰到」才算截獲，就會誤報 too high。
        var world = new World(Airport);
        var aircraft = new Aircraft("KTR1", Catalog.AircraftTypes["AT76"], OnApproach(13), Rwy.CourseDeg,
            Ils.GlidepathFt(Rwy, 13) + 900, 190);
        world.Add(aircraft);
        world.Issue(new ClearedApproach(aircraft.Callsign, "05"));
        world.Issue(new ClearedToLand(aircraft.Callsign, "05"));
        world.Issue(new Transmit(aircraft.Callsign, AltitudeFt: ClearanceGrid.MinAltitudeFt, SpeedKt: 190));

        world.Advance(400);

        Assert.Contains(world.Events, e => e.Kind == SimEventKind.Landed);
        Assert.Empty(Said(world, "unable"));
    }

    // 往北 20 海浬到 B，程序在 C 結束。
    private static readonly IReadOnlyList<RoutePoint> Route = new[]
    {
        new RoutePoint("A", new Vec2(0, 0), null, null),
        new RoutePoint("B", new Vec2(0, 20), null, null),
        new RoutePoint("C", new Vec2(10, 30), null, null),
    };

    [Fact]
    public void Approaching_the_end_of_the_procedure_the_pilot_asks_for_further_instructions_before_reaching_it()
    {
        var aircraft = At(altitudeFt: 6000, iasKt: 220, route: Route);
        var world = WorldWith(aircraft);
        RadioMessage? ask = null;
        bool completeWhenAsked = false;
        while (ask is null && world.TimeSeconds < 900)
        {
            world.Advance(World.TickSeconds);
            ask = Said(world, "further instructions").FirstOrDefault();
            completeWhenAsked = aircraft.RouteComplete;
        }

        Assert.NotNull(ask);
        Assert.Equal("TST1, approaching C, request further instructions", ask.Text);
        Assert.False(completeWhenAsked); // 是「快到了」，不是飛過了才講

        world.Advance(300);
        Assert.Single(Said(world, "further instructions"));
    }

    [Fact]
    public void Holding_for_a_long_time_the_pilot_asks_how_much_longer_once()
    {
        var aircraft = At(altitudeFt: 6000, iasKt: 220, route: Route);
        var world = WorldWith(aircraft);
        world.Advance(5);
        world.Issue(new HoldAt(aircraft.Callsign, "B"));

        world.Advance(7 * 60);
        Assert.Empty(Said(world, "hold?"));

        world.Advance(20 * 60);
        Assert.Equal("TST1, how much longer do you expect us to hold?", Assert.Single(Said(world, "hold?")).Text);
    }

    /// <summary>另一架剛對準、在 5.9 海浬五邊、還沒拿到落地許可：沒人給它許可，約兩分鐘後到決斷點重飛。</summary>
    private static Aircraft BlockFinal(World world)
    {
        var blocker = new Aircraft("BLK1", B738, OnApproach(5.9), Rwy.CourseDeg, 1900, 150);
        world.Add(blocker);
        world.Issue(new ClearedApproach(blocker.Callsign, Rwy.Id));
        return blocker;
    }

    private static bool WaitingForLandingClearance(Aircraft a) =>
        a is { Phase: FlightPhase.Airborne, LocalizerCaptured: true, LandingCleared: false };

    /// <summary>一步一步推進，在 <paramref name="blocker"/> 等落地許可的期間不能聽到 <paramref name="call"/>；回傳之後第一次聽到的時間。</summary>
    private static double FirstCallAfterTheBlock(World world, Aircraft blocker, string call, double untilSec)
    {
        bool blocked = false;
        while (world.TimeSeconds < untilSec)
        {
            bool before = WaitingForLandingClearance(blocker);
            int heard = Said(world, call).Count;
            world.Advance(World.TickSeconds);
            blocked |= before;
            Assert.False(before && WaitingForLandingClearance(blocker) && Said(world, call).Count > heard,
                $"'{call}' said at {world.TimeSeconds:F0}s while {blocker.Callsign} waited for its landing clearance");
            if (Said(world, call).Count > 0)
            {
                Assert.True(blocked, "the blocker never waited for a landing clearance, so nothing was tested");
                return world.TimeSeconds;
            }
        }

        Assert.Fail($"'{call}' never said");
        return 0;
    }

    [Fact]
    public void A_pilot_kept_high_waits_with_request_lower_while_another_aircraft_needs_its_landing_clearance()
    {
        var (world, aircraft) = Setup(OnApproach(15), Rwy.CourseDeg, 6000, 180);
        world.Issue(new Transmit(aircraft.Callsign, HeadingDeg: Rwy.CourseDeg));
        var blocker = BlockFinal(world);

        FirstCallAfterTheBlock(world, blocker, "request lower", 300);

        // 晚講也不能晚到沒用：要在 4 海浬（要落地許可的地方）之前。
        Assert.True(Ils.AlongTrackNm(Rwy, aircraft.Position) > 4, "the request came too late to be useful");
    }

    [Fact]
    public void A_holding_pilot_waits_with_how_much_longer_while_another_aircraft_needs_its_landing_clearance()
    {
        var aircraft = At(altitudeFt: 6000, iasKt: 220, route: Route);
        var world = new World(Airport); // 要有跑道，擋路的那架才進得了場
        world.Add(aircraft);
        world.Advance(5);
        world.Issue(new HoldAt(aircraft.Callsign, "B"));
        world.Advance(7.5 * 60);
        var blocker = BlockFinal(world);

        FirstCallAfterTheBlock(world, blocker, "hold?", 20 * 60);
    }

    private static Aircraft Departure()
    {
        var sid = Airport.Departures.First(s => s.Name == "NORTA1D");
        var route = sid.Fixes.Select(f => new RoutePoint(f.Fix, Airport.Fixes.First(x => x.Name == f.Fix).Pos, f.AltFt, f.SpeedKt)).ToList();
        return Aircraft.Departure("NAV1", B738, Rwy, route, sid.Name);
    }

    [Fact]
    public void A_departure_calls_ready_and_reminds_the_tower_once_if_left_waiting()
    {
        var world = new World(Airport);
        world.Add(Departure());

        world.Advance(1);
        Assert.Equal("NAV1, holding point runway 05, ready for departure", Assert.Single(world.Radio).Text);

        world.Advance(200);
        Assert.Single(world.Radio);

        world.Advance(600);
        Assert.Equal(2, world.Radio.Count);
        Assert.Equal("NAV1, still at the holding point runway 05, ready for departure", world.Radio[1].Text);
    }

    [Fact]
    public void A_departure_waits_with_its_ready_call_until_the_arrival_on_short_final_has_its_landing_clearance()
    {
        // 使用者回報：正在處理五邊上要落地的飛機，地上的飛機跑出來喊準備好起飛，佔掉要給落地許可的頻率。
        var world = new World(Airport);
        var arrival = new Aircraft("KTR1", B738, OnApproach(5.5), Rwy.CourseDeg, 1700, 150);
        world.Add(arrival);
        world.Issue(new ClearedApproach(arrival.Callsign, Rwy.Id));
        world.Advance(2);
        Assert.True(arrival.LocalizerCaptured);
        world.Add(Departure());

        world.Advance(30);
        Assert.Empty(Said(world, "ready for departure"));

        world.Issue(new ClearedToLand(arrival.Callsign, Rwy.Id));
        world.Advance(5);
        Assert.Single(Said(world, "ready for departure"));
    }

    [Fact]
    public void Routine_calls_leave_the_controller_a_gap_after_an_exchange()
    {
        // 一輪問答剛結束，管制員常常還有下一句：不急的話先聽三秒再講。
        // 要落地許可是急的，頻率一空就講（FrequencyTests.A_request_that_comes_up_while_the_frequency_is_busy_is_said_when_it_clears_not_dropped）。
        var model = new PilotModel(1, 1, 0.5, 0.5, 0, 0, SpeechWordsPerSec: 3);
        var world = new World(Airport, model);
        var other = new Aircraft("KTR9", B738, Rwy.Threshold.Move(Rwy.CourseDeg + 90, 30), 0, 9000, 250);
        world.Add(other);
        world.Add(Departure());
        world.Issue(new Transmit(other.Callsign, HeadingDeg: 90));

        world.Advance(30);

        var readback = world.Radio.Single(m => m is { Callsign: "KTR9", Speaker: Speaker.Pilot });
        var ready = Assert.Single(Said(world, "ready for departure"));
        Assert.Equal(World.RoutineCallGapSec, (ready.Tick - readback.EndTick) * World.TickSeconds);
    }

    [Fact]
    public void A_departure_cleared_for_takeoff_does_not_remind()
    {
        var world = new World(Airport);
        var departure = Departure();
        world.Add(departure);
        world.Advance(1);
        world.Issue(new ClearedForTakeoff(departure.Callsign));

        world.Advance(600);

        Assert.Empty(Said(world, "still at the holding point"));
    }
}
