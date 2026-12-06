using AtcSim.Sim.Data;

namespace AtcSim.Sim.Tests;

public class DepartureTests
{
    private static readonly DataCatalog Catalog = DataCatalog.LoadEmbedded();
    private static readonly AirportData Airport = Catalog.Airports["ZKES"];
    private static readonly Runway Rwy = Airport.Runways[0];
    private static readonly Sid Norta = Airport.Departures.First(s => s.Name == "NORTA1D");

    private static Aircraft Departure(string callsign, string type = "B738") =>
        Aircraft.Departure(callsign, Catalog.AircraftTypes[type], Rwy,
            Norta.Fixes.Select(f => new RoutePoint(f.Fix, Airport.Fixes.First(x => x.Name == f.Fix).Pos, f.AltFt, f.SpeedKt)).ToList(),
            Norta.Name);

    private static (World, Aircraft) Setup(string type = "B738")
    {
        var world = new World(Airport);
        var aircraft = Departure("KTR1", type);
        world.Add(aircraft);
        return (world, aircraft);
    }

    /// <summary>每一步跑一次 check，直到條件成立或時間到；回傳經過的秒數（沒成立回傳 -1）。</summary>
    private static double RunUntil(World world, Func<bool> condition, double maxSeconds)
    {
        double start = world.TimeSeconds;
        while (world.TimeSeconds - start < maxSeconds)
        {
            if (condition())
            {
                return world.TimeSeconds - start;
            }

            world.Advance(World.TickSeconds);
        }

        return -1;
    }

    [Fact]
    public void A_vectored_departure_sent_back_to_its_sid_is_told_to_climb_via_sid_to_the_top_altitude()
    {
        // ICAO 的「climb via SID to (level)」：離場機回到 SID 是往上爬到 SID 頂，不能講成到場機的「descend via STAR」。
        var (world, aircraft) = Setup();
        world.Issue(new ClearedForTakeoff("KTR1"));
        RunUntil(world, () => aircraft.AltitudeFt > 2000, 300);
        world.Issue(new AssignHeading("KTR1", 90));
        world.Advance(20);
        world.Issue(new ResumeOwnNavigation("KTR1"));
        world.Advance(20);

        string top = $"{Norta.Fixes[^1].AltFt!.Value:0} feet";
        Assert.Contains(world.Radio, m => m.Speaker == Speaker.Controller && m.Text.EndsWith($", climb via SID to {top}", StringComparison.Ordinal));
        Assert.Contains(world.Radio, m => m.Speaker == Speaker.Pilot && m.Text.EndsWith($", climb via SID to {top}, KTR1", StringComparison.Ordinal));
    }

    [Fact]
    public void Cleared_for_takeoff_from_the_holding_point_flies_the_sid_and_is_handed_off()
    {
        // 完整的離場：滑進跑道、滑跑、離地、跑道航向爬到 400 呎才轉、照 SID 爬升、出 30 海浬交給區管。
        var (world, aircraft) = Setup();
        world.Issue(new ClearedForTakeoff("KTR1"));

        Assert.True(RunUntil(world, () => aircraft.Phase == FlightPhase.TakeoffRoll, 60) > 15, "lines up before rolling");
        Assert.True(RunUntil(world, () => aircraft.Phase == FlightPhase.Airborne, 120) > 0);
        world.Advance(World.TickSeconds); // 飛行員下一步才發現已離地
        Assert.Null(world.Aircraft.Single().Pilot.Ground);

        double headingBelowTurnHeight = 0;
        RunUntil(world, () =>
        {
            if (aircraft.AltitudeFt < Rwy.ElevationFt + 350)
            {
                headingBelowTurnHeight = Math.Max(headingBelowTurnHeight, Math.Abs(Heading.ShortestDelta(aircraft.HeadingDeg, Rwy.CourseDeg)));
            }

            return aircraft.HandedOff;
        }, 900);

        Assert.True(headingBelowTurnHeight < 1, $"turned {headingBelowTurnHeight:F0}° below 400ft");
        Assert.True(aircraft.HandedOff);
        Assert.Equal(Norta.Fixes[^1].AltFt!.Value, aircraft.AltitudeFt, 1);
        Assert.Single(world.Events, e => e is { Kind: SimEventKind.Departed, Callsign: "KTR1" });
        Assert.Equal(10, world.Score);

        // 交給區管後不在頻道上：指令不生效，飛出範圍也不算管制員的錯。
        world.Issue(new Transmit("KTR1", HeadingDeg: 180));
        RunUntil(world, () => !world.Aircraft.Contains(aircraft), 1200);
        Assert.DoesNotContain(world.Radio, m => m.Text.Contains("180"));
        Assert.DoesNotContain(world.Events, e => e.Kind == SimEventKind.LeftAirspace);
    }

