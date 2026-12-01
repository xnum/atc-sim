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

        while (world.TimeSeconds < 3600)
        {
            world.Advance(4);
            bot.Act();
            foreach (var a in world.Aircraft)
            {
                firstSeen.TryAdd(a.Callsign, world.TimeSeconds);
            }
        }

        int Count(SimEventKind k) => world.Events.Count(e => e.Kind == k);
        output.WriteLine($"{level}: spawned {firstSeen.Count}, landed {Count(SimEventKind.Landed)}, " +
            $"go-arounds {Count(SimEventKind.GoAround)}, LoS {Count(SimEventKind.LossOfSeparation)}, " +
            $"wake {Count(SimEventKind.WakeViolation)}, left {Count(SimEventKind.LeftAirspace)}, score {world.Score}");
        foreach (var g in world.Events.Where(e => e.Kind == SimEventKind.GoAround).GroupBy(e => e.Detail ?? "ordered"))
        {
            output.WriteLine($"  go-around {g.Key}: {g.Count()}");
        }

        Assert.True(Count(SimEventKind.Landed) >= firstSeen.Count * 0.4, "most arrivals should land");
        Assert.Equal(0, Count(SimEventKind.LeftAirspace));
        // 卡住 = 很久沒落地、也從沒試過進場（沒有重飛紀錄）：被模擬遺忘在空中。
        // 笨管制員排序差，反覆重飛的飛機不算卡住。
        var tried = world.Events.Where(e => e.Kind == SimEventKind.GoAround).Select(e => e.Callsign).ToHashSet();
        var stuck = world.Aircraft
            .Where(a => world.TimeSeconds - firstSeen[a.Callsign] > 45 * 60 && !tried.Contains(a.Callsign))
            .Select(a => a.Callsign).ToList();
        Assert.True(stuck.Count == 0, "stuck: " + string.Join(", ", stuck));
    }

    /// <summary>把每架到場飛機引導到 14 海浬的五邊上，30° 切入，許可進場，建立後許可落地。</summary>
    private sealed class Bot(World world)
    {
        private readonly Runway _rwy = world.ActiveRunway!;

        private Vec2 Gate => _rwy.Threshold.Move(_rwy.CourseDeg + 180, 14);

        public void Act()
        {
            foreach (var a in world.Aircraft.Where(a => a.Phase == FlightPhase.Airborne).ToList())
            {
                if (a.Pilot.Approach is null or { Phase: ClearancePhase.SayAgain })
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
                else if (a.LocalizerCaptured && a.Pilot.Landing is null or { Phase: ClearancePhase.SayAgain })
                {
                    world.Issue(new ClearedToLand(a.Callsign, _rwy.Id));
                }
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
