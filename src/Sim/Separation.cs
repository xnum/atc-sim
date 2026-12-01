using AtcSim.Sim.Data;

namespace AtcSim.Sim;

/// <summary>兩架飛機，依呼號排序，當作集合的鍵。</summary>
public readonly record struct AircraftPair(string A, string B)
{
    public static AircraftPair Of(string x, string y) => string.CompareOrdinal(x, y) < 0 ? new(x, y) : new(y, x);

    public bool Contains(string callsign) => A == callsign || B == callsign;
}

/// <summary>
/// 隔離監視：失隔（水平 3 海浬且垂直不到 1000 呎）、五邊尾流隔離、STCA。
/// 只看空中的飛機；落地滑跑、地面上的不算。
/// 失隔與尾流各在「進入」狀態時記一次事件，離開要有餘裕（遲滯）才重新計算，免得在邊界上反覆扣分。
/// </summary>
public sealed class SeparationMonitor
{
    public const double LateralNm = 3;
    public const double VerticalFt = 1000;

    /// <summary>STCA 往前預測的秒數。真實系統約 1–2 分鐘；這裡刻意偏短，它是最後防線，不是排序工具。</summary>
    public const double StcaLookaheadSec = 60;
    private const double StcaStepSec = 5;
    private const double ClearMarginNm = 0.3;

    private readonly HashSet<AircraftPair> _conflicts = new();
    private readonly HashSet<AircraftPair> _wake = new();
    private readonly HashSet<AircraftPair> _stca = new();

    /// <summary>目前失去隔離的飛機對。</summary>
    public IReadOnlySet<AircraftPair> Conflicts => _conflicts;

    /// <summary>目前五邊尾流間隔不足的飛機對（前機, 後機順序不保證）。</summary>
    public IReadOnlySet<AircraftPair> WakeConflicts => _wake;

    /// <summary>預測一分鐘內會失隔（或已失隔）的飛機對。</summary>
    public IReadOnlySet<AircraftPair> StcaAlerts => _stca;

    /// <summary>STCA 是否對這架飛機告警（含已失隔）。尾流不在 STCA 的範圍內。</summary>
    public bool IsAlerting(string callsign) =>
        _stca.Any(p => p.Contains(callsign)) || _conflicts.Any(p => p.Contains(callsign));

    /// <summary>ICAO 雷達尾流間隔（海浬）；不需額外間隔時回傳 null。</summary>
    public static double? WakeMinimumNm(WakeCategory leader, WakeCategory follower) => (leader, follower) switch
    {
        (WakeCategory.Heavy, WakeCategory.Heavy) => 4,
        (WakeCategory.Heavy, WakeCategory.Medium) => 5,
        (WakeCategory.Heavy, WakeCategory.Light) => 6,
        (WakeCategory.Medium, WakeCategory.Light) => 5,
        _ => null,
    };

    internal void Update(long tick, IReadOnlyList<Aircraft> all, Action<SimEvent> report)
    {
        // 已交給區管的飛機不歸我們管，之後的衝突不算在玩家頭上。
        var airborne = all.Where(a => a.Phase == FlightPhase.Airborne && !a.HandedOff).ToList();
        var seen = new HashSet<AircraftPair>();
        _stca.Clear();

        for (int i = 0; i < airborne.Count; i++)
        {
            for (int j = i + 1; j < airborne.Count; j++)
            {
                var a = airborne[i];
                var b = airborne[j];
                var pair = AircraftPair.Of(a.Callsign, b.Callsign);
                seen.Add(pair);
                double horizontal = Vec2.Distance(a.Position, b.Position);
                double vertical = Math.Abs(Reported(a.AltitudeFt) - Reported(b.AltitudeFt));

                // 兩架都在跑道附近（短五邊、剛起飛）時是塔台的跑道間隔，不用雷達隔離；尾流照算。
                bool runwayEnvironment = InRunwayEnvironment(a) && InRunwayEnvironment(b);
                bool lost = !runwayEnvironment && horizontal < LateralNm && vertical < VerticalFt;
                if (lost && _conflicts.Add(pair))
                {
                    report(new SimEvent(tick, SimEventKind.LossOfSeparation, pair.A, pair.B));
                }
                else if (!lost && (horizontal >= LateralNm + ClearMarginNm || vertical >= VerticalFt))
                {
                    _conflicts.Remove(pair);
                }

                UpdateWake(tick, a, b, pair, horizontal, report);

                if (lost || (!runwayEnvironment && PredictsConflict(a, b)))
                {
                    _stca.Add(pair);
                }
            }
        }

        _conflicts.RemoveWhere(p => !seen.Contains(p));
        _wake.RemoveWhere(p => !seen.Contains(p));
    }