    [Fact]
    public void Line_up_and_wait_holds_on_the_runway_until_cleared()
    {
        var (world, aircraft) = Setup();
        world.Issue(new LineUpAndWait("KTR1"));
        world.Advance(120);

        Assert.Equal(FlightPhase.LinedUp, aircraft.Phase);
        Assert.Equal(0, aircraft.IasKt);
        Assert.Contains(world.Radio, m => m.Text == "Line up and wait runway 05, KTR1");
        Assert.True(world.IsRunwayOccupied(Rwy));

        world.Issue(new ClearedForTakeoff("KTR1"));
        Assert.True(RunUntil(world, () => aircraft.Phase == FlightPhase.TakeoffRoll, 5) >= 0, "rolls at once when already lined up");
    }

    [Fact]
    public void A_lined_up_aircraft_does_not_roll_until_the_previous_departure_leaves_the_runway()
    {
        // 進跑道等待在前一架起飛滑跑的後面：第二架就算拿到起飛許可，也要等前一架離開跑道（400 呎或跑道尾）。
        var world = new World(Airport);
        var first = Departure("KTR1");
        var second = Departure("KTR2");
        world.Add(first);
        world.Add(second);
        world.Issue(new ClearedForTakeoff("KTR1"));
        RunUntil(world, () => first.Phase == FlightPhase.TakeoffRoll, 60);
        world.Issue(new ClearedForTakeoff("KTR2"));

        bool rolledWhileOccupied = false;
        RunUntil(world, () =>
        {
            rolledWhileOccupied |= second.Phase == FlightPhase.TakeoffRoll && first.OnRunway is not null;
            return second.Phase == FlightPhase.Airborne;
        }, 300);

        Assert.False(rolledWhileOccupied);
        Assert.Equal(FlightPhase.Airborne, second.Phase);
    }

    [Fact]
    public void Cancelling_takeoff_early_stops_on_the_runway()
    {
        var (world, aircraft) = Setup();
        world.Issue(new ClearedForTakeoff("KTR1"));
        RunUntil(world, () => aircraft.IasKt >= 40, 120);
        world.Issue(new CancelTakeoff("KTR1"));
        world.Advance(60);

        Assert.Equal(FlightPhase.LinedUp, aircraft.Phase);
        Assert.Equal(0, aircraft.IasKt);
        Assert.Contains(world.Radio, m => m.Text == "Holding, KTR1");
    }

