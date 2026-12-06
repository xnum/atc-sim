using AtcSim.Sim.Data;

namespace AtcSim.Sim.Tests;

/// <summary>
/// 第一次碰到才講的提示（說明視窗不再列規則，見 docs/design.md「第一次碰到的提示」）：
/// 每一則在它說的那件事真的發生時講一次，講的是出事的那架；講過的（存在設定檔裡）不再講；平常的一局不會冒出來打斷。
/// </summary>
public class TipTests
{
    private static readonly DataCatalog Catalog = DataCatalog.LoadEmbedded();
    private static readonly AirportData Airport = Catalog.Airports["ZKES"];
    private static readonly Runway Rwy = Airport.Runways[0];
    private static readonly AircraftType B738 = Catalog.AircraftTypes["B738"];
    private static readonly PilotModel Pilot = Catalog.Pilot.WithMistakes(0);

    private static Aircraft Arrival(World world, string callsign, double alongNm, string type = "B738")
    {
        var a = new Aircraft(callsign, Catalog.AircraftTypes[type], Rwy.Threshold.Move(Rwy.CourseDeg + 180, alongNm), Rwy.CourseDeg,
            Math.Min(3000, Ils.GlidepathFt(Rwy, alongNm) - 150), 160);
        world.Add(a);
        return a;
    }

    /// <summary>和遊戲一樣每一步問一次（提示框開著時遊戲暫停、不問，這裡講完就當玩家按了知道了）。</summary>
    private static List<TipText> Watch(World world, TipWatcher watcher, double seconds, Action<double>? each = null) =>
        WatchWhen(world, watcher, seconds, each).Select(t => t.Tip).ToList();

    /// <summary>同 <see cref="Watch"/>，加上每則講出來的那一步。和遊戲一樣以每秒 60 幀推進、每幀問一次：一步模擬裡飛行員還沒開口的那一幀也會被問到。</summary>
    private static List<(TipText Tip, long Tick)> WatchWhen(World world, TipWatcher watcher, double seconds, Action<double>? each = null)
    {
        var tips = new List<(TipText, long)>();
        double end = world.TimeSeconds + seconds;
        long lastTick = -1;
        while (world.TimeSeconds < end)
        {
            if (world.Tick != lastTick)
            {
                lastTick = world.Tick;
                each?.Invoke(world.TimeSeconds);
            }

            if (watcher.Next(world) is { } tip)
            {
                tips.Add((tip, world.Tick));
            }

            world.Advance(1.0 / 60);
        }

        return tips;
    }

