using AtcSim.Sim.Data;

namespace AtcSim.Sim.Tests;

/// <summary>
/// 緊急狀況（MAYDAY，7700）：到場機偶爾宣告緊急，管制員要讓它優先落地。
/// 第一版不改飛行員的行為，只有三件事要穩：MAYDAY 要馬上講出來、讓別人插隊要扣分、不能在玩家無從處理的時候宣告。
/// </summary>
public class EmergencyTests
{
    private static readonly DataCatalog Catalog = DataCatalog.LoadEmbedded();
    private static readonly AirportData Airport = Catalog.Airports["ZKES"];
    private static readonly Runway Rwy = Airport.Runways[0];
    private static readonly AircraftType B738 = Catalog.AircraftTypes["B738"];
    private static readonly PilotModel Pilot = Catalog.Pilot.WithMistakes(0);

    // 固定反應時間、不出錯，講話照真實語速：誰先講只由頻率規則決定。
    private static readonly PilotModel Fixed = new(1, 1, 0.5, 0.5, 0, 0, SpeechWordsPerSec: 3);

    /// <summary>
    /// 在延長線上、下滑道下方 400 呎平飛。許可進場要先等 MAYDAY 講完再複誦，二三十秒內下滑道降下來，
    /// 只低 150 呎的話會變成在下滑道上方、太高重飛。
    /// </summary>
    private static Aircraft OnCenterline(World world, string callsign, double alongNm)
    {
        var a = new Aircraft(callsign, B738, Rwy.Threshold.Move(Rwy.CourseDeg + 180, alongNm), Rwy.CourseDeg,
            Math.Min(3000, Ils.GlidepathFt(Rwy, alongNm) - 400), 160);
        world.Add(a);
        return a;
    }

    /// <summary>離機場 20 海浬、平行跑道飛，不會自己進場：緊急機要管制員引導才會落地。</summary>
    private static Aircraft Outside(World world, string callsign) =>
        Add(world, new Aircraft(callsign, B738, Rwy.Threshold.Move(Rwy.CourseDeg + 90, 20), Rwy.CourseDeg + 90, 8000, 250));

    private static Aircraft Add(World world, Aircraft a)
    {
        world.Add(a);
        return a;
    }

    private static void AdvanceUntil(World world, Func<bool> done, double maxSec)
    {
        double end = world.TimeSeconds + maxSec;
        while (!done())
        {
            Assert.True(world.TimeSeconds < end, "timed out; events: "
                + string.Join(", ", world.Events.Select(e => $"{e.Tick * World.TickSeconds:0}s {e.Kind} {e.Callsign} {e.Other} {e.Detail}")));
            world.Advance(World.TickSeconds);
        }
    }

    [Fact]
    public void A_mayday_is_spoken_before_instructions_the_controller_queued()
    {
        // MAYDAY 是飛行員自己的通報：和重飛一樣，頻率一空就講，不排在管制員送出的指令後面，
        // 也不像 request lower 那樣等頻率安靜一陣子。晚講就是管制員晚知道。
        var world = new World(Airport, Fixed, seed: 1);
        Outside(world, "BSY1");
        Add(world, new Aircraft("QUE1", B738, new Vec2(-20, 20), 90, 9000, 250));
        Add(world, new Aircraft("EMG1", B738, new Vec2(20, 25), 270, 10000, 250));

        world.Issue(new Transmit("BSY1", HeadingDeg: 90, AltitudeFt: 6000, SpeedKt: 220));
        world.Advance(World.TickSeconds);
        Assert.NotNull(world.OnFrequency);
        world.Issue(new Transmit("QUE1", AltitudeFt: 7000));
        world.DeclareEmergency("EMG1", EmergencyReason.SmokeInCabin);
        world.Advance(60);

        int mayday = world.Radio.ToList().FindIndex(m => m.Callsign == "EMG1" && m.Text.StartsWith("MAYDAY MAYDAY MAYDAY"));
        int queued = world.Radio.ToList().FindIndex(m => m is { Callsign: "QUE1", Speaker: Speaker.Controller });
        Assert.True(mayday >= 0, "the mayday was never said");
        Assert.True(queued >= 0, "the queued instruction was never said");
        Assert.True(mayday < queued, "the mayday waited behind the controller's queued instruction");
        Assert.Contains($"runway {Rwy.Id}", world.Radio[mayday].Text);
        Assert.Single(world.Events, e => e is { Kind: SimEventKind.Emergency, Callsign: "EMG1" });
    }