    [Fact]
    public void Cancelling_takeoff_above_80_knots_is_refused_and_the_aircraft_gets_airborne()
    {
        // 高速中止起飛比繼續起飛危險，飛行員拒絕；玩家要看得到「沒停下來」。
        var (world, aircraft) = Setup();
        world.Issue(new ClearedForTakeoff("KTR1"));
        RunUntil(world, () => aircraft.IasKt >= 100, 120);
        world.Issue(new CancelTakeoff("KTR1"));
        world.Advance(60);

        Assert.Equal(FlightPhase.Airborne, aircraft.Phase);
        Assert.Contains(world.Radio, m => m.Text == "Unable to stop, continuing takeoff, KTR1");
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(150, false)]
    public void A_medium_rolling_less_than_two_minutes_after_a_heavy_is_a_wake_violation(double clearAfterSec, bool violation)
    {
        // 第二架在 Heavy 滑跑後就進跑道等待；起飛許可在 Heavy 開始滑跑後 clearAfterSec 秒才給。
        // 馬上給的話，它一等跑道淨空就滑跑，離 Heavy 滑跑不到兩分鐘。
        var world = new World(Airport);
        var heavy = Departure("HVY1", "A333");
        var medium = Departure("MED1", "B738");
        world.Add(heavy);
        world.Add(medium);
        world.Issue(new ClearedForTakeoff("HVY1"));
        RunUntil(world, () => heavy.Phase == FlightPhase.TakeoffRoll, 60);
        world.Issue(new LineUpAndWait("MED1"));
        RunUntil(world, () => false, clearAfterSec);
        world.Issue(new ClearedForTakeoff("MED1"));
        RunUntil(world, () => medium.Phase == FlightPhase.Airborne, 300);
        Assert.Equal(FlightPhase.Airborne, medium.Phase);

        var wake = world.Events.Where(e => e.Kind == SimEventKind.WakeViolation).ToList();
        Assert.Equal(violation, wake.Count == 1);
        if (violation)
        {
            Assert.Equal(("MED1", "HVY1", "2min"), (wake[0].Callsign, wake[0].Other, wake[0].Detail));
        }
    }

    [Fact]
    public void Clearing_a_medium_the_moment_the_wake_countdown_reaches_zero_is_not_a_wake_violation()
    {
        // 進度條的碼錶要和記尾流用的是同一個時間：從 Heavy 開始滑跑算兩分鐘，歸零就能放，不會被扣分；
        // 也不能保守太多，歸零時離 Heavy 開始滑跑就是兩分鐘。
        var world = new World(Airport);
        var heavy = Departure("HVY1", "A333");
        var medium = Departure("MED1", "B738");
        world.Add(heavy);
        world.Add(medium);
        Assert.Equal(0, world.DepartureWakeWaitSec(world.ActiveRunway!));
        world.Issue(new ClearedForTakeoff("HVY1"));
        RunUntil(world, () => heavy.Phase == FlightPhase.TakeoffRoll, 60);
        double rollAt = world.TimeSeconds;
        Assert.InRange(world.DepartureWakeWaitSec(world.ActiveRunway!), World.DepartureWakeSec - 1, World.DepartureWakeSec);
        world.Issue(new LineUpAndWait("MED1"));
        RunUntil(world, () => world.DepartureWakeWaitSec(world.ActiveRunway!) == 0, 300);
        Assert.InRange(world.TimeSeconds - rollAt, World.DepartureWakeSec - 1, World.DepartureWakeSec + 1);

        world.Issue(new ClearedForTakeoff("MED1"));
        RunUntil(world, () => medium.Phase == FlightPhase.Airborne, 300);
        Assert.Equal(FlightPhase.Airborne, medium.Phase);
        Assert.DoesNotContain(world.Events, e => e.Kind == SimEventKind.WakeViolation);
        Assert.Equal(0, world.DepartureWakeWaitSec(world.ActiveRunway!)); // 後面是 Medium，不用再等
    }

