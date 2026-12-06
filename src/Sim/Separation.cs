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

    /// <summary>
    /// 垂直也要遲滯：回報高度取到百呎，兩架一起升降、差 950 呎上下時會在 900 和 1000 之間跳，
    /// 沒有餘裕就每跳一次算一次失隔（2026-12-06 試玩 28 秒扣了四次）。
    /// </summary>
    private const double ClearMarginFt = 200;

    private readonly HashSet<AircraftPair> _conflicts = new();

    /// <summary>已經扣過分、還沒拉開到有餘裕的飛機對：再擠回去不重複扣。和「目前失隔」分開，拉開到剛好 1000 呎時紅線就消失。</summary>
    private readonly HashSet<AircraftPair> _charged = new();
    private readonly HashSet<AircraftPair> _wake = new();
    private readonly HashSet<AircraftPair> _stca = new();
    private readonly Dictionary<AircraftPair, long> _goAround = new();

    /// <summary>重飛後給管制員把兩架拉開的時間。</summary>
    public const double GoAroundGraceSec = 120;

    /// <summary>
    /// 重飛的飛機和害它重飛、當時在跑道上的那架（例如剛離地的離場機）：兩架貼在一起是同一件事，已經算在重飛裡。
    /// 第一次拉開（水平 3 海浬而且 STCA 不預測會再靠近，或垂直 1000 呎而且許可高度也差 1000 呎）之前、最多兩分鐘，不算失隔、不亮 STCA；
    /// 拉開之後照常算，再擠在一起就是新的失隔；兩分鐘還沒拉開，就是放著沒處理，照常算。
    /// </summary>
    internal void GoAroundOver(long tick, string goAround, string onRunway) =>
        _goAround[AircraftPair.Of(goAround, onRunway)] = tick + (long)(GoAroundGraceSec / World.TickSeconds);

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
        foreach (var p in _goAround.Where(g => g.Value < tick).Select(g => g.Key).ToList())
        {
            _goAround.Remove(p);
        }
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
                // 「拉開」要拉開而且不會自己再擠回去：水平的要 STCA 不預測會再靠近；垂直的要兩架的許可高度也差 1000 呎、上下順序不變。
                // 剛離地的離場機在重飛那架下面一千多呎，但許可高度在它上面、一路爬穿它的高度，那不算拉開
                // （2026-12-06 試玩：這樣在重飛後 88 秒就被扣了）。
                if (_goAround.ContainsKey(pair) && ((horizontal >= LateralNm && !PredictsConflict(a, b)) || (vertical >= VerticalFt && StayApartVertically(a, b))))
                {
                    _goAround.Remove(pair);
                }

                bool exempt = (InRunwayEnvironment(a) && InRunwayEnvironment(b)) || _goAround.ContainsKey(pair) || OnIndependentParallelFinals(a, b);
                bool lost = !exempt && horizontal < LateralNm && vertical < VerticalFt;
                if (lost)
                {
                    _conflicts.Add(pair);
                    if (_charged.Add(pair))
                    {
                        report(new SimEvent(tick, SimEventKind.LossOfSeparation, pair.A, pair.B));
                    }
                }
                else
                {
                    _conflicts.Remove(pair);
                    if (horizontal >= LateralNm + ClearMarginNm || vertical >= VerticalFt + ClearMarginFt)
                    {
                        _charged.Remove(pair);
                    }
                }

                UpdateWake(tick, a, b, pair, horizontal, report);

                if (lost || (!exempt && PredictsConflict(a, b)))
                {
                    _stca.Add(pair);
                }
            }
        }

        _conflicts.RemoveWhere(p => !seen.Contains(p));
        _charged.RemoveWhere(p => !seen.Contains(p));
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

    internal static bool InRunwayEnvironment(Aircraft a) =>
        (a.LocalizerCaptured && a.ApproachRunway is { } arr && Ils.AlongTrackNm(arr, a.Position) < FinalEnvironmentNm)
        || (a.IsDeparture && a.DepartureRunway is { } dep
            && a.AltitudeFt < dep.ElevationFt + DepartureEnvironmentFt
            && Vec2.Distance(a.Position, dep.Threshold) < DepartureEnvironmentNm);

    /// <summary>獨立平行進場的最小跑道間距 1035 公尺（ICAO Doc 4444 6.7.3.2，表 6-1）。</summary>
    public const double IndependentParallelSpacingNm = 1035 / 1852.0;

    /// <summary>
    /// 獨立平行進場：兩架各自對準不同平行跑道的 localizer，就算彼此有隔離，不用 3 海浬或 1000 呎（ICAO Doc 4444 6.7.3.2.6）。
    /// 對準之前照一般的雷達隔離，所以要從兩條跑道切進去的兩架，切進去前要差 1000 呎。
    /// 真實的還要有監視管制員看著兩條五邊中間的不可侵入區（NTZ），這裡飛機對準後不會偏出去，沒有做。
    /// </summary>
    private static bool OnIndependentParallelFinals(Aircraft a, Aircraft b) =>
        a is { LocalizerCaptured: true, ApproachRunway: { } ra } && b is { LocalizerCaptured: true, ApproachRunway: { } rb }
        && ra.Id != rb.Id && Math.Abs(Heading.ShortestDelta(ra.CourseDeg, rb.CourseDeg)) < 1
        && Math.Abs(Ils.CrossTrackNm(ra, rb.Threshold)) >= IndependentParallelSpacingNm;

    /// <summary>上面那架的許可高度比下面那架的高至少 1000 呎：各自飛到許可高度也不會擠在一起。</summary>
    private static bool StayApartVertically(Aircraft a, Aircraft b)
    {
        var (high, low) = a.AltitudeFt >= b.AltitudeFt ? (a, b) : (b, a);
        return high.ClearedAltitudeFt - low.ClearedAltitudeFt >= VerticalFt;
    }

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
