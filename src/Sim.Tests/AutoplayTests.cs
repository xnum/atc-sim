using AtcSim.Sim.Data;
using Xunit.Abstractions;

namespace AtcSim.Sim.Tests;

/// <summary>
/// 整局驗收：用一個很笨的規則管制員玩一整個班次，證明遊戲能一直玩下去——
/// 沒有例外、飛機真的會落地、沒有飛機卡在空中永遠不結束。
/// 笨管制員不排序，所以會有失隔和重飛，這裡不檢查分數。
/// </summary>
public class AutoplayTests(ITestOutputHelper output)
{
    private static readonly DataCatalog Catalog = DataCatalog.LoadEmbedded();

    [Theory]
    [InlineData(TrafficLevel.Light, 1)]
    [InlineData(TrafficLevel.Medium, 2)]
    [InlineData(TrafficLevel.Heavy, 3)]
    public void A_rule_based_controller_can_play_an_hour(TrafficLevel level, int seed)
    {
        var world = World.WithTraffic(Catalog, "ZKES", level, seed);
        var bot = new Bot(world);
        var firstSeen = new Dictionary<string, double>();
        var departures = new HashSet<string>();

        while (world.TimeSeconds < 3600)
        {
            world.Advance(4);
            bot.Act();
            foreach (var a in world.Aircraft)
            {
                firstSeen.TryAdd(a.Callsign, world.TimeSeconds);
                if (a.IsDeparture)
                {
                    departures.Add(a.Callsign);
                }
            }
        }

        int Count(SimEventKind k) => world.Events.Count(e => e.Kind == k);
        int arrivals = firstSeen.Count - departures.Count;
        output.WriteLine($"{level}: arrivals {arrivals}, landed {Count(SimEventKind.Landed)}, " +
            $"departures {departures.Count}, departed {Count(SimEventKind.Departed)}, " +
            $"go-arounds {Count(SimEventKind.GoAround)}, LoS {Count(SimEventKind.LossOfSeparation)}, " +
            $"wake {Count(SimEventKind.WakeViolation)}, left {Count(SimEventKind.LeftAirspace)}, score {world.Score}");
        output.WriteLine("  pending departures: " + string.Join(", ", world.Aircraft.Where(a => a.IsDeparture && !a.HandedOff)
            .Select(a => $"{a.Callsign} {a.Phase} since {firstSeen[a.Callsign]:F0}s")));
        foreach (var g in world.Events.Where(e => e.Kind == SimEventKind.GoAround).GroupBy(e => e.Detail ?? "ordered"))
        {
            output.WriteLine($"  go-around {g.Key}: {g.Count()}");
        }

        Assert.True(Count(SimEventKind.Landed) >= arrivals * 0.4, "most arrivals should land");
        Assert.True(Count(SimEventKind.Departed) >= departures.Count * 0.6, "most departures should be handed off");
        Assert.Equal(0, Count(SimEventKind.LeftAirspace));
        // 卡住 = 很久沒落地、也從沒試過進場（沒有重飛紀錄）：被模擬遺忘在空中。
        // 笨管制員排序差，反覆重飛的飛機不算卡住。
        var tried = world.Events.Where(e => e.Kind == SimEventKind.GoAround).Select(e => e.Callsign).ToHashSet();
        var stuck = world.Aircraft
            .Where(a => world.TimeSeconds - firstSeen[a.Callsign] > 45 * 60 && !tried.Contains(a.Callsign))
            .Select(a => a.Callsign).ToList();
        Assert.True(stuck.Count == 0, "stuck: " + string.Join(", ", stuck));
    }

    [Fact]
    public void Without_pilot_mistakes_a_whole_shift_never_tells_the_player_about_a_wrong_readback_or_say_again()
    {
        // 「複誦錯了」「say again」提示是在比對說的和念回來的值：航向、直飛、等待、恢復程序、重飛速度……
        // 任何一種指令在念回時被改寫（不是飛行員聽錯），都會變成假的提示，教玩家去糾正一個沒錯的複誦。
        var world = World.WithTraffic(Catalog, "ZKES", TrafficLevel.Medium, 2, Catalog.Pilot.WithMistakes(0));
        var bot = new Bot(world);
        var watcher = new TipWatcher(Array.Empty<Tip>());
        var told = new List<TipText>();
        while (world.TimeSeconds < 3600)
        {
            for (int i = 0; i < 4 / World.TickSeconds; i++)
            {
                world.Advance(World.TickSeconds);
                if (watcher.Next(world) is { } tip)
                {
                    told.Add(tip);
                }
            }

            bot.Act();
        }

        output.WriteLine(string.Join(", ", told.Select(t => $"{t.Tip} {t.Callsign}")));
        Assert.DoesNotContain(told, t => t.Tip is Tip.ReadbackError or Tip.SayAgain);
        Assert.Contains(told, t => t.Tip == Tip.Queued); // 這一局確實下了很多指令，不是什麼都沒發生
    }

    /// <summary>
    /// 把每架到場飛機引導到 14 海浬的五邊上，30° 切入，許可進場，建立後許可落地。
    /// 離場：五邊 4 海浬內沒有到場、離上一架起飛許可超過兩分鐘（尾流），就許可隊首起飛，之後讓它自己飛 SID。
    /// </summary>
    internal sealed class Bot(World world)
    {
        private readonly Runway _rwy = world.ActiveRunway!;
        private double _lastTakeoffClearance = double.NegativeInfinity;
        private int _heard;

        private Vec2 Gate => _rwy.Threshold.Move(_rwy.CourseDeg + 180, 14);