    [Fact]
    public void A_departure_lifting_off_ahead_of_an_arrival_on_short_final_is_not_a_loss_of_separation()
    {
        // 短五邊和剛起飛的飛機是塔台的跑道間隔，不套用雷達 3 海浬／1000 呎。
        var (world, departure) = Setup();
        world.Issue(new ClearedForTakeoff("KTR1"));
        RunUntil(world, () => departure.Phase == FlightPhase.TakeoffRoll, 60);

        var arrivalPos = Rwy.Threshold.Move(Rwy.CourseDeg + 180, 4.5);
        var arrival = new Aircraft("ARR1", Catalog.AircraftTypes["B738"], arrivalPos, Rwy.CourseDeg, Ils.GlidepathFt(Rwy, 4.5), 150);
        world.Add(arrival);
        world.Issue(new ClearedApproach("ARR1", "05"));
        world.Issue(new ClearedToLand("ARR1", "05"));
        RunUntil(world, () => arrival.Phase == FlightPhase.Rollout, 300);

        Assert.True(Vec2.Distance(departure.Position, arrival.Position) < SeparationMonitor.LateralNm + 3, "test must bring them close");
        Assert.DoesNotContain(world.Events, e => e.Kind == SimEventKind.LossOfSeparation);
    }

    public enum AfterGoAround { TurnAway, Nothing, SeparateVerticallyThenConverge, DepartureStillLiningUp }

    [Theory]
    [InlineData(AfterGoAround.TurnAway)]
    [InlineData(AfterGoAround.Nothing)]
    [InlineData(AfterGoAround.SeparateVerticallyThenConverge)]
    [InlineData(AfterGoAround.DepartureStillLiningUp)]
    public void A_go_around_over_a_departure_that_just_lifted_off_costs_a_loss_of_separation_only_if_left_unresolved(AfterGoAround action)
    {
        // 2026-12-06 文字試玩：放行得太晚，到場機在決斷高度因跑道上的離場機重飛（−15），同一刻又被判兩架失隔（−50）。
        // 貼在一起是同一件事，已經算在重飛裡；玩家馬上把一架轉開就不再扣。兩分鐘還沒拉開，才算失隔。
        var (world, departure) = Setup("AT76");
        var arrivalPos = Rwy.Threshold.Move(Rwy.CourseDeg + 180, 4.5);
        var arrival = new Aircraft("ARR1", Catalog.AircraftTypes["B738"], arrivalPos, Rwy.CourseDeg, Ils.GlidepathFt(Rwy, 4.5), 145);
        world.Add(arrival);
        world.Issue(new ClearedApproach("ARR1", "05"));
        world.Issue(new ClearedToLand("ARR1", "05"));
        bool liningUp = action == AfterGoAround.DepartureStillLiningUp;
        RunUntil(world, () => Ils.AlongTrackNm(Rwy, arrival.Position) <= (liningUp ? 1.3 : 3.1), 120);
        world.Issue(new ClearedForTakeoff("KTR1"));

        RunUntil(world, () => world.Events.Any(e => e.Kind == SimEventKind.GoAround), 120);
        var goAround = Assert.Single(world.Events, e => e.Kind == SimEventKind.GoAround);
        Assert.Equal(("ARR1", "runway occupied"), (goAround.Callsign, goAround.Detail));
        if (liningUp)
        {
            // 還在進跑道：等它離地時，重飛的那架已經在上面一千多呎，但離場機會一路爬穿它的高度。
            Assert.Equal(FlightPhase.LiningUp, departure.Phase);
        }
        else
        {
            Assert.Equal(FlightPhase.Airborne, departure.Phase); // 剛離地、還沒離開跑道：兩架上下前後不到 2 海浬
            Assert.True(Vec2.Distance(departure.Position, arrival.Position) < SeparationMonitor.LateralNm);
        }

        world.Advance(2);
        if (action == AfterGoAround.TurnAway)
        {
            world.Issue(new Transmit("ARR1", 110, TurnDirection.Right));
        }
        else if (action == AfterGoAround.SeparateVerticallyThenConverge)
        {
            // 重飛的爬 4000、離場機停在 2000：上下差到 1000 呎就真的拉開了。之後又把重飛的叫到 2000，是新的失隔，不等兩分鐘。
            world.Issue(new Transmit("ARR1", AltitudeFt: 4000));
            world.Issue(new Transmit("KTR1", AltitudeFt: 2000));
            RunUntil(world, () => Math.Abs(Math.Round(departure.AltitudeFt / 100) - Math.Round(arrival.AltitudeFt / 100)) * 100 >= SeparationMonitor.VerticalFt, 90);
            world.Advance(1);
            world.Issue(new Transmit("ARR1", AltitudeFt: 2000));
        }

        double? separatedAt = null;
        while (world.TimeSeconds - goAround.Tick * World.TickSeconds < 150)
        {
            world.Advance(World.TickSeconds);
            if (separatedAt is null && (Vec2.Distance(departure.Position, arrival.Position) >= SeparationMonitor.LateralNm
                    || Math.Abs(Math.Round(departure.AltitudeFt / 100) - Math.Round(arrival.AltitudeFt / 100)) * 100 >= SeparationMonitor.VerticalFt))
            {
                separatedAt = world.TimeSeconds - goAround.Tick * World.TickSeconds;
            }
        }

        var losses = world.Events.Where(e => e.Kind == SimEventKind.LossOfSeparation)
            .Select(e => e.Tick * World.TickSeconds - goAround.Tick * World.TickSeconds).ToList();
        if (action == AfterGoAround.TurnAway)
        {
            Assert.Empty(losses);
        }
        else if (action == AfterGoAround.SeparateVerticallyThenConverge)
        {
            Assert.NotNull(separatedAt);
            Assert.InRange(losses.First(), separatedAt!.Value, SeparationMonitor.GoAroundGraceSec - 5);
        }
        else if (liningUp)
        {
            // 離地那一刻上下差一千多呎不算拉開：沒人處理，到兩分鐘才算。
            Assert.All(losses, t => Assert.True(t >= SeparationMonitor.GoAroundGraceSec, $"charged {t:0}s after the go-around"));
        }
        else
        {
            // 兩架一起沿跑道方向爬升，一直不到 3 海浬、1000 呎：兩分鐘沒處理，照常算失隔。
            Assert.Null(separatedAt);
            Assert.InRange(losses.First(), SeparationMonitor.GoAroundGraceSec, SeparationMonitor.GoAroundGraceSec + 1);
        }
    }

