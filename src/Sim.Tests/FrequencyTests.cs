using AtcSim.Sim.Data;

namespace AtcSim.Sim.Tests;

/// <summary>
/// 頻率占用：同一個頻率一次只能一個人講。管制員按送出時頻率正忙，指令排隊等空檔；
/// 管制員講完，頻率留給被叫的飛機複誦；飛行員主動發話要等頻率完全空出來。
/// 交通一多頻率被講滿，這是進場管制真正的壓力來源，所以規則要穩：不能重疊、不能卡死、不能吞掉話。
/// </summary>
public class FrequencyTests
{
    private static readonly DataCatalog Catalog = DataCatalog.LoadEmbedded();
    private static readonly AirportData Airport = Catalog.Airports["ZKES"];
    private static readonly Runway Rwy = Airport.Runways[0];
    private static readonly AircraftType B738 = Catalog.AircraftTypes["B738"];

    // 固定反應時間、不出錯，講話照真實語速：結果只由頻率規則決定。
    private static readonly PilotModel Fixed = new(1, 1, 0.5, 0.5, 0, 0, SpeechWordsPerSec: 3);

    /// <summary>
    /// 重量級交通，每 12 秒對一架到場飛機下一次指令（頻率大約一半被管制員佔掉，加上複誦和主動發話就很滿）。
    /// 回傳每個指令從送出到講出去等了多久。
    /// </summary>
    private static (World World, List<double> WaitSec) BusyShift(int seed, double hours, PilotModel? pilot = null)
    {
        var world = World.WithTraffic(Catalog, "ZKES", TrafficLevel.Heavy, seed, pilot);
        var issuedAt = new Dictionary<string, double>();
        var waits = new List<double>();
        int seen = 0;
        int next = 0;
        while (world.TimeSeconds < hours * 3600)
        {
            if ((long)(world.TimeSeconds * 4) % (12 * 4) == 0)
            {
                var targets = world.Aircraft.Where(a => a is { IsDeparture: false, Phase: FlightPhase.Airborne, LocalizerCaptured: false }).ToList();
                if (targets.Count > 0)
                {
                    var a = targets[next++ % targets.Count];
                    world.Issue(new Transmit(a.Callsign, SpeedKt: 210));
                    issuedAt.TryAdd(a.Callsign, world.TimeSeconds);
                }
            }

            world.Advance(World.TickSeconds);
            for (; seen < world.Radio.Count; seen++)
            {
                var m = world.Radio[seen];
                if (m.Speaker == Speaker.Controller && issuedAt.Remove(m.Callsign, out double at))
                {
                    waits.Add(m.Tick * World.TickSeconds - at);
                }
            }
        }

        return (world, waits);
    }

    [Fact]
    public void Nobody_talks_over_anybody_and_the_called_aircraft_answers_before_anyone_else_speaks()
    {
        // 沒聽到的飛機本來就不回，見 An_unheard_call_holds_the_frequency_only_briefly_then_the_next_instruction_goes_out。
        var (world, waits) = BusyShift(seed: 3, hours: 1, Catalog.Pilot with { NoResponseChance = 0 });
        var radio = world.Radio;

        Assert.True(waits.Count > 100, $"only {waits.Count} instructions");
        Assert.All(radio, m => Assert.True(m.DurationTicks > 0, $"'{m.Text}' took no airtime"));
        for (int i = 1; i < radio.Count; i++)
        {
            Assert.True(radio[i].Tick >= radio[i - 1].EndTick,
                $"'{radio[i].Text}' started at {radio[i].Tick} while '{radio[i - 1].Text}' ran until {radio[i - 1].EndTick}");
        }

        // 管制員叫了誰，下一句就是誰回（複誦或 Say again），中間沒有別人插話。
        // 只有在複誦前就離開頻道（落地、交接）的飛機例外。
        var goneAt = world.Events.Where(e => e.Kind is SimEventKind.Landed or SimEventKind.LeftAirspace or SimEventKind.Departed)
            .GroupBy(e => e.Callsign).ToDictionary(g => g.Key, g => g.First().Tick);
        int checkedPairs = 0;
        for (int i = 0; i < radio.Count - 1; i++)
        {
            if (radio[i].Speaker == Speaker.Controller
                && !(goneAt.TryGetValue(radio[i].Callsign, out long gone) && gone <= radio[i + 1].Tick))
            {
                Assert.Equal((Speaker.Pilot, radio[i].Callsign), (radio[i + 1].Speaker, radio[i + 1].Callsign));
                checkedPairs++;
            }
        }

        Assert.True(checkedPairs > 100, $"only {checkedPairs} instruction/readback pairs checked");
    }