    /// <summary>兩機都在同一條跑道的五邊上（已截獲 LOC），後機和前機的距離要符合尾流間隔。</summary>
    private void UpdateWake(long tick, Aircraft a, Aircraft b, AircraftPair pair, double horizontal, Action<SimEvent> report)
    {
        if (a.ApproachRunway is not { } rwy || !a.LocalizerCaptured || !b.LocalizerCaptured || b.ApproachRunway?.Id != rwy.Id)
        {
            _wake.Remove(pair);
            return;
        }

        var (leader, follower) = Ils.AlongTrackNm(rwy, a.Position) < Ils.AlongTrackNm(rwy, b.Position) ? (a, b) : (b, a);
        if (WakeMinimumNm(leader.Type.Wake, follower.Type.Wake) is not { } minimum)
        {
            _wake.Remove(pair);
            return;
        }

        if (horizontal < minimum && _wake.Add(pair))
        {
            report(new SimEvent(tick, SimEventKind.WakeViolation, follower.Callsign, leader.Callsign, $"{minimum:0}nm"));
        }
        else if (horizontal >= minimum + ClearMarginNm)
        {
            _wake.Remove(pair);
        }
    }

    /// <summary>短五邊（已截獲 LOC、4 海浬內）或剛起飛（離地 1500 呎內、離跑道頭 5 海浬內）。</summary>
    public const double FinalEnvironmentNm = 4;
    public const double DepartureEnvironmentNm = 5;
    public const double DepartureEnvironmentFt = 1500;

    private static bool InRunwayEnvironment(Aircraft a) =>
        (a.LocalizerCaptured && a.ApproachRunway is { } arr && Ils.AlongTrackNm(arr, a.Position) < FinalEnvironmentNm)
        || (a.IsDeparture && a.DepartureRunway is { } dep
            && a.AltitudeFt < dep.ElevationFt + DepartureEnvironmentFt
            && Vec2.Distance(a.Position, dep.Threshold) < DepartureEnvironmentNm);

    /// <summary>直線外推位置；高度照目前升降率外推，但停在許可高度，不會預測穿過去。</summary>
    private static bool PredictsConflict(Aircraft a, Aircraft b)
    {
        for (double t = StcaStepSec; t <= StcaLookaheadSec; t += StcaStepSec)
        {
            Vec2 pa = a.Position.Move(a.HeadingDeg, a.GroundSpeedKt * t / 3600);
            Vec2 pb = b.Position.Move(b.HeadingDeg, b.GroundSpeedKt * t / 3600);
            if (Vec2.Distance(pa, pb) < LateralNm && Math.Abs(PredictAltitude(a, t) - PredictAltitude(b, t)) < VerticalFt)
            {
                return true;
            }
        }

        return false;
    }

    private static double PredictAltitude(Aircraft a, double seconds)
    {
        double alt = a.AltitudeFt + a.VerticalSpeedFpm * seconds / 60;
        if (a.GlideslopeCaptured)
        {
            return alt;
        }

        double cleared = a.ClearedAltitudeFt;
        return a.VerticalSpeedFpm switch
        {
            < 0 when a.AltitudeFt >= cleared => Math.Max(alt, cleared),
            > 0 when a.AltitudeFt <= cleared => Math.Min(alt, cleared),
            _ => alt,
        };
    }

    /// <summary>雷達高度以 100 呎為單位回報。</summary>
    private static double Reported(double ft) => Math.Round(ft / 100) * 100;
}