    [Fact]
    public void Two_takeoff_clearances_in_a_row_never_put_two_aircraft_on_the_threshold()
    {
        // 選單在飛行員執行前看不出別架要進跑道，玩家可能連點兩架。第二架飛行員看到跑道頭有人就回 Unable，
        // 留在等待點；跑道不能因此卡死。
        var world = new World(Airport);
        var first = Departure("KTR1");
        var second = Departure("KTR2");
        world.Add(first);
        world.Add(second);
        world.Issue(new ClearedForTakeoff("KTR1"));
        world.Issue(new ClearedForTakeoff("KTR2"));
        RunUntil(world, () => first.Phase == FlightPhase.Airborne, 120);

        Assert.Equal(FlightPhase.Airborne, first.Phase);
        Assert.Equal(FlightPhase.Holding, second.Phase);
        Assert.Equal(ClearancePhase.Unable, second.Pilot.Ground?.Phase);
        Assert.Contains(world.Radio, m => m.Callsign == "KTR2" && m.Text.StartsWith("Unable"));

        world.Issue(new ClearedForTakeoff("KTR2"));
        Assert.True(RunUntil(world, () => second.Phase == FlightPhase.Airborne, 200) >= 0, "second departure is not stuck");
    }

    [Fact]
    public void A_rejected_takeoff_ahead_of_a_lined_up_aircraft_does_not_deadlock_the_runway()
    {
        // 前機滑跑中、後機進跑道等待；前機中止起飛停在跑道中段。前機在前面，可以先走，後機等它離開跑道。
        var world = new World(Airport);
        var first = Departure("KTR1");
        var second = Departure("KTR2");
        world.Add(first);
        world.Add(second);
        world.Issue(new ClearedForTakeoff("KTR1"));
        RunUntil(world, () => first.Phase == FlightPhase.TakeoffRoll, 60);
        world.Issue(new LineUpAndWait("KTR2"));
        RunUntil(world, () => first.IasKt >= 40, 60);
        world.Issue(new CancelTakeoff("KTR1"));
        RunUntil(world, () => first.Phase == FlightPhase.LinedUp && second.Phase == FlightPhase.LinedUp, 60);
        Assert.Equal((FlightPhase.LinedUp, FlightPhase.LinedUp), (first.Phase, second.Phase));

        world.Issue(new ClearedForTakeoff("KTR1"));
        world.Issue(new ClearedForTakeoff("KTR2"));
        RunUntil(world, () => second.Phase == FlightPhase.Airborne, 300);

        Assert.Equal((FlightPhase.Airborne, FlightPhase.Airborne), (first.Phase, second.Phase));
    }