    /// <summary>每一種提示的情境：發生那件事的世界、在那段時間裡要做的事、該講的那架。</summary>
    private static (World World, double Seconds, Action<World, double>? Each, string Callsign) Scenario(Tip tip)
    {
        switch (tip)
        {
            case Tip.Heavy:
            {
                var world = new World(Airport, Pilot, seed: 1);
                Arrival(world, "MED1", 12);
                Arrival(world, "HVY1", 20, "A333");
                return (world, 5, null, "HVY1");
            }

            case Tip.Queued:
            {
                // 同一刻給兩架：第二句要等第一句（和複誦）講完。
                var world = new World(Airport, Pilot, seed: 1);
                Arrival(world, "KTR1", 12);
                Arrival(world, "KTR2", 18);
                world.Issue(new Transmit("KTR1", AltitudeFt: 3000));
                world.Issue(new Transmit("KTR2", AltitudeFt: 4000));
                return (world, 30, null, "KTR2");
            }

            case Tip.ReadbackError:
            {
                var world = new World(Airport, Pilot with { ReadbackErrorChancePerItem = 1 }, seed: 1);
                Arrival(world, "KTR1", 12);
                world.Issue(new Transmit("KTR1", AltitudeFt: 4000));
                return (world, 30, null, "KTR1");
            }

            case Tip.SayAgain:
            {
                var world = new World(Airport, Pilot with { SayAgainChance = 1 }, seed: 1);
                Arrival(world, "KTR1", 12);
                world.Issue(new Transmit("KTR1", AltitudeFt: 4000));
                return (world, 30, null, "KTR1");
            }

            case Tip.Number:
            {
                var world = new World(Airport, Pilot, seed: 1);
                Arrival(world, "KTR1", 6);
                Arrival(world, "KTR2", 11);
                world.Issue(new ClearedApproach("KTR1", Rwy.Id));
                return (world, 60, (w, t) =>
                {
                    if (t == 20)
                    {
                        w.Issue(new ClearedApproach("KTR2", Rwy.Id)); // 等頻率空了再講，不讓排隊提示混進來
                    }

                    if (t == 40)
                    {
                        w.Issue(new ContinueApproach("KTR1", Rwy.Id)); // 第一架：不報號碼
                    }

                    if (t == 50)
                    {
                        w.Issue(new ContinueApproach("KTR2", Rwy.Id));
                    }
                }, "KTR2");
            }

            case Tip.Emergency:
            {
                var world = new World(Airport, Pilot, seed: 1);
                // 和遊戲裡的交通一樣先報到：剛報到完的那句不能被當成 MAYDAY。
                world.Add(new Aircraft("EMG1", B738, Rwy.Threshold.Move(Rwy.CourseDeg + 90, 20), Rwy.CourseDeg + 90, 8000, 250) { ChecksIn = true });
                return (world, 30, (w, t) =>
                {
                    if (t == 1)
                    {
                        w.DeclareEmergency("EMG1", EmergencyReason.SmokeInCabin); // 報到（約 2.75 秒）講到一半
                    }
                }, "EMG1");
            }

            case Tip.MinimumFuel:
            {
                var world = new World(Airport, Pilot, seed: 1);
                world.Add(new Aircraft("FUL1", B738, new Vec2(-20, 20), 90, 9000, 250) { ChecksIn = true });
                world.SetFuel("FUL1", minimumFuelAtSec: 1, maydayAtSec: 3600); // 報到講到一半
                return (world, 30, null, "FUL1");
            }

            case Tip.WeatherGoAround:
            {
                var world = new World(Airport, Pilot, seed: 1);
                Arrival(world, "WX1", 8);
                world.PlanGoAround("WX1", RandomGoAroundReason.Windshear);
                world.Issue(new ClearedApproach("WX1", Rwy.Id));
                return (world, 300, (w, t) =>
                {
                    if (t == 30)
                    {
                        w.Issue(new ClearedToLand("WX1", Rwy.Id));
                    }
                }, "WX1");
            }

            case Tip.GoAround:
            {
                // 沒給落地許可：到決斷高度自己重飛，要扣分。
                var world = new World(Airport, Pilot, seed: 1);
                Arrival(world, "GA1", 6);
                world.Issue(new ClearedApproach("GA1", Rwy.Id));
                return (world, 300, null, "GA1");
            }

            case Tip.Orbit:
            {
                // 兩架同高度對頭飛：一碰到 3 海浬就失隔。
                var world = new World(Airport, Pilot, seed: 1);
                world.Add(new Aircraft("LOS1", B738, new Vec2(-20, 20), 90, 6000, 210));
                world.Add(new Aircraft("LOS2", B738, new Vec2(-8, 20), 270, 6000, 210));
                return (world, 120, null, "LOS1");
            }

            case Tip.ApproachRoute:
            {
                // 照 TALON1A 飛、離終點 TALON 還有幾海浬時許可進場：接上後面的 RUSKO、BREVA、FINOR。
                var world = new World(Airport, Pilot, seed: 1);
                var star = Airport.Stars.Single(s => s.Name == "TALON1A");
                var route = star.Fixes.Select(f => new RoutePoint(f.Fix, Airport.Fixes.Single(x => x.Name == f.Fix).Pos, f.AltFt, f.SpeedKt)).ToList();
                var talon = route[^1].Pos;
                double inbound = route[^2].Pos.BearingTo(talon);
                world.Add(new Aircraft("RTE1", B738, talon.Move(inbound + 180, 6), inbound, 6000, 210, route.TakeLast(1).ToList()) { Procedure = star.Name });
                world.Issue(new ClearedApproach("RTE1", Rwy.Id));
                return (world, 60, null, "RTE1");
            }

            case Tip.ChartDescent:
            {
                // SENDA 直進、到 SENDA 才許可：對準時比下滑道高一千多呎。
                var world = new World(Airport, Pilot, seed: 1);
                world.Add(new Aircraft("CHT1", B738, Rwy.Threshold.Move(Rwy.CourseDeg + 180, 15.5), Rwy.CourseDeg, 6000, 210));
                world.Issue(new ClearedApproach("CHT1", Rwy.Id));
                return (world, 60, null, "CHT1");
            }

            case Tip.DirectRequest:
            {
                // HOLMA1A 剛過 GENTA、在三邊上：有機會就要直飛四邊的 BALDA。
                var world = new World(Airport, Pilot, seed: 1);
                var star = Airport.Stars.Single(s => s.Name == "HOLMA1A");
                var route = star.Fixes.Select(f => new RoutePoint(f.Fix, Airport.Fixes.Single(x => x.Name == f.Fix).Pos, f.AltFt, f.SpeedKt)).ToList();
                var holma = route[^1].Pos;
                double inbound = route[^2].Pos.BearingTo(holma);
                world.Add(new Aircraft("DCT1", B738, holma.Move(inbound + 180, 7), inbound, 5000, 210, route.TakeLast(1).ToList()) { Procedure = star.Name });
                world.PlanDirectRequest("DCT1");
                return (world, 30, null, "DCT1");
            }

            case Tip.Chatter:
            {
                // 一架照程序飛的到場機報告亂流：要等管制員回 roger。
                var world = new World(Airport, Pilot, seed: 1);
                world.Add(new Aircraft("CHA1", B738, new Vec2(-20, 20), 90, 9000, 250));
                world.PlanChatter("CHA1", Catalog.Chatter.Single(c => c.Id == "ride-light-chop"), atSec: 5);
                return (world, 30, null, "CHA1");
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(tip));
        }
    }