    [Fact]
    public void Each_arrival_that_lands_ahead_of_the_emergency_costs_points_unless_it_was_already_established()
    {
        // 宣告當下已對準的那架本來就在前面，叫它重飛只會更慢，不算插隊；
        // 宣告後才放進去、比緊急機先落地的那架就是插隊。
        var world = new World(Airport, Pilot, seed: 1);
        var established = OnCenterline(world, "EST1", 5);
        var later = OnCenterline(world, "CUT1", 12);
        Outside(world, "EMG1");
        world.Issue(new ClearedApproach("EST1", Rwy.Id));
        AdvanceUntil(world, () => established.LocalizerCaptured, 60);
        Assert.False(later.LocalizerCaptured);

        world.DeclareEmergency("EMG1", EmergencyReason.Medical);
        world.Advance(World.TickSeconds);
        world.Issue(new ClearedApproach("CUT1", Rwy.Id));

        bool estCleared = false, cutCleared = false;
        AdvanceUntil(world, () =>
        {
            if (!estCleared && SpecialCommands.IsAvailable(world, established, SpecialCommand.ClearedToLand))
            {
                world.Issue(new ClearedToLand("EST1", Rwy.Id));
                estCleared = true;
            }
            else if (estCleared && !cutCleared && SpecialCommands.IsAvailable(world, later, SpecialCommand.ClearedToLand))
            {
                world.Issue(new ClearedToLand("CUT1", Rwy.Id));
                cutCleared = true;
            }

            return world.Events.Count(e => e.Kind == SimEventKind.Landed) == 2;
        }, 900);

        var delayed = Assert.Single(world.Events, e => e.Kind == SimEventKind.EmergencyDelayed);
        Assert.Equal(("EMG1", "CUT1"), (delayed.Callsign, delayed.Other));
        Assert.Equal(2 * Scoring.Points(new SimEvent(0, SimEventKind.Landed, "x")) + Scoring.Points(delayed), world.Score);
        Assert.True(Scoring.Points(delayed) + Scoring.Points(new SimEvent(0, SimEventKind.Landed, "x")) < 0,
            "letting an arrival cut in front of the emergency has to cost more than its landing earns");
    }

    [Fact]
    public void Arrivals_landing_after_the_emergency_has_landed_cost_nothing()
    {
        var world = new World(Airport, Pilot, seed: 1);
        var emergency = OnCenterline(world, "EMG1", 8);
        var next = OnCenterline(world, "NXT1", 12);
        world.DeclareEmergency("EMG1", EmergencyReason.FuelLeak);
        world.Advance(World.TickSeconds);
        world.Issue(new ClearedApproach("EMG1", Rwy.Id));
        world.Issue(new ClearedApproach("NXT1", Rwy.Id));

        bool emgCleared = false, nextCleared = false;
        AdvanceUntil(world, () =>
        {
            if (!emgCleared && SpecialCommands.IsAvailable(world, emergency, SpecialCommand.ClearedToLand))
            {
                world.Issue(new ClearedToLand("EMG1", Rwy.Id));
                emgCleared = true;
            }
            else if (emgCleared && !nextCleared && SpecialCommands.IsAvailable(world, next, SpecialCommand.ClearedToLand))
            {
                world.Issue(new ClearedToLand("NXT1", Rwy.Id));
                nextCleared = true;
            }

            return world.Events.Count(e => e.Kind == SimEventKind.Landed) == 2;
        }, 900);

        Assert.DoesNotContain(world.Events, e => e.Kind == SimEventKind.EmergencyDelayed);
        Assert.Equal(new[] { "EMG1", "NXT1" }, world.Events.Where(e => e.Kind == SimEventKind.Landed).Select(e => e.Callsign));
    }