    [Fact]
    public void A_departure_vectored_off_the_sid_keeps_climbing_to_the_sid_altitude()
    {
        // 起飛許可本身就含 SID 頂高度：給航向不應該讓它在幾百呎改平。
        var (world, aircraft) = Setup();
        world.Issue(new ClearedForTakeoff("KTR1"));
        RunUntil(world, () => aircraft.AltitudeFt > Rwy.ElevationFt + 800, 200);
        world.Issue(new Transmit("KTR1", HeadingDeg: 90));
        world.Advance(300);

        Assert.Equal(Norta.Fixes[^1].AltFt!.Value, aircraft.AltitudeFt, 1);
    }

    [Fact]
    public void Handed_off_aircraft_are_off_frequency_and_off_the_separation_monitor()
    {
        // 交接後的飛機玩家管不到：選單全停用，和別人靠近也不算失隔。
        var (world, aircraft) = Setup();
        world.Issue(new ClearedForTakeoff("KTR1"));
        RunUntil(world, () => aircraft.HandedOff, 900);
        var intruder = new Aircraft("ARR9", Catalog.AircraftTypes["B738"], aircraft.Position.Move(aircraft.HeadingDeg, 2),
            aircraft.HeadingDeg + 180, aircraft.AltitudeFt, 250);
        world.Add(intruder);
        world.Advance(60);

        Assert.DoesNotContain(world.Events, e => e.Kind == SimEventKind.LossOfSeparation);
        Assert.All(SpecialCommands.MenuOrder, c => Assert.False(SpecialCommands.IsAvailable(world, aircraft, c)));
    }

    [Fact]
    public void A_line_up_already_said_blocks_the_menu_for_the_next_aircraft()
    {
        // 飛行員還沒動，但已經叫了：選單不能讓玩家再叫第二架。
        var world = new World(Airport, Catalog.Pilot.WithMistakes(0));
        var first = Departure("KTR1");
        var second = Departure("KTR2");
        world.Add(first);
        world.Add(second);
        world.Issue(new LineUpAndWait("KTR1"));
        world.Advance(World.TickSeconds);
        Assert.Equal(FlightPhase.Holding, first.Phase);

        Assert.False(SpecialCommands.IsAvailable(world, second, SpecialCommand.LineUpAndWait));
        Assert.False(SpecialCommands.IsAvailable(world, second, SpecialCommand.ClearedForTakeoff));
    }

    [Fact]
    public void A_line_up_the_pilot_did_not_hear_can_be_said_again_and_does_not_block_the_next_aircraft()
    {
        // 沒聽到就等於沒說：選單要讓玩家重講，也不能因為它把別架擋在外面。
        var world = new World(Airport, PilotModel.Instant with { NoResponseChance = 1 });
        var first = Departure("KTR1");
        var second = Departure("KTR2");
        world.Add(first);
        world.Add(second);
        world.Issue(new LineUpAndWait("KTR1"));
        world.Advance(10);
        Assert.Equal(ClearancePhase.NoResponse, first.Pilot.Ground!.Phase);
        Assert.Equal(FlightPhase.Holding, first.Phase);

        Assert.True(SpecialCommands.IsAvailable(world, first, SpecialCommand.LineUpAndWait));
        Assert.True(SpecialCommands.IsAvailable(world, second, SpecialCommand.LineUpAndWait));
    }