    [Fact]
    public void Every_instruction_gets_said_and_the_frequency_never_jams()
    {
        var (world, waits) = BusyShift(seed: 5, hours: 1);

        // 有指令真的排過隊，不然排隊那條路沒被測到。
        Assert.Contains(waits, w => w >= 2);
        // 每個指令最後都講出去了，而且排隊有上限：頻率約六成時間有人講，最多等完正在進行的一輪問答
        // （長指令約 6 秒、反應 2 秒、複誦約 5 秒）再加一兩句主動發話。
        Assert.True(waits.Max() < 20, $"an instruction waited {waits.Max():F0}s");

        // 停手後頻率會清空：沒有人永遠佔著或永遠等著複誦。
        world.Advance(120);
        Assert.Empty(world.WaitingToTransmit);
        Assert.Null(world.OnFrequency);
        Assert.All(world.Aircraft, a => Assert.False(a.Pilot.HasQueued, $"{a.Callsign} still has a queued instruction"));
    }

    [Fact]
    public void An_unheard_call_holds_the_frequency_only_briefly_then_the_next_instruction_goes_out()
    {
        // 管制員等不到複誦，等幾秒就換下一架，頻率不會卡死在沒聽到的飛機上。
        var world = new World(Airport, Fixed with { NoResponseChance = 1 });
        world.Add(new Aircraft("KTR1", B738, Rwy.Threshold.Move(Rwy.CourseDeg + 90, 20), 0, 9000, 250));
        world.Add(new Aircraft("KTR2", B738, Rwy.Threshold.Move(Rwy.CourseDeg + 90, 30), 0, 9000, 250));
        world.Issue(new Transmit("KTR1", HeadingDeg: 90));
        world.Issue(new Transmit("KTR2", HeadingDeg: 90));

        world.Advance(60);

        var (first, second) = (world.Radio[0], world.Radio[1]);
        Assert.Equal(("KTR1", "KTR2"), (first.Callsign, second.Callsign));
        double gapSec = (second.Tick - first.EndTick) * World.TickSeconds;
        Assert.InRange(gapSec, 1 + 3, 1 + 3 + 0.5); // 反應時間 1 秒，再等 3 秒
    }

    /// <summary>A 在 10 海浬五邊、許可了 ILS 沒許可落地；B 在遠處，用來佔頻率。</summary>
    private static (World World, Aircraft A, Aircraft B) FinalAndFiller()
    {
        var world = new World(Airport, Fixed);
        var a = new Aircraft("KTR1", B738, Rwy.Threshold.Move(Rwy.CourseDeg + 180, 10), Rwy.CourseDeg, 3000, 160);
        var b = new Aircraft("KTR2", B738, Rwy.Threshold.Move(Rwy.CourseDeg + 90, 30), Rwy.CourseDeg + 90, 9000, 250);
        world.Add(a);
        world.Add(b);
        world.Issue(new ClearedApproach("KTR1", Rwy.Id));
        return (world, a, b);
    }

    private static long FirstTick(World world, Func<World, bool> condition, double limitSec = 600)
    {
        while (!condition(world) && world.TimeSeconds < limitSec)
        {
            world.Advance(World.TickSeconds);
        }

        Assert.True(condition(world), "condition never met");
        return world.Tick;
    }

    /// <summary>讓 B 從 <paramref name="atTick"/> 起佔住頻率：一句長指令加複誦。回傳頻率空出來的步數。</summary>
    private static long KeepBusyFrom(World world, long atTick)
    {
        FirstTick(world, w => w.Tick >= atTick);
        world.Issue(new Transmit("KTR2", HeadingDeg: 180, AltitudeFt: 8000, SpeedKt: 240));
        int before = world.Radio.Count;
        FirstTick(world, w => w.Radio.Skip(before).Any(m => m.Callsign == "KTR2" && m.Speaker == Speaker.Pilot));
        return world.Radio.Last(m => m.Callsign == "KTR2").EndTick;
    }

    [Fact]
    public void A_go_around_is_flown_on_time_even_when_the_frequency_is_busy_and_announced_once_it_clears()
    {
        var (quiet, _, _) = FinalAndFiller();
        FirstTick(quiet, w => w.Events.Any(e => e.Kind == SimEventKind.GoAround));
        long goAround = quiet.Events.First(e => e.Kind == SimEventKind.GoAround).Tick;

        var (busy, a, _) = FinalAndFiller();
        long free = KeepBusyFrom(busy, goAround - (long)(2 / World.TickSeconds));
        FirstTick(busy, w => w.Radio.Any(m => m.Text.StartsWith("Going around")));

        // 重飛本身不等頻率：和頻率空著時同一步開始。
        Assert.Equal(goAround, busy.Events.First(e => e.Kind == SimEventKind.GoAround).Tick);
        Assert.True(free > goAround, "the frequency was not busy when the aircraft went around");
        // 通報等別人講完（含複誦）才講。
        var call = busy.Radio.Single(m => m.Text.StartsWith("Going around"));
        Assert.Equal(free, call.Tick);
        Assert.Equal("KTR1", call.Callsign);
    }