    [Fact]
    public void No_emergency_is_declared_on_the_localizer_or_while_another_is_in_progress()
    {
        // 已對準的飛機幾乎落地了，管制員沒什麼能做；兩架同時緊急第一版不做。這兩種都取消，不延後。
        var world = new World(Airport, Pilot, seed: 1);
        var established = OnCenterline(world, "EST1", 8);
        Outside(world, "EMG1");
        Add(world, new Aircraft("EMG2", B738, new Vec2(-20, 20), 90, 9000, 250));
        world.Issue(new ClearedApproach("EST1", Rwy.Id));
        AdvanceUntil(world, () => established.LocalizerCaptured, 60);

        world.DeclareEmergency("EST1", EmergencyReason.Medical);
        world.DeclareEmergency("EMG1", EmergencyReason.Medical);
        world.DeclareEmergency("EMG2", EmergencyReason.Medical);
        world.Advance(60);

        Assert.Equal(new[] { "EMG1" }, world.Events.Where(e => e.Kind == SimEventKind.Emergency).Select(e => e.Callsign));
        Assert.Null(established.Emergency);
        Assert.Null(world.Aircraft.First(a => a.Callsign == "EMG2").Emergency);
    }

    [Theory]
    [InlineData(TrafficLevel.Medium)]
    [InlineData(TrafficLevel.Heavy)]
    public void Generated_traffic_declares_emergencies_one_at_a_time_away_from_final(TrafficLevel level)
    {
        // 沒有管制員：到場機飛完程序就照航向飛，多半不會進場，緊急機也一直在空中，正好看「同時最多一架」守不守得住。
        // 只看隨機的：油量不足是管制員讓它等太久的結果，可以和別的同時發生（見 FuelTests）。
        int declared = 0;
        for (int seed = 1; seed <= 5; seed++)
        {
            var world = World.WithTraffic(Catalog, "ZKES", level, seed, Pilot);
            int seen = 0;
            while (world.TimeSeconds < 3600)
            {
                world.Advance(World.TickSeconds);
                Assert.True(world.Aircraft.Count(a => a.Emergency is { Reason: not EmergencyReason.Fuel }) <= 1, $"two emergencies at once, seed {seed}");
                for (; seen < world.Events.Count; seen++)
                {
                    if (world.Events[seen] is { Kind: SimEventKind.Emergency } e && e.Detail != nameof(EmergencyReason.Fuel))
                    {
                        declared++;
                        var a = world.Aircraft.First(x => x.Callsign == e.Callsign);
                        Assert.False(a.IsDeparture || a.LocalizerCaptured, $"{a.Callsign} declared where the controller could do nothing");
                    }
                }
            }

            foreach (var e in world.Events.Where(e => e.Kind == SimEventKind.Emergency))
            {
                Assert.Contains(world.Radio, m => m.Callsign == e.Callsign && m.Text.StartsWith("MAYDAY"));
            }
        }

        Assert.True(declared >= 2, $"only {declared} emergencies in five hours of {level} traffic");
    }

    [Fact]
    public void Scenarios_never_declare_an_emergency_on_their_own()
    {
        // 教學和 demo 走情境：課程內容固定，不能半路冒出 MAYDAY。
        var world = World.FromScenario(Catalog, "demo", seed: 3);
        world.Advance(3600);
        Assert.DoesNotContain(world.Events, e => e.Kind == SimEventKind.Emergency);
    }
}