    [Fact]
    public void Only_one_aircraft_can_be_told_to_line_up_at_a_time()
    {
        var world = new World(Airport);
        var first = Departure("KTR1");
        var second = Departure("KTR2");
        world.Add(first);
        world.Add(second);
        Assert.True(SpecialCommands.IsAvailable(world, second, SpecialCommand.LineUpAndWait));
        Assert.False(SpecialCommands.IsAvailable(world, first, SpecialCommand.CancelTakeoffClearance));

        world.Issue(new LineUpAndWait("KTR1"));
        world.Advance(1);

        Assert.False(SpecialCommands.IsAvailable(world, second, SpecialCommand.LineUpAndWait));
        Assert.False(SpecialCommands.IsAvailable(world, second, SpecialCommand.ClearedForTakeoff));
        Assert.True(SpecialCommands.IsAvailable(world, first, SpecialCommand.ClearedForTakeoff));
        Assert.False(SpecialCommands.IsAvailable(world, first, SpecialCommand.ClearedIlsApproach));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(6)] // 隊伍快滿時剛好有兩架在滑行
    public void The_departure_queue_never_grows_past_its_cap_when_nobody_is_cleared(int seed)
    {
        // 滑行中的也算在隊伍裡：不然排滿前已經在滑行的幾架到了等待點，隊伍就超過上限。
        var world = World.WithTraffic(Catalog, "ZKES", TrafficLevel.Heavy, seed);
        int most = 0;
        int departures = 0;
        var seen = new HashSet<string>();
        while (world.TimeSeconds < 3600)
        {
            world.Advance(5);
            most = Math.Max(most, world.Aircraft.Count(a => a.Phase == FlightPhase.Holding));
            foreach (var a in world.Aircraft.Where(a => a.IsDeparture && seen.Add(a.Callsign)))
            {
                departures++;
                Assert.Equal(Rwy.Id, a.DepartureRunway!.Id);
                Assert.Contains(a.Procedure, Airport.Departures.Select(s => s.Name));
            }
        }

        Assert.Equal(TrafficSettings.MaxDepartureQueue, most);
        Assert.Equal(TrafficSettings.MaxDepartureQueue, departures);
    }

    [Fact]
    public void Every_departure_is_seen_taxiing_for_two_minutes_before_it_reaches_the_holding_point_and_calls_ready()
    {
        // 原本離場機一出現就在等待點喊 ready，玩家沒有心理準備（2026-12-03 使用者回報）。
        // 滑行中的預告條要提早出現，內容就是之後到等待點的那架。
        var world = World.WithTraffic(Catalog, "ZKES", TrafficLevel.Heavy, seed: 4);
        var taxiing = new Dictionary<string, (ExpectedDeparture Info, double FirstSeen)>();
        var arrived = new HashSet<string>();
        while (world.TimeSeconds < 3600)
        {
            world.Advance(1);
            foreach (var e in world.TaxiingDepartures)
            {
                taxiing.TryAdd(e.Callsign, (e, world.TimeSeconds));
            }

            // 有人起飛，隊伍才會動，才看得到排滿後重新開始滑行的那幾架。
            if (world.Aircraft.FirstOrDefault(a => a.Phase == FlightPhase.Holding) is { } next && world.Aircraft.All(a => a.OnRunway is null)
                && world.TimeSeconds % 150 < 1)
            {
                world.Issue(new ClearedForTakeoff(next.Callsign));
            }

            foreach (var a in world.Aircraft.Where(a => a.IsDeparture && arrived.Add(a.Callsign)))
            {
                Assert.True(taxiing.TryGetValue(a.Callsign, out var seen), $"{a.Callsign} appeared at the holding point without taxiing");
                Assert.Equal(seen.Info.Type, a.Type);
                Assert.Equal(seen.Info.Sid, a.Procedure);
                Assert.True(world.TimeSeconds >= seen.Info.DueSec, $"{a.Callsign} arrived early");
                // 開局第一架只有開局到它的時間可以預告，其他都要滿兩分鐘。
                // 每秒看一次，容許 2 秒。
                Assert.True(seen.Info.DueSec - seen.FirstSeen >= Math.Min(World.DepartureTaxiSec, seen.Info.DueSec) - 2,
                    $"{a.Callsign} seen taxiing only {seen.Info.DueSec - seen.FirstSeen:0}s ahead");
            }
        }

        Assert.True(arrived.Count >= 10, $"only {arrived.Count} departures");
    }

