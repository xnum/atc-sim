using System;
using System.Collections.Generic;
using System.Linq;
using AtcSim.Sim;
using AtcSim.Sim.Data;
using Godot;

namespace AtcSim.Game;

/// <summary>
/// 雷達畫面，只讀取 World，不改變模擬狀態。
/// 飛機位置與標籤只在雷達掃描時更新（每 4 秒），和真實進近雷達一樣。
/// </summary>
public partial class RadarScope : Node2D
{
    private const double SweepSeconds = 4.0;
    private const int HistoryDots = 5;
    private const float MinPxPerNm = 2f;
    private const float MaxPxPerNm = 80f;
    private const float InitialRadiusNm = 36f;

    private static readonly Color Coast = new("2b4462");
    private static readonly Color Ring = new("16253a");
    private static readonly Color RunwayColor = new("c9d3de");
    private static readonly Color Centerline = new("51657d");
    private static readonly Color RouteColor = new("24405e");
    private static readonly Color ApproachRouteColor = new("24405e", 0.55f);
    private static readonly Color FixColor = new("6f8fb0");
    private static readonly Color Target = new("8fe39a");
    private static readonly Color LabelColor = new("c4f0c9");
    private static readonly Color Hud = new("7d93ab");
    private static readonly Color DraftColor = new("5fd4f4");
    internal static readonly Color AlertColor = new("ff4d4d");
    private static readonly Color DecisionColor = new("ffd84d");
    private static readonly Color ReleaseColor = new("7fd1c7");
    private static readonly Color MeasureColor = new("e8d27a");
    private static readonly Color HandedOffColor = new("5f7690");
    private static readonly Color BandTint = new(0.16f, 0.30f, 0.46f, 0.07f);
    private static readonly Color BandLabel = new(0.45f, 0.60f, 0.76f, 0.55f);
    private static readonly Color SectorFill = new(0.62f, 0.48f, 0.92f, 0.16f);
    private static readonly Color SectorEdge = new(0.62f, 0.48f, 0.92f, 0.5f);
    private static readonly Color HoverColor = new("8fd0ff");
    internal static readonly Color WakeColor = new("ffa94d");
    private static readonly Color SpacingColor = new("8aa3bd");
    private static readonly Color SeparationRingColor = new(0.56f, 0.89f, 0.6f, 0.22f);

    /// <summary>隔離圈半徑：3 海浬的一半，兩圈相碰就是水平 3 海浬。</summary>
    private const double SeparationRingNm = SeparationMonitor.LateralNm / 2;

    private readonly Dictionary<string, List<RadarReturn>> _returns = new();
    private readonly Dictionary<string, Rect2> _hitAreas = new();
    private readonly Font _font = Fonts.Mono;
    private readonly Font _sans = Fonts.Sans;
    private IReadOnlyList<FinalSpacingMarker> _spacing = Array.Empty<FinalSpacingMarker>();
    private long _lastSweep = -1;
    private float _pxPerNm;
    private Vec2 _centerNm = new(-4, 0);
    private Vector2? _panFrom;
    private Vec2? _measureFrom;
    private Vec2 _measureTo;

    public World World { get; init; } = null!;
    public CommandPanel? Panel { get; set; }

    /// <summary>教學中：畫建議路線、標出要看的飛機或延長線，並一律顯示下滑道高度。</summary>
    public TutorialRun? Tutorial { get; init; }

    /// <summary>到場進度條架：滑鼠停在哪張進度條上，這裡就把那架飛機亮起來。</summary>
    public ArrivalBay? Arrivals { get; set; }

    /// <summary>滑鼠停在哪架飛機（目標或標籤）上，沒有為 null。</summary>
    public string? Hovered { get; private set; }

    /// <summary>點到飛機（目標或標籤）：呼號、按鍵、點擊位置。</summary>
    public event Action<string, MouseButton, Vector2>? AircraftClicked;

    /// <summary>飛機目前顯示在畫面上的位置（最近一次掃描），找不到為 null。</summary>
    public Vector2? ScreenPositionOf(string callsign) =>
        _returns.TryGetValue(callsign, out var h) ? ToScreen(h[^1].Pos) : null;