    public static TheoryData<Tip> AllTips => new(Enum.GetValues<Tip>());

    [Theory]
    [MemberData(nameof(AllTips))]
    public void Each_tip_is_told_once_about_the_aircraft_it_happened_to_and_nothing_else_interrupts(Tip tip)
    {
        var (world, seconds, each, callsign) = Scenario(tip);
        var told = WatchWhen(world, new TipWatcher(Array.Empty<Tip>()), seconds, each is null ? null : t => each(world, t));

        // 只講這一則、只講一次：狀態一直成立的（例如 Heavy 一直在畫面上）也不會每一步再跳出來。
        var (only, at) = Assert.Single(told);
        Assert.Equal((tip, callsign), (only.Tip, only.Callsign));
        Assert.Contains(callsign, only.Text);

        // 先聽到、再解釋：跳出來時頻率上沒人講到一半，那架講的話已經講完。排隊例外：講的是還沒講出去的那句。
        if (tip != Tip.Queued)
        {
            Assert.DoesNotContain(world.Radio, m => m.Tick <= at && m.EndTick > at);
        }

        // 而且講完的是它說的那件事本身，不是它之前別的話（例如報到）。
        string? heard = tip switch
        {
            Tip.Emergency => "MAYDAY",
            Tip.MinimumFuel => "MINIMUM FUEL",
            Tip.WeatherGoAround => "Going around",
            Tip.GoAround => "Going around, no landing clearance",
            Tip.SayAgain => "Say again",
            Tip.Number => "number 2",
            Tip.ReadbackError => "Climb to",
            Tip.ApproachRoute => "Cleared ILS approach",
            Tip.ChartDescent => "established localizer",
            Tip.DirectRequest => "request direct BALDA",
            Tip.Chatter => "light chop",
            _ => null,
        };
        if (heard is not null)
        {
            Assert.Contains(world.Radio, m => m.Callsign == callsign && m.Text.Contains(heard) && m.EndTick <= at);
        }
    }

    [Theory]
    [MemberData(nameof(AllTips))]
    public void A_tip_already_seen_in_an_earlier_game_is_not_told_again(Tip tip)
    {
        var (world, seconds, each, _) = Scenario(tip);
        var told = Watch(world, new TipWatcher(new[] { tip }), seconds, each is null ? null : t => each(world, t));
        Assert.DoesNotContain(told, t => t.Tip == tip);
    }