    /// <summary>
    /// 延長線上的「放行」線（2026-12-06，使用者靠腦內排隊和目測，不可能在雷達上心算秒數）：下一架到場機還在線外就放行，
    /// 不管離場機是哪一種（最慢的也要）從等待點起飛，都來得及在到場機到決斷點前離開跑道；到場機是什麼機型、速度有沒有守到 4 海浬都一樣。
    /// 機型清單取自資料檔：之後加的機型自動算進來。
    /// </summary>
    public static TheoryData<string, bool> ArrivalCases()
    {
        var cases = new TheoryData<string, bool>();
        foreach (var t in Catalog.AircraftTypes.Values)
        {
            cases.Add(t.Icao, false);
            // 守 180 節到 4 海浬只給噴射機：ATR（進場速度 110 節）這樣飛本來就減不下來、不穩定重飛，和放行無關。
            if (t.AcceptsSpeed(180) && t.ApproachSpeedKt >= 130)
            {
                cases.Add(t.Icao, true);
            }
        }

        return cases;
    }

    [Theory]
    [MemberData(nameof(ArrivalCases))]
    public void A_departure_released_while_the_next_arrival_is_outside_the_release_mark_is_off_the_runway_in_time(string arrivalType, bool holdsSpeed)
    {
        foreach (var departureType in Catalog.AircraftTypes.Keys)
        foreach (int seed in Enumerable.Range(1, 2))
        {
            var world = new World(Airport, Catalog.Pilot, seed);
            world.Add(Departure("KTR1", departureType));
            var type = Catalog.AircraftTypes[arrivalType];
            var arrival = new Aircraft("ARR1", type, Rwy.Threshold.Move(Rwy.CourseDeg + 180, 12), Rwy.CourseDeg, Ils.GlidepathFt(Rwy, 12), holdsSpeed ? 200 : 170);
            world.Add(arrival);
            world.Issue(new ClearedApproach("ARR1", "05"));
            if (holdsSpeed)
            {
                world.Issue(new Transmit("ARR1", SpeedKt: 180, SpeedUntilNm: 4));
            }

            RunUntil(world, () => Ils.AlongTrackNm(Rwy, arrival.Position) <= 6.8, 200);
            world.Issue(new ClearedToLand("ARR1", "05"));
            RunUntil(world, () => Ils.AlongTrackNm(Rwy, arrival.Position) <= Ils.ReleaseDistanceNm + 0.05, 200);
            world.Issue(new ClearedForTakeoff("KTR1"));
            RunUntil(world, () => world.Aircraft.All(a => a.Callsign != "ARR1"), 300);

            Assert.True(!world.Events.Any(e => e.Kind == SimEventKind.GoAround), $"{departureType} departure, seed {seed}: arrival went around");
            Assert.Contains(world.Events, e => e.Kind == SimEventKind.Landed && e.Callsign == "ARR1");
        }
    }
}