    [Fact]
    public void A_request_that_comes_up_while_the_frequency_is_busy_is_said_when_it_clears_not_dropped()
    {
        var (quiet, _, _) = FinalAndFiller();
        FirstTick(quiet, w => w.Radio.Any(m => m.Text.Contains("request landing clearance")));
        long asked = quiet.Radio.First(m => m.Text.Contains("request landing clearance")).Tick;

        var (busy, _, _) = FinalAndFiller();
        long free = KeepBusyFrom(busy, asked - (long)(1 / World.TickSeconds));
        FirstTick(busy, w => w.Tick > free + 40);

        var request = Assert.Single(busy.Radio, m => m.Text.Contains("request landing clearance"));
        Assert.True(free > asked, "the frequency was not busy when the pilot wanted to ask");
        Assert.Equal(free, request.Tick);
    }

    [Fact]
    public void Instructions_sent_while_waiting_for_the_frequency_go_out_as_one_transmission()
    {
        // 頻率忙時對同一架連按兩次：合成一句講，後來的同一欄位取代先前的，飛行員只回一次。
        var (world, _, b) = FinalAndFiller();
        world.Advance(World.TickSeconds); // KTR1 的進場許可開始講
        Assert.NotNull(world.OnFrequency);
        world.Issue(new Transmit("KTR2", HeadingDeg: 180, SpeedKt: 240));
        world.Issue(new Transmit("KTR2", AltitudeFt: 7000, SpeedKt: 230));
        world.Advance(1);
        Assert.Equal(ClearancePhase.Queued, b.Pilot.Speed!.Phase);
        Assert.Equal(230, b.Pilot.Speed.Commanded);

        world.Advance(30);
        var toB = Assert.Single(world.Radio, m => m.Callsign == "KTR2" && m.Speaker == Speaker.Controller);
        Assert.Equal("KTR2, turn right heading 180, descend and maintain 7000, reduce speed 230 knots", toB.Text);
        Assert.Single(world.Radio, m => m.Callsign == "KTR2" && m.Speaker == Speaker.Pilot);
        Assert.Equal(ClearancePhase.Executing, b.Pilot.Speed!.Phase);
        Assert.Equal(230, b.AssignedSpeedKt);
    }

    [Fact]
    public void An_instruction_queued_behind_resume_own_navigation_is_not_wiped_when_the_resume_is_carried_out()
    {
        // 恢復程序會清掉之前指定的高度、速度；排在它後面還沒講出去的速度是之後的指令，要留著照講。
        var world = World.FromScenario(Catalog, "demo", pilot: Fixed);
        world.Advance(1);
        var a = world.Aircraft.Single(x => x.Callsign == "CAL101");
        world.Issue(new Transmit("CAL101", HeadingDeg: Heading.Normalize(a.HeadingDeg + 30)));
        world.Advance(20);
        world.Issue(new ResumeOwnNavigation("CAL101"));
        world.Advance(World.TickSeconds);
        world.Issue(new Transmit("CAL101", SpeedKt: 220));
        world.Advance(1);
        Assert.Equal(ClearancePhase.Queued, a.Pilot.Speed!.Phase);

        world.Advance(40);
        Assert.Contains(world.Radio, m => m.Speaker == Speaker.Controller && m.Callsign == "CAL101" && m.Text.Contains("220"));
        Assert.Equal(ClearancePhase.Executing, a.Pilot.Speed!.Phase);
        Assert.Equal(220, a.AssignedSpeedKt);
    }

    [Fact]
    public void A_landing_clearance_stuck_in_the_queue_when_the_aircraft_goes_around_is_never_said()
    {
        var (quiet, _, _) = FinalAndFiller();
        FirstTick(quiet, w => w.Events.Any(e => e.Kind == SimEventKind.GoAround));
        long goAround = quiet.Events.First(e => e.Kind == SimEventKind.GoAround).Tick;

        // B 佔著頻率時才許可落地：排隊，來不及講，飛機到決斷高度重飛。
        var (busy, a, _) = FinalAndFiller();
        FirstTick(busy, w => w.Tick >= goAround - (long)(2 / World.TickSeconds));
        busy.Issue(new Transmit("KTR2", HeadingDeg: 180, AltitudeFt: 8000, SpeedKt: 240));
        busy.Advance(World.TickSeconds);
        busy.Issue(new ClearedToLand("KTR1", Rwy.Id));
        busy.Advance(1);
        Assert.Equal(ClearancePhase.Queued, a.Pilot.Landing!.Phase);

        busy.Advance(60);
        Assert.Equal(goAround, busy.Events.First(e => e.Kind == SimEventKind.GoAround).Tick);
        Assert.DoesNotContain(busy.Radio, m => m.Speaker == Speaker.Controller && m.Callsign == "KTR1" && m.Text.Contains("cleared to land"));
        Assert.Null(a.Pilot.Landing);
        Assert.False(a.LandingCleared);
        Assert.Empty(busy.WaitingToTransmit);
    }
}