    [Fact]
    public void After_loading_a_save_only_what_happens_next_is_explained()
    {
        // 存檔前那架已經喊過 MAYDAY：載入後不能再跳出來解釋一次（玩家早就處理過了）；載入後才發生的照講。
        var (world, seconds, each, _) = Scenario(Tip.Emergency);
        Watch(world, new TipWatcher(new[] { Tip.Emergency, Tip.MinimumFuel }), seconds, t => each!(world, t));
        Assert.Contains(world.Events, e => e.Kind == SimEventKind.Emergency);

        world.Add(new Aircraft("FUL1", B738, new Vec2(-20, 20), 90, 9000, 250) { ChecksIn = true });
        world.SetFuel("FUL1", minimumFuelAtSec: world.TimeSeconds + 1, maydayAtSec: 3600);
        var told = Watch(world, new TipWatcher(Array.Empty<Tip>(), world), 30);

        Assert.Equal(new[] { (Tip.MinimumFuel, "FUL1") }, told.Select(t => (t.Tip, t.Callsign)));
    }

    [Fact]
    public void An_ordinary_approach_without_mistakes_or_heavies_says_nothing()
    {
        // 提示是例外時才講：照規矩引導一架 Medium 進場落地，一路上不能被打斷。
        var world = new World(Airport, Pilot, seed: 1);
        Arrival(world, "KTR1", 12);
        world.Issue(new Transmit("KTR1", AltitudeFt: 3000, SpeedKt: 160));
        var told = Watch(world, new TipWatcher(Array.Empty<Tip>()), 400, t =>
        {
            if (t == 30)
            {
                world.Issue(new ClearedApproach("KTR1", Rwy.Id));
            }

            if (t == 60)
            {
                world.Issue(new ClearedToLand("KTR1", Rwy.Id));
            }
        });

        Assert.Contains(world.Events, e => e is { Kind: SimEventKind.Landed, Callsign: "KTR1" });
        Assert.Empty(told);
    }

    [Fact]
    public void A_go_around_the_controller_caused_is_explained_as_the_controllers_and_not_as_weather()
    {
        // 沒給落地許可的重飛要扣分，是玩家的錯；說成「天氣、不扣分」就教錯了。要講原因和下次怎麼避免。
        // 2026-12-06 兩局文字試玩都在到場機很近時放行離場而重飛，事前不知道要趁 6 海浬外放行。
        var world = new World(Airport, Pilot, seed: 1);
        Arrival(world, "KTR1", 6);
        world.Issue(new ClearedApproach("KTR1", Rwy.Id));
        var told = WatchWhen(world, new TipWatcher(Array.Empty<Tip>()), 300);

        Assert.Contains(world.Events, e => e is { Kind: SimEventKind.GoAround, Detail: "no landing clearance" });
        var (tip, _) = Assert.Single(told);
        Assert.Equal(Tip.GoAround, tip.Tip);
        Assert.Contains("許可落地", tip.Text);
        Assert.DoesNotContain("不扣分", tip.Text);
    }

    [Fact]
    public void Every_kind_of_instruction_read_back_correctly_says_nothing()
    {
        // 整局測試的機器人只給航向、高度、速度、重飛；這裡補上直飛、等待、恢復程序、「到 4 海浬」。
        var world = new World(Airport, Pilot, seed: 1);
        var senda = Airport.Fixes.First(f => f.Name == "SENDA");
        var a = new Aircraft("KTR1", B738, senda.Pos.Move(225, 15), 45, 7000, 220,
            new[] { new RoutePoint("SENDA", senda.Pos, 6000, 210), new RoutePoint("THR", Rwy.Threshold, 2000, null) });
        world.Add(a);
        Command[] said =
        {
            new Transmit("KTR1", HeadingDeg: 60, AltitudeFt: 6000),
            new ProceedDirect("KTR1", "SENDA"),
            new HoldAt("KTR1", "SENDA"),
            new ResumeOwnNavigation("KTR1"),
            new Transmit("KTR1", SpeedKt: 180, SpeedUntilNm: 4),
        };
        var told = Watch(world, new TipWatcher(Array.Empty<Tip>()), said.Length * 30, t =>
        {
            if (t % 30 == 0 && (int)(t / 30) < said.Length)
            {
                world.Issue(said[(int)(t / 30)]);
            }
        });

        Assert.Equal(said.Length, world.Radio.Count(m => m is { Speaker: Speaker.Pilot, Callsign: "KTR1" }));
        Assert.Empty(told);
    }
}