    /// <summary>飛機資料標籤在畫面上的範圍（最近一次繪製），找不到為 null。</summary>
    public Rect2? LabelRectOf(string callsign) => _labelRects.TryGetValue(callsign, out var r) ? r : null;

    private readonly Dictionary<string, Rect2> _labelRects = new();

    public override void _Process(double delta)
    {
        if (_pxPerNm == 0)
        {
            // 開場讓整個進近空域（約 36 海浬半徑）剛好填滿視窗短邊。
            Vector2 size = GetViewportRect().Size;
            _pxPerNm = Mathf.Clamp(Math.Min(size.X, size.Y) / 2 / InitialRadiusNm, MinPxPerNm, MaxPxPerNm);
        }

        long sweep = (long)Math.Floor(World.TimeSeconds / SweepSeconds);
        if (sweep != _lastSweep)
        {
            _lastSweep = sweep;
            Sweep();
        }

        Hovered = Arrivals?.Covers(_mouse) == true ? null : _hitAreas.FirstOrDefault(kv => kv.Value.HasPoint(_mouse)).Key;
    }

    // 用 _Input：游標停在哪裡，不管別的節點有沒有處理這個移動事件。
    public override void _Input(InputEvent @event)
    {
        if (@event is InputEventMouseMotion motion)
        {
            _mouse = motion.Position;
        }
    }

