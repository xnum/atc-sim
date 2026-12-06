using System.Globalization;
using System.Text;
using AtcSim.Sim;
using AtcSim.Sim.Data;

namespace AtcSim.Play;

/// <summary>
/// 把遊戲畫面上看得到的東西寫成文字：雷達標籤、進度條、上方資訊列、無線電對話框、扣分標記、間隔標記。
/// 只寫畫面上有的，不多給預測或建議（試玩要看的是遊戲本身好不好玩）。
/// </summary>
public static class Report
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string Clock(double seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        return $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}";
    }

    private static string F(FormattableString s) => s.ToString(Inv);

    /// <summary>每次執行最後印的：上次之後的無線電、事件、提示，以及現在的局面。</summary>
    public static string Now(Session session)
    {
        var w = session.World;
        var sb = new StringBuilder();
        Header(w, sb);

        var radio = w.Radio.Skip(session.State.RadioReported).ToList();
        session.State.RadioReported = w.Radio.Count;
        if (radio.Count > 0)
        {
            sb.AppendLine("無線電（上次之後）：");
            foreach (var m in radio)
            {
                sb.AppendLine(m.Speaker == Speaker.Controller
                    ? $"  [{Clock(m.Tick * World.TickSeconds)}] 你 → {m.Callsign}：{m.Text}"
                    : $"  [{Clock(m.Tick * World.TickSeconds)}] {m.Callsign}：{m.Text}");
            }
        }

        var events = w.Events.Skip(session.State.EventsReported).ToList();
        session.State.EventsReported = w.Events.Count;
        if (events.Count > 0)
        {
            sb.AppendLine("事件（上次之後）：");
            foreach (var e in events)
            {
                int points = Scoring.Points(e);
                sb.AppendLine($"  [{Clock(e.Tick * World.TickSeconds)}] {Describe(e)}{(points != 0 ? $"  {points:+0;-0}" : "")}");
            }
        }

        foreach (var tip in session.NewTips)
        {
            sb.AppendLine($"【第一次碰到：{tip.Title}】{tip.Text}");
        }

        session.NewTips.Clear();
        Frequency(w, sb);
        Arrivals(w, sb);
        Departures(w, sb);
        return sb.ToString();
    }

    private static void Header(World w, StringBuilder sb)
    {
        int Count(SimEventKind k) => w.Events.Count(e => e.Kind == k);
        sb.Append($"=== {Clock(w.TimeSeconds)}  分數 {w.Score}  落地 {Count(SimEventKind.Landed)} 離場 {Count(SimEventKind.Departed)} ");
        sb.Append($"重飛 {Count(SimEventKind.GoAround)} 失隔 {Count(SimEventKind.LossOfSeparation)} 尾流 {Count(SimEventKind.WakeViolation)}");
        if (w.Weather is { } weather)
        {
            var atis = weather.Atis(w.TimeSeconds);
            sb.Append($"  風 {weather.WindNow(w.TimeSeconds).Display}  QNH {atis.Qnh}  ATIS {atis.Letter}");
        }

        sb.AppendLine($"  跑道 {w.ActiveRunway?.Id} ===");
    }

    private static void Frequency(World w, StringBuilder sb)
    {
        var parts = new List<string>();
        if (w.OnFrequency is { } m)
        {
            parts.Add(m.Speaker == Speaker.Controller ? $"你正在對 {m.Callsign} 講" : $"{m.Callsign} 正在講");
        }

        if (w.AwaitingReadback is { } rb)
        {
            parts.Add($"等 {rb} 複誦");
        }

        if (w.WaitingToTransmit.Count > 0)
        {
            parts.Add($"排隊等頻率：{string.Join(" ", w.WaitingToTransmit)}");
        }

        sb.AppendLine($"頻率：{(parts.Count == 0 ? "空" : string.Join("；", parts))}");
    }

    private static void Arrivals(World w, StringBuilder sb)
    {
        var order = w.ArrivalOrder();
        sb.AppendLine($"到場進度條（上面先落地{(w.ArrivalSequenceIsManual ? "，你排過順序" : "")}）：");
        if (order.Count == 0)
        {
            sb.AppendLine("  （沒有）");
        }

        int n = 1;
        foreach (var a in order)
        {
            sb.AppendLine($"  {n++}. {Label(w, a)}");
        }

        foreach (var m in w.FinalSpacingMarkers())
        {
            var follower = w.Aircraft.FirstOrDefault(a => a.Callsign == m.Follower);
            string now = follower is null ? "" : F($"，{m.Follower} 現在在延長線 {Ils.AlongTrackNm(m.Runway, follower.Position):0.0}nm");
            sb.AppendLine(F($"  間隔標記：{m.Leader} 後面的 {m.Follower} 最近只能到延長線 {m.AlongNm:0.0}nm（{(m.Wake ? "尾流" : "雷達")}間隔 {m.MinimumNm:0}nm）{now}"));
        }

        foreach (var e in w.ExpectedArrivals)
        {
            double due = e.DueSec - w.TimeSeconds;
            sb.AppendLine(due > 0
                ? $"  預告：{e.Callsign} {e.Type.Icao}/{Wake(e.Type)} {e.Star}，約 {Clock(due)} 後從 {e.EntryFix} 進來"
                : $"  預告：{e.Callsign} {e.Type.Icao}/{Wake(e.Type)} {e.Star}，該進來了但 {e.EntryFix} 有飛機擋著，在外面等");
        }
    }

    private static void Departures(World w, StringBuilder sb)
    {
        sb.AppendLine("離場：");
        var deps = w.Aircraft.Where(a => a.IsDeparture && !a.HandedOff).ToList();
        foreach (var a in deps.Where(a => a.Phase == FlightPhase.Airborne))
        {
            sb.AppendLine($"  空中 {Label(w, a)}");
        }

        foreach (var a in deps.Where(a => a.Phase != FlightPhase.Airborne))
        {
            string where = a.Phase switch
            {
                FlightPhase.Holding => "等待點",
                FlightPhase.LiningUp => "正在進跑道",
                FlightPhase.LinedUp => "跑道上對正等待",
                FlightPhase.TakeoffRoll => "起飛滑跑中",
                _ => a.Phase.ToString(),
            };
            string ground = Field(a.Pilot.Ground, g => g switch
            {
                GroundClearance.LineUpAndWait => "LUW",
                GroundClearance.Takeoff => "TKOF",
                GroundClearance.CancelTakeoff => "CANCEL",
                GroundClearance.LineUpBehind => $"BEHIND {a.Pilot.LineUpTraffic}",
                _ => g.ToString(),
            }) is { } g ? $"  許可 {g}" : "";
            sb.AppendLine($"  {where} {a.Callsign} {a.Type.Icao}/{Wake(a.Type)} {a.Procedure}{ground}{(a.Pilot.AwaitingAnswer ? "  [等你回應]" : "")}");
        }

        foreach (var d in w.TaxiingDepartures)
        {
            sb.AppendLine($"  滑行中 {d.Callsign} {d.Type.Icao}/{Wake(d.Type)} {d.Sid}，約 {Clock(Math.Max(0, d.DueSec - w.TimeSeconds))} 後到等待點");
        }

        foreach (var r in w.Airport?.DepartureRunways ?? Array.Empty<Runway>())
        {
            if (w.DepartureWakeWaitSec(r) > 0)
            {
                sb.AppendLine(F($"  Heavy 剛從 {r.Id} 起飛：Medium / Light 還要等 {w.DepartureWakeWaitSec(r):0} 秒才能開始滑跑"));
            }
        }

        if (deps.Count == 0 && w.TaxiingDepartures.Count == 0)
        {
            sb.AppendLine("  （沒有）");
        }
    }

    /// <summary>雷達標籤：位置、高度、航向、速度，以及每個指令欄位的狀態。</summary>
    public static string Label(World w, Aircraft a)
    {
        var rwy = w.ActiveRunway!;
        var p = a.Pilot;
        var parts = new List<string> { $"{a.Callsign} {a.Type.Icao}/{Wake(a.Type)}" };
        if (a.Emergency is not null)
        {
            parts.Add("7700");
        }

        if (a.MinimumFuel)
        {
            parts.Add("FUEL");
        }

        if (a.Phase == FlightPhase.Rollout)
        {
            parts.Add("落地滑跑");
            return string.Join("  ", parts);
        }

        double fromThr = Vec2.Distance(rwy.Threshold, a.Position);
        parts.Add(F($"位置({a.Position.X:0.0},{a.Position.Y:0.0}) 在跑道頭 {rwy.Threshold.BearingTo(a.Position):000}° {fromThr:0.0}nm"));
        if (!a.IsDeparture)
        {
            double along = Ils.AlongTrackNm(rwy, a.Position);
            double cross = Ils.CrossTrackNm(rwy, a.Position);
            parts.Add(F($"延長線 {along:0.0}nm 偏{(cross >= 0 ? "右" : "左")} {Math.Abs(cross):0.0}"));
        }

        string trend = a.VerticalSpeedFpm < -300 ? "↓" : a.VerticalSpeedFpm > 300 ? "↑" : "";
        parts.Add(F($"高 {Math.Round(a.AltitudeFt / 100) * 100:0}{trend}") + (Field(p.Altitude, ft => F($"A{ft / 100:000}")) is { } alt ? $" 指{alt}" : ""));
        parts.Add(F($"航向 {Heading.Normalize(a.HeadingDeg):000}") + (Lateral(a) is { } lat ? $" {lat}" : ""));
        parts.Add(F($"速度 {a.IasKt:0}") + (Field(p.Speed, s => s.UntilNm is { } u ? F($"S{s.Kt:0}/{u:0}") : F($"S{s.Kt:0}")) is { } spd ? $" 指{spd}" : ""));
        if (Field(p.Approach, r => $"ILS{r}") is { } app)
        {
            parts.Add(app + (a.GlideslopeCaptured ? " 上了下滑道" : a.LocalizerCaptured ? " 已對準(LOC)" : " 等截獲"));
        }

        if (Field(p.Landing, l => l.Cleared ? "LAND" : "CONT") is { } landing)
        {
            parts.Add(landing);
        }

        if (p.CheckInUnanswered)
        {
            parts.Add("[報到待回]");
        }
        else if (p.AwaitingAnswer)
        {
            parts.Add("[等你回應]");
        }

        if (w.Separation.IsAlerting(a.Callsign))
        {
            parts.Add("[STCA]");
        }

        return string.Join("  ", parts);
    }

    private static string? Lateral(Aircraft a)
    {
        if (Field(a.Pilot.Lateral, l => l switch
            {
                HeadingClearance h => F($"H{(h.HeadingDeg == 0 ? 360 : h.HeadingDeg):000}{(h.Turn is { } t ? (t == TurnDirection.Left ? "L" : "R") : "")}"),
                DirectClearance d => $">{d.Fix}",
                OwnNavigationClearance o => $">{o.Fix}",
                GoAroundClearance => "GA",
                HoldClearance hold => $"HLD {hold.Fix}",
                OrbitClearance o => o.Direction == TurnDirection.Left ? "ORB L" : "ORB R",
                _ => l.ToString(),
            }) is { } lateral)
        {
            return lateral;
        }

        return a.NextFix is { } next ? $"程序>{next.Name}" : null;
    }

    /// <summary>
    /// 一個指令欄位現在顯示什麼，和畫面的標籤同一套：排隊、說了還沒複誦、複誦的值；Unable 和 Say again 退回上一個確認過的值
    /// （那一刻的抖動、淡出寫在無線電裡）。
    /// </summary>
    public static string? Field<T>(Clearance<T>? c, Func<T, string> format)
        where T : notnull => c?.Phase switch
        {
            null => null,
            ClearancePhase.Queued => $"{format(c.Commanded)}(排隊)",
            ClearancePhase.Sent or ClearancePhase.NoResponse => $"{format(c.Commanded)}(說了未複誦)",
            ClearancePhase.ReadBack or ClearancePhase.Executing => format(c.ReadBack),
            _ => Field(c.Previous, format),
        };

    private static string Wake(AircraftType t) => t.Wake.ToString()[..1];

    public static string Describe(SimEvent e) => e.Kind switch
    {
        SimEventKind.Landed => $"{e.Callsign} 落地",
        SimEventKind.Departed => $"{e.Callsign} 交給區管",
        SimEventKind.GoAround => $"{e.Callsign} 重飛（{e.Detail ?? "你下令的"}）",
        SimEventKind.LossOfSeparation => $"失隔 {e.Callsign} / {e.Other}",
        SimEventKind.WakeViolation => $"尾流間隔不足：{e.Callsign} 跟 {e.Other}{(e.Detail is { } d ? $"（要 {d}）" : "")}",
        SimEventKind.LeftAirspace => $"{e.Callsign} 沒落地就飛出管制範圍",
        SimEventKind.Emergency => $"{e.Callsign} 宣告緊急（{e.Detail}）",
        SimEventKind.MinimumFuel => $"{e.Callsign} MINIMUM FUEL",
        SimEventKind.EmergencyDelayed => $"{e.Other} 插在緊急機 {e.Callsign} 前面落地",
        _ => $"{e.Kind} {e.Callsign} {e.Other}",
    };

    /// <summary>空域圖：雷達底圖上畫的跑道、延長線、航點、程序，以及面板上能選的範圍。</summary>
    public static string Map(World w, DataCatalog catalog)
    {
        var ap = w.Airport!;
        var sb = new StringBuilder();
        sb.AppendLine($"=== {ap.Icao} {ap.Name} ===");
        sb.AppendLine("座標單位海浬，X 向東、Y 向北，原點是機場。方位 0 = 北、順時針。");
        foreach (var r in ap.Runways)
        {
            sb.AppendLine(F($"跑道 {r.Id}：跑道頭 ({r.Threshold.X:0.0},{r.Threshold.Y:0.0})，航向 {r.CourseDeg:000}°，長 {r.LengthNm:0.0}nm，標高 {r.ElevationFt:0} 呎"));
            sb.AppendLine(F($"  延長線從跑道頭往 {Heading.Normalize(r.CourseDeg + 180):000}° 方向延伸；下滑道每海浬約 {Ils.GlideslopeFtPerNm:0} 呎：") +
                string.Join("，", new[] { 5, 10, 15, 20 }.Select(nm => F($"{nm}nm {Ils.GlidepathFt(r, nm):0}"))));
            sb.AppendLine(F($"  localizer 截獲範圍：延長線上離跑道頭 1 到 {Ils.MaxCaptureRangeNm:0}nm、從跑道另一端看左右 {Ils.LocalizerHalfWidthDeg} 度內；已許可 ILS、朝跑道飛的飛機進到這裡會自己對準"));
            sb.AppendLine(F($"  對準後還在下滑道上方的會降到 {r.InterceptAltFt:0} 呎接下滑道；重飛爬到 {r.MissedApproachAltFt:0} 呎"));
            sb.AppendLine(F($"  延長線上 {Ils.ReleaseDistanceNm:0.0}nm 有「放行」線：下一架到場機還在線外，才放行等待點上的離場機；決斷點 DA 在 {Ils.DecisionDistanceNm:0.0}nm"));
        }

        var thr = w.ActiveRunway!.Threshold;
        sb.AppendLine("航點（DCT、HOLD 用）：");
        foreach (var f in ap.Fixes.OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            sb.AppendLine(F($"  {f.Name,-6} ({f.Pos.X:0.0},{f.Pos.Y:0.0})  在跑道頭 {thr.BearingTo(f.Pos):000}° {Vec2.Distance(thr, f.Pos):0.0}nm"));
        }

        sb.AppendLine("到場程序（STAR，A = 在此高度通過、S = 通過速度；→ 之後是程序終點接的公告進場路線，許可 ILS 後照它飛）：");
        foreach (var s in ap.Stars)
        {
            sb.AppendLine($"  {s.Name}: {Route(s.Fixes)}{(s.Approach is { } app ? $" → {Route(app)}" : "")}");
        }

        sb.AppendLine("離場程序（SID，A = 爬升到）：");
        foreach (var s in ap.Departures)
        {
            sb.AppendLine($"  {s.Name}（跑道 {s.Runway}）: {Route(s.Fixes)}");
        }

        sb.AppendLine(F($"離場機飛完 SID 或離機場 {World.HandoffRangeNm:0}nm 自動交給區管；到場機飛出 {World.RemovalRangeNm:0}nm 算飛出管制範圍。"));
        sb.AppendLine(F($"面板能給的：航向 005–360 每 {ClearanceGrid.HeadingStepDeg:0} 度，高度 A{ClearanceGrid.MinAltitudeFt / 100:000}–A{ClearanceGrid.MaxAltitudeFt / 100:000} 每 1000 呎，速度 S{ClearanceGrid.MinSpeedKt:0}–S{ClearanceGrid.MaxSpeedKt:0} 每 10 節（機型飛不了的灰掉）："));
        foreach (var t in catalog.AircraftTypes.Values.OrderBy(t => t.Icao, StringComparer.Ordinal))
        {
            sb.AppendLine(F($"  {t.Icao} 尾流 {t.Wake}：可指定 {t.MinSpeedKt:0}–{t.MaxSpeedKt:0} 節"));
        }

        return sb.ToString();
    }

    private static string Route(IReadOnlyList<StarFix> fixes) =>
        string.Join(" ", fixes.Select(f => f.Fix + (f.AltFt is { } a ? F($" A{a / 100:000}") : "") + (f.SpeedKt is { } s ? F($" S{s:0}") : "")).Select(x => $"[{x}]"));

    /// <summary>右鍵拖曳量距離：兩點之間的距離和方位。點可以是呼號、航點、THR（跑道頭）或「x,y」。</summary>
    public static string Measure(World w, string from, string to)
    {
        (Vec2 Pos, Aircraft? Aircraft)? Point(string name)
        {
            if (w.Aircraft.FirstOrDefault(a => a.Callsign == name && a.Phase != FlightPhase.Holding && !a.HandedOff) is { } a)
            {
                return (a.Position, a);
            }

            if (w.Airport!.Fixes.FirstOrDefault(f => f.Name == name) is { } f)
            {
                return (f.Pos, null);
            }

            if (name == "THR")
            {
                return (w.ActiveRunway!.Threshold, null);
            }

            var xy = name.Split(',');
            return xy.Length == 2 && double.TryParse(xy[0], Inv, out double x) && double.TryParse(xy[1], Inv, out double y)
                ? (new Vec2(x, y), null)
                : null;
        }

        if (Point(from) is not { } pa || Point(to) is not { } pb)
        {
            return $"量不到：{from} 或 {to} 不是雷達上的飛機、航點、THR 或 x,y";
        }

        var (a, ac) = pa;
        var (b, bc) = pb;

        string alt = ac is not null && bc is not null ? F($"，高度差 {Math.Abs(ac.AltitudeFt - bc.AltitudeFt):0} 呎") : "";
        return F($"{from} → {to}：{a.BearingTo(b):000}° {Vec2.Distance(a, b):0.0}nm{alt}");
    }
}