        public void Act()
        {
            Answer();
            ReleaseDeparture();
            foreach (var a in world.Aircraft.Where(a => a.Phase == FlightPhase.Airborne && !a.IsDeparture).ToList())
            {
                if (a.Pilot.Approach is null or { Phase: ClearancePhase.SayAgain or ClearancePhase.NoResponse })
                {
                    Vector(a);
                }
                else if (!a.LocalizerCaptured && Vec2.Distance(a.Position, Gate) > 6 && a.Pilot.Lateral?.Phase != ClearancePhase.Sent)
                {
                    // 許可進場了卻沒截獲、越飛越遠（例如切入航向被念錯）：重新引導，進場許可仍有效。
                    var heading = Math.Round(a.Position.BearingTo(Gate) / 5) * 5;
                    if (a.Pilot.Lateral is not { Phase: ClearancePhase.ReadBack or ClearancePhase.Executing, ReadBack: HeadingClearance h }
                        || Math.Abs(Heading.ShortestDelta(h.HeadingDeg, heading)) >= 30)
                    {
                        world.Issue(new Transmit(a.Callsign, HeadingDeg: heading));
                    }
                }
                else if (a.LocalizerCaptured && a.Pilot.Landing is not { Commanded.Cleared: true, Phase: not ClearancePhase.SayAgain }
                    && SpecialCommands.IsAvailable(world, a, SpecialCommand.ClearedToLand))
                {
                    // 和玩家一樣照 ICAO：跑道淨空、前面沒有到場機才能許可落地。
                    world.Issue(new ClearedToLand(a.Callsign, _rwy.Id));
                }
            }
        }

        /// <summary>
        /// 和玩家一樣回應飛行員：要求下降就給最低引導高度；說來不及就叫它重飛，之後重新引導；
        /// 閒聊（報告、詢問、不批准的要求）空送出回它。
        /// </summary>
        private void Answer()
        {
            foreach (var a in world.Aircraft.Where(a => a.Pilot.UnansweredCall is not null
                && SpecialCommands.IsAvailable(world, a, SpecialCommand.Answer)))
            {
                world.Issue(new AcknowledgeCheckIn(a.Callsign));
            }

            for (; _heard < world.Radio.Count; _heard++)
            {
                var m = world.Radio[_heard];
                if (m.Speaker != Speaker.Pilot)
                {
                    continue;
                }

                if (m.Text.EndsWith(", request lower"))
                {
                    world.Issue(new Transmit(m.Callsign, AltitudeFt: ClearanceGrid.MinAltitudeFt));
                }
                else if (m.Text.Contains("unable to continue the approach"))
                {
                    world.Issue(new GoAround(m.Callsign));
                }
            }
        }

        private void ReleaseDeparture()
        {
            if (world.TimeSeconds - _lastTakeoffClearance < World.DepartureWakeSec
                || world.Aircraft.FirstOrDefault(a => a.Phase == FlightPhase.Holding) is not { } next
                || !SpecialCommands.IsAvailable(world, next, SpecialCommand.ClearedForTakeoff))
            {
                return;
            }

            bool arrivalClose = world.Aircraft.Any(a => a.OnRunway is not null
                || (a.LocalizerCaptured && Ils.AlongTrackNm(_rwy, a.Position) < 4));
            if (!arrivalClose)
            {
                world.Issue(new ClearedForTakeoff(next.Callsign));
                _lastTakeoffClearance = world.TimeSeconds;
            }
        }

        private void Vector(Aircraft a)
        {
            Vec2 gate = Gate;
            if (Vec2.Distance(a.Position, gate) > 3)
            {
                double heading = Math.Round(a.Position.BearingTo(gate) / 5) * 5;
                // 像真的管制員一樣核對複誦：沒說成、念錯、或還在等回覆，就不當作已經下過。
                if (a.Pilot.Lateral?.Phase == ClearancePhase.Sent || a.Pilot.Altitude?.Phase == ClearancePhase.Sent)
                {
                    return;
                }

                bool headingOk = a.Pilot.Lateral is { Phase: ClearancePhase.ReadBack or ClearancePhase.Executing, ReadBack: HeadingClearance h }
                    && Math.Abs(Heading.ShortestDelta(h.HeadingDeg, heading)) < 10;
                bool altitudeOk = a.Pilot.Altitude is { Phase: ClearancePhase.ReadBack or ClearancePhase.Executing, ReadBack: 3000 };
                if (!headingOk || !altitudeOk)
                {
                    world.Issue(new Transmit(a.Callsign, HeadingDeg: heading, AltitudeFt: 3000, SpeedKt: Math.Max(180, a.Type.MinSpeedKt)));
                }

                return;
            }

            // 最低限度的排序：五邊入口前後 5 海浬有人就先不許可，飛過去再繞回來。
            bool busy = world.Aircraft.Any(o => o != a && o.Phase == FlightPhase.Airborne
                && ((o.LocalizerCaptured && Math.Abs(Ils.AlongTrackNm(_rwy, o.Position) - 14) < 5)
                    || (o.Pilot.Approach is not null && !o.LocalizerCaptured && Vec2.Distance(o.Position, gate) < 5)));
            if (busy)
            {
                return;
            }

            double side = Ils.CrossTrackNm(_rwy, a.Position) > 0 ? -1 : 1;
            world.Issue(new Transmit(a.Callsign, HeadingDeg: Heading.Normalize(_rwy.CourseDeg + side * 30)));
            world.Issue(new ClearedApproach(a.Callsign, _rwy.Id));
        }
    }
}