    private Vector2 _mouse = new(-1, -1);

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left or MouseButton.Right } click)
        {
            // 用畫面上顯示的位置判斷，不是飛機的即時位置：玩家只看得到雷達回波。
            string? hit = _hitAreas.FirstOrDefault(kv => kv.Value.HasPoint(click.Position)).Key;
            if (hit is not null)
            {
                AircraftClicked?.Invoke(hit, click.ButtonIndex, click.Position);
            }
            else if (click.ButtonIndex == MouseButton.Left)
            {
                _panFrom = click.Position; // 拖曳空白處平移地圖
            }
            else
            {
                _measureFrom = _measureTo = ToNm(click.Position); // 右鍵拖曳量距離方位
            }

            GetViewport().SetInputAsHandled();
            return;
        }

        if (@event is InputEventMouseButton { Pressed: false, ButtonIndex: MouseButton.Left or MouseButton.Right } release)
        {
            if (release.ButtonIndex == MouseButton.Left)
            {
                _panFrom = null;
            }
            else
            {
                _measureFrom = null;
            }

            return;
        }

        if (@event is InputEventMouseMotion motion)
        {
            if (_panFrom is { } from)
            {
                Vector2 d = (motion.Position - from) / _pxPerNm;
                _centerNm = new Vec2(_centerNm.X - d.X, _centerNm.Y + d.Y);
                _panFrom = motion.Position;
            }

            if (_measureFrom is not null)
            {
                _measureTo = ToNm(motion.Position);
            }

            return;
        }

        // 滾輪、觸控板雙指捲動、雙指縮放都只用來縮放，以游標位置為中心。
        float factor = @event switch
        {
            InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp } b => 1 + 0.1f * Math.Max(b.Factor, 1),
            InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelDown } b => 1 / (1 + 0.1f * Math.Max(b.Factor, 1)),
            InputEventPanGesture g => Mathf.Exp(-g.Delta.Y * 0.05f),
            InputEventMagnifyGesture m => m.Factor,
            _ => 1f,
        };

        if (factor != 1f)
        {
            ZoomAt(GetLocalMousePosition(), factor);
            GetViewport().SetInputAsHandled();
        }
    }

    public override void _Draw()
    {
        DrawMap();
        DrawSpacingMarkers();
        DrawSeparationRings();
        DrawGuidePath();
        _hitAreas.Clear();
        _labelRects.Clear();
        // 依呼號順序放標籤，結果穩定；每個標籤挑和已放好的標籤、其他目標重疊最少的角落。
        var placed = new List<Rect2>();
        var targets = _returns.Values.Select(h => ToScreen(h[^1].Pos)).ToList();
        foreach (var (callsign, history) in _returns.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            Vector2 pos = ToScreen(history[^1].Pos);
            Rect2 box = PlaceLabel(callsign, pos, placed, targets);
            placed.Add(box);
            _labelRects[callsign] = box;
            DrawTrack(history, box);
        }

        DrawConflictLines();
        DrawWakeLines();
        DrawHeadingPreview();
        DrawMeasure();
        DrawTutorialFocus();
    }

    /// <summary>
    /// 隔離圈：每架歸你管的空中飛機外面畫半徑 1.5 海浬的圈，兩圈相碰就是水平 3 海浬（高度差 1000 呎以上則不算失隔）。
    /// 類似真實雷達（例如 STARS）可以加在目標外的距離圈。
    /// </summary>
    private void DrawSeparationRings()
    {
        if (!AssistSettings.SpacingAids)
        {
            return;
        }

        float radius = (float)(SeparationRingNm * _pxPerNm);
        foreach (var a in World.Aircraft.Where(a => a is { Phase: FlightPhase.Airborne, HandedOff: false }))
        {
            if (ScreenPositionOf(a.Callsign) is { } p)
            {
                DrawArc(p, radius, 0, Mathf.Tau, 64, SeparationRingColor, 1f, true);
            }
        }
    }

    /// <summary>
    /// 五邊間隔標記：前機後方、後機最近能到的位置，畫在延長線上。橘色是尾流間隔，灰藍是 3 海浬。
    /// 用上一次掃描的位置，和雷達目標一起跳。
    /// </summary>
    private void DrawSpacingMarkers()
    {
        if (!AssistSettings.SpacingAids)
        {
            return;
        }

        foreach (var m in _spacing)
        {
            double back = m.Runway.CourseDeg + 180;
            Vec2 at = m.Runway.Threshold.Move(back, m.AlongNm);
            Color color = m.Wake ? WakeColor : SpacingColor;
            Vector2 left = ToScreen(at.Move(back - 90, 0.7));
            DrawLine(left, ToScreen(at.Move(back + 90, 0.7)), color, 2f, true);
            string text = m.Wake ? $"{m.Follower} 尾流 {m.MinimumNm:0}nm" : $"{m.Follower} {m.MinimumNm:0}nm";
            DrawString(_sans, left + new Vector2(4, -4), text, fontSize: 11, modulate: color);
        }
    }

    /// <summary>五邊尾流間隔不足的兩機之間畫橘線（失隔是紅線）。</summary>
    private void DrawWakeLines()
    {
        foreach (var pair in World.Separation.WakeConflicts)
        {
            if (ScreenPositionOf(pair.A) is { } a && ScreenPositionOf(pair.B) is { } b)
            {
                DrawDashedLine(a, b, WakeColor, 1.5f, 5f);
            }
        }
    }

    /// <summary>教學的建議路線：淡色粗線，只是參考，飛機不會自己照著飛。</summary>
    private void DrawGuidePath()
    {
        if (Tutorial?.GuidePath is { Count: > 1 } path)
        {
            DrawPolyline(path.Select(ToScreen).ToArray(), TutorialOverlay.Accent with { A = 0.18f }, 6f, true);
        }
    }

    /// <summary>教學要你看的飛機：閃爍的圓圈。</summary>
    private void DrawTutorialFocus()
    {
        if (Tutorial?.Current?.Focus is { } focus && ScreenPositionOf(focus) is { } p)
        {
            float pulse = TutorialOverlay.Pulse;
            DrawArc(p, 16 + 6 * pulse, 0, Mathf.Tau, 48, TutorialOverlay.Accent with { A = 0.5f + 0.5f * pulse }, 2.5f, true);
        }
    }

    /// <summary>失隔的兩機之間畫紅線（STCA 只讓標籤閃，不畫線）。</summary>
    private void DrawConflictLines()
    {
        foreach (var pair in World.Separation.Conflicts)
        {
            if (ScreenPositionOf(pair.A) is { } a && ScreenPositionOf(pair.B) is { } b)
            {
                DrawLine(a, b, AlertColor, 1.5f, true);
            }
        }
    }

    /// <summary>量測線：方位與距離，和真實雷達的 range/bearing line 一樣。</summary>
    private void DrawMeasure()
    {
        if (_measureFrom is not { } from)
        {
            return;
        }

        Vector2 a = ToScreen(from);
        Vector2 b = ToScreen(_measureTo);
        DrawLine(a, b, MeasureColor, 1.5f, true);
        DrawCircle(a, 2.5f, MeasureColor);
        double bearing = Math.Round(from.BearingTo(_measureTo));
        string text = $"{(bearing == 0 ? 360 : bearing):000}° {Vec2.Distance(from, _measureTo):0.0}nm";
        DrawString(_font, b + new Vector2(10, -6), text, fontSize: 13, modulate: MeasureColor);
    }

    private void Sweep()
    {
        _spacing = World.FinalSpacingMarkers();
        var alive = new HashSet<string>();
        // 等待點上排隊的離場飛機擠在同一點，只在進度條上顯示。
        foreach (var a in World.Aircraft.Where(a => a.Phase != FlightPhase.Holding))
        {
            alive.Add(a.Callsign);
            if (!_returns.TryGetValue(a.Callsign, out var history))
            {
                history = new List<RadarReturn>();
                _returns[a.Callsign] = history;
            }

            history.Add(new RadarReturn(a.Callsign, a.Type.Icao, a.Type.Wake.ToString()[0], a.Position, a.HeadingDeg,
                a.AltitudeFt, a.ClearedAltitudeFt, a.VerticalSpeedFpm, a.IasKt, a.GroundSpeedKt));
            if (history.Count > HistoryDots + 1)
            {
                history.RemoveAt(0);
            }
        }

        foreach (string gone in _returns.Keys.Where(k => !alive.Contains(k)).ToList())
        {
            _returns.Remove(gone);
            _labelSlot.Remove(gone);
        }
    }

    /// <summary>
    /// 高度圈：依到場程序的高度一圈一圈往下（約 40 海浬 11000、25 海浬 8000、15 海浬 6000，五邊 3000）。
    /// 外圈到內圈每圈的半徑（海浬）與標示；最後一圈沒有外緣，畫到地圖邊。
    /// 是直線距離，不是還要飛的距離：在跑道旁往外飛的飛機離機場近，卻不必更低。只是大約，不判斷對錯。
    /// </summary>
    private static readonly (double InnerNm, string Label)[] AltitudeBands =
    {
        (35, "080–110"), (25, "060–080"), (15, "040–060"), (10, "030"), (0, "ILS"),
    };

    /// <summary>標示放的方位：避開到場程序（230、286–313、145–168）、離場程序（21、84），
    /// 以及五邊東南側的下滑道高度標示，所以放在西邊和北邊。</summary>
    private static readonly double[] BandLabelBearings = { 260, 350 };

    private void DrawAltitudeRings()
    {
        Vector2 center = ToScreen(new Vec2(0, 0));
        // 由外往內疊同一個半透明色，越裡面越深。
        double outer = 60;
        foreach (var (inner, _) in AltitudeBands)
        {
            DrawCircle(center, (float)(outer * _pxPerNm), BandTint);
            outer = inner;
        }

        outer = 45; // 最外圈的標示放在 35–45 海浬之間
        foreach (var (inner, label) in AltitudeBands)
        {
            double mid = (inner + outer) / 2;
            foreach (double bearing in BandLabelBearings)
            {
                Vector2 at = ToScreen(new Vec2(0, 0).Move(bearing, mid));
                Vector2 size = _font.GetStringSize(label, fontSize: 13);
                DrawString(_font, at + new Vector2(-size.X / 2, 5), label, fontSize: 13, modulate: BandLabel);
            }

            outer = inner;
        }
    }

    /// <summary>
    /// localizer 截獲區：訊號從跑道另一端的天線往外張開 ±2.5°，離跑道頭 1–25 海浬內可以截獲。
    /// 和 <see cref="Ils.LocalizerDeviationDeg"/>、Aircraft.UpdateApproachCapture 用同一組數字，畫的就是真的判斷範圍。
    /// </summary>
    private void DrawLocalizerSector(Runway rwy, double back)
    {
        double tan = Math.Tan(Ils.LocalizerHalfWidthDeg * Math.PI / 180);
        Vector2 Edge(double alongNm, int side) => ToScreen(rwy.Threshold.Move(back, alongNm)
            .Move(back + side * 90, (alongNm + rwy.LengthNm) * tan));

        var near = (Left: Edge(1, -1), Right: Edge(1, 1));
        var far = (Left: Edge(Ils.MaxCaptureRangeNm, -1), Right: Edge(Ils.MaxCaptureRangeNm, 1));
        DrawColoredPolygon(new[] { near.Left, far.Left, far.Right, near.Right }, SectorFill);
        DrawLine(near.Left, far.Left, SectorEdge, 1f, true);
        DrawLine(near.Right, far.Right, SectorEdge, 1f, true);
    }

    private void DrawMap()
    {
        var airport = World.Airport;
        if (airport is null)
        {
            return;
        }

        if (AssistSettings.AltitudeRings || Tutorial is not null)
        {
            DrawAltitudeRings();
        }

        for (int r = 5; r <= 60; r += 5)
        {
            DrawArc(ToScreen(new Vec2(0, 0)), r * _pxPerNm, 0, Mathf.Tau, 180, Ring, 1f, true);
        }

        DrawPolyline(airport.Coastline.Select(ToScreen).ToArray(), Coast, 1.5f, true);

        var fixes = airport.Fixes.ToDictionary(f => f.Name, f => f.Pos);
        foreach (var star in airport.Stars)
        {
            DrawPolyline(star.Fixes.Select(f => ToScreen(fixes[f.Fix])).ToArray(), RouteColor, 1f, true);

            // 公告的進場路線（許可進場後自己飛的那段）接在程序終點後面，線較淡，和程序本身分得出來。
            if (star.Approach is { Count: > 0 } approach)
            {
                DrawPolyline(star.Fixes.TakeLast(1).Concat(approach).Select(f => ToScreen(fixes[f.Fix])).ToArray(),
                    ApproachRouteColor, 1f, true);
            }
        }

        // SID 用虛線，從跑道尾畫起，和到場程序分得出來。
        foreach (var sid in airport.Departures)
        {
            if (airport.Runways.FirstOrDefault(r => r.Id == sid.Runway) is not { } dep)
            {
                continue;
            }

            Vector2 from = ToScreen(dep.End);
            foreach (var f in sid.Fixes)
            {
                Vector2 to = ToScreen(fixes[f.Fix]);
                DrawDashedLine(from, to, RouteColor, 1f, 6f);
                from = to;
            }
        }

        foreach (var fix in airport.Fixes)
        {
            Vector2 p = ToScreen(fix.Pos);
            DrawPolyline(new[] { p + new Vector2(0, -5), p + new Vector2(4.5f, 3), p + new Vector2(-4.5f, 3), p + new Vector2(0, -5) }, FixColor, 1f, true);
            DrawString(_font, p + new Vector2(7, 4), fix.Name, fontSize: 11, modulate: FixColor);
        }

        foreach (var rwy in airport.Runways)
        {
            DrawLine(ToScreen(rwy.Threshold), ToScreen(rwy.Threshold.Move(rwy.CourseDeg, rwy.LengthNm)), RunwayColor, 3f, true);

            // 跑道延長線與每海浬刻度，5、10、15 海浬刻度較長。
            double back = Heading.Normalize(rwy.CourseDeg + 180);
            if (AssistSettings.LocalizerSector || Tutorial is not null)
            {
                DrawLocalizerSector(rwy, back);
            }

            DrawDashedLine(ToScreen(rwy.Threshold), ToScreen(rwy.Threshold.Move(back, 15)), Centerline, 1f, 6f);
            for (int nm = 1; nm <= 15; nm++)
            {
                Vec2 at = rwy.Threshold.Move(back, nm);
                double half = nm % 5 == 0 ? 0.6 : 0.25;
                DrawLine(ToScreen(at.Move(back + 90, half)), ToScreen(at.Move(back - 90, half)), Centerline, 1f, true);
            }

            // 放行線：下一架到場機還在這條線外，才放行離場（見 Ils.ReleaseDistanceNm）。只畫位置，不變色。
            Vec2 release = rwy.Threshold.Move(back, Ils.ReleaseDistanceNm);
            DrawLine(ToScreen(release.Move(back + 90, 0.35)), ToScreen(release.Move(back - 90, 0.35)), ReleaseColor, 1.5f, true);
            DrawString(_font, ToScreen(release.Move(back + 90, 0.35)) + new Vector2(-12, -4), "放行", fontSize: 10, modulate: ReleaseColor);

            // 決斷點：到這裡還沒有落地許可，飛行員就重飛。
            Vec2 da = rwy.Threshold.Move(back, Ils.DecisionDistanceNm);
            DrawLine(ToScreen(da.Move(back + 90, 0.35)), ToScreen(da.Move(back - 90, 0.35)), DecisionColor, 1.5f, true);
            DrawString(_font, ToScreen(da.Move(back + 90, 0.35)) + new Vector2(-8, -4), "DA", fontSize: 10, modulate: DecisionColor);

            if (Tutorial?.Current?.Focus == TutorialStep.Centerline)
            {
                DrawLine(ToScreen(rwy.Threshold), ToScreen(rwy.Threshold.Move(back, 15)),
                    TutorialOverlay.Accent with { A = 0.3f + 0.5f * TutorialOverlay.Pulse }, 4f, true);
            }

            // 輔助：5、10、15 海浬刻度旁標出下滑道在那裡的高度（百呎，和標籤同單位）。
            if (AssistSettings.AltitudeAssist || Tutorial is not null)
            {
                for (int nm = 5; nm <= 15; nm += 5)
                {
                    Vec2 end = rwy.Threshold.Move(back, nm).Move(back - 90, 0.6);
                    string text = $"{nm}nm {Hundreds(Ils.GlidepathFt(rwy, nm))}";
                    DrawString(_font, ToScreen(end) + new Vector2(6, 12), text, fontSize: 11, modulate: Hud);
                }
            }
        }
    }

    /// <summary>標籤的四個位置（右上、右下、左上、左下），存的是上次選的位置，沒有衝突就不動，免得標籤跳來跳去。</summary>
    private static readonly Vector2[] LabelOffsets =
    {
        new(14, -44), new(14, 10), new(-14 - LabelWidth, -44), new(-14 - LabelWidth, 10),
    };

    private const float LabelWidth = 104;
    private static readonly Vector2 LabelSize = new(LabelWidth, LineHeight * 4.3f);
    private readonly Dictionary<string, int> _labelSlot = new();

    private Rect2 PlaceLabel(string callsign, Vector2 pos, List<Rect2> placed, List<Vector2> targets)
    {
        float Overlap(Rect2 box) =>
            placed.Sum(p => p.Intersection(box).Area)
            + targets.Where(t => t != pos).Sum(t => new Rect2(t - new Vector2(6, 6), new Vector2(12, 12)).Intersection(box).Area);

        int preferred = _labelSlot.GetValueOrDefault(callsign);
        int best = preferred;
        float bestOverlap = Overlap(new Rect2(pos + LabelOffsets[preferred], LabelSize));
        for (int i = 0; i < LabelOffsets.Length && bestOverlap > 0; i++)
        {
            float overlap = Overlap(new Rect2(pos + LabelOffsets[i], LabelSize));
            if (overlap < bestOverlap)
            {
                (best, bestOverlap) = (i, overlap);
            }
        }

        _labelSlot[callsign] = best;
        return new Rect2(pos + LabelOffsets[best], LabelSize);
    }

    private void DrawTrack(List<RadarReturn> history, Rect2 labelBox)
    {
        for (int i = 0; i < history.Count - 1; i++)
        {
            float fade = (i + 1f) / history.Count;
            DrawCircle(ToScreen(history[i].Pos), 1.8f, Target with { A = 0.25f + 0.45f * fade });
        }

        var r = history[^1];
        Vector2 pos = ToScreen(r.Pos);

        // STCA：標籤與目標閃紅。這是真實雷達的最後防線，預測時間短，響了通常已經很近。
        bool alert = World.Separation.IsAlerting(r.Callsign) && (long)(World.TimeSeconds * 2) % 2 == 0;
        Color target = alert ? AlertColor : Target;
        // 已交給區管：暗色，表示不在你的頻道上。
        bool handedOff = World.Aircraft.FirstOrDefault(a => a.Callsign == r.Callsign)?.HandedOff == true;
        _labelColor = alert ? AlertColor : handedOff ? HandedOffColor : LabelColor;

        // 滑鼠停在這架的到場進度條上：圈出目標、框出標籤，看得出是哪一架。
        if (Arrivals?.Hovered == r.Callsign)
        {
            DrawArc(pos, 13, 0, Mathf.Tau, 40, HoverColor, 2f, true);
            DrawRect(labelBox.Grow(3), HoverColor, filled: false, width: 1.5f);
        }

        // 速度向量線：一分鐘後的位置。
        DrawLine(pos, ToScreen(r.Pos.Move(r.HeadingDeg, r.GroundSpeedKt / 60.0)), target, 1f, true);
        DrawRect(new Rect2(pos - new Vector2(3, 3), new Vector2(6, 6)), target, filled: false, width: 1.5f);

        Vector2 label = labelBox.Position + new Vector2(0, LineHeight);
        // 引線從目標拉到標籤框最近的一點。
        var anchor = new Vector2(Mathf.Clamp(pos.X, labelBox.Position.X - 2, labelBox.End.X), Mathf.Clamp(pos.Y, labelBox.Position.Y, labelBox.End.Y));
        DrawLine(pos + (anchor - pos).Normalized() * 5, anchor, target with { A = 0.6f }, 1f, true);

        // 標籤上的指令欄位讀即時狀態，不等雷達掃描：這是管制員自己輸入的資料，複誦動畫要立刻看得到。
        var aircraft = World.Aircraft.FirstOrDefault(a => a.Callsign == r.Callsign);
        var pilot = aircraft?.Pilot;
        string trend = r.VerticalSpeedFpm < -300 ? "↓" : r.VerticalSpeedFpm > 300 ? "↑" : " ";
        DrawString(_font, label, r.Callsign, fontSize: FontSize, modulate: _labelColor);
        if (aircraft is not null)
        {
            EmergencyBadge.DrawFor(this, _font, FontSize, label + new Vector2(_font.GetStringSize(r.Callsign, HorizontalAlignment.Left, -1, FontSize).X + 6, 0), aircraft);
        }

        Vector2 line2 = label + new Vector2(0, LineHeight);
        line2.X += DrawText(line2, $"{Hundreds(r.AltitudeFt)}{trend}", _labelColor);
        // 沒有指定高度（或 Unable / Say again 後沒有可退回的值）就顯示程序上的許可高度。
        float shown = pilot?.Altitude is { } alt ? DrawClearance(line2, alt, Hundreds) : 0;
        if (shown == 0 && Math.Abs(r.ClearedAltitudeFt - r.AltitudeFt) > 50)
        {
            DrawText(line2, Hundreds(r.ClearedAltitudeFt), _labelColor);
        }

        DrawString(_font, label + new Vector2(0, LineHeight * 2), $"{r.TypeIcao} {r.Wake} {r.IasKt:000}", fontSize: FontSize, modulate: _labelColor);

        Vector2 line4 = label + new Vector2(0, LineHeight * 3);
        void Field<T>(Clearance<T>? c, Func<T, string> format)
            where T : notnull
        {
            if (c is not null && DrawClearance(line4, c, format) is var w and > 0)
            {
                line4.X += w + 8;
            }
        }

        Field(pilot?.Lateral, LateralText);
        Field(pilot?.Speed, ClearanceText.Speed);
        if (pilot?.Approach is { } app && ClearanceText.DrawApproach(this, _font, FontSize, World.TimeSeconds, line4, app, aircraft!, _labelColor) is var aw and > 0)
        {
            line4.X += aw + 8;
        }

        Field(pilot?.Landing, l => l.Cleared ? "LAND" : "CONT");

        // 飛行員開口：目標脈衝。
        if (pilot?.LastTransmissionTick is { } said && World.TimeSeconds - said * World.TickSeconds is var age and < 0.8)
        {
            float t = (float)(age / 0.8);
            DrawArc(pos, 6 + 18 * t, 0, Mathf.Tau, 32, _labelColor with { A = 1 - t }, 2f, true);
        }

        _hitAreas[r.Callsign] = new Rect2(pos - new Vector2(10, 10), new Vector2(20, 20))
            .Merge(new Rect2(labelBox.Position, new Vector2(Math.Max(LabelWidth, line4.X - label.X), labelBox.Size.Y)));
    }

    private Color _labelColor = LabelColor;

    private const int FontSize = 12;
    private const float LineHeight = 14;

    private float DrawText(Vector2 at, string text, Color color) =>
        ClearanceText.Draw(this, _font, FontSize, at, text, color);

    private float DrawClearance<T>(Vector2 at, Clearance<T> c, Func<T, string> format)
        where T : notnull =>
        ClearanceText.Draw(this, _font, FontSize, World.TimeSeconds, at, c, format, _labelColor);

    internal static string LateralText(LateralClearance l) => l switch
    {
        HeadingClearance h => $"H{(h.HeadingDeg == 0 ? 360 : h.HeadingDeg):000}",
        DirectClearance d => $">{d.Fix}",
        OwnNavigationClearance o => $">{o.Fix}",
        GoAroundClearance => "GA",
        HoldClearance hold => $"HLD {hold.Fix}",
        OrbitClearance orbit => orbit.Direction == TurnDirection.Left ? "ORB L" : "ORB R",
        _ => "",
    };

    /// <summary>面板上準備中的航向，從飛機拉一條線到地圖上，看得出會飛去哪。</summary>
    private void DrawHeadingPreview()
    {
        if (Panel is not { IsOpen: true, Target: { } a, DraftHeading: { } heading }
            || !_returns.TryGetValue(a.Callsign, out var h))
        {
            return;
        }

        Vec2 from = h[^1].Pos;
        DrawDashedLine(ToScreen(from), ToScreen(from.Move(heading, 15)), DraftColor, 1.5f, 8f);
    }

    private static string Hundreds(double ft) => ((int)Math.Round(ft / 100)).ToString("000");

    private Vector2 ScreenCenter => GetViewportRect().Size / 2;

    // Sim 的 Y 向北，螢幕的 Y 向下。
    private Vector2 ToScreen(Vec2 nm) =>
        ScreenCenter + new Vector2((float)(nm.X - _centerNm.X), -(float)(nm.Y - _centerNm.Y)) * _pxPerNm;

    private Vec2 ToNm(Vector2 screen)
    {
        Vector2 v = (screen - ScreenCenter) / _pxPerNm;
        return new Vec2(_centerNm.X + v.X, _centerNm.Y - v.Y);
    }

    private void ZoomAt(Vector2 screen, float factor)
    {
        Vec2 anchor = ToNm(screen);
        _pxPerNm = Mathf.Clamp(_pxPerNm * factor, MinPxPerNm, MaxPxPerNm);
        Vector2 v = (screen - ScreenCenter) / _pxPerNm;
        _centerNm = new Vec2(anchor.X - v.X, anchor.Y + v.Y);
    }

    private sealed record RadarReturn(
        string Callsign, string TypeIcao, char Wake, Vec2 Pos, double HeadingDeg,
        double AltitudeFt, double ClearedAltitudeFt, double VerticalSpeedFpm, double IasKt, double GroundSpeedKt);
}
