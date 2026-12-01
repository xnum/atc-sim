using System;
using System.Collections.Generic;
using System.Linq;
using AtcSim.Sim;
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
    private static readonly Color FixColor = new("6f8fb0");
    private static readonly Color Target = new("8fe39a");
    private static readonly Color LabelColor = new("c4f0c9");
    private static readonly Color Hud = new("7d93ab");
    private static readonly Color DraftColor = new("5fd4f4");
    private static readonly Color UnableColor = new("ff5a5a");
    private static readonly Color AlertColor = new("ff4d4d");
    private static readonly Color MeasureColor = new("e8d27a");

    private readonly Dictionary<string, List<RadarReturn>> _returns = new();
    private readonly Dictionary<string, Rect2> _hitAreas = new();
    private readonly Font _font = Fonts.Mono;
    private long _lastSweep = -1;
    private float _pxPerNm;
    private Vec2 _centerNm = new(-4, 0);
    private Vector2? _panFrom;
    private Vec2? _measureFrom;
    private Vec2 _measureTo;

    public World World { get; init; } = null!;
    public CommandPanel? Panel { get; set; }

    /// <summary>點到飛機（目標或標籤）：呼號、按鍵、點擊位置。</summary>
    public event Action<string, MouseButton, Vector2>? AircraftClicked;

    /// <summary>飛機目前顯示在畫面上的位置（最近一次掃描），找不到為 null。</summary>
    public Vector2? ScreenPositionOf(string callsign) =>
        _returns.TryGetValue(callsign, out var h) ? ToScreen(h[^1].Pos) : null;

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

        QueueRedraw();
    }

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
        _hitAreas.Clear();
        foreach (var history in _returns.Values)
        {
            DrawTrack(history);
        }

        DrawConflictLines();
        DrawHeadingPreview();
        DrawMeasure();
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
        var alive = new HashSet<string>();
        foreach (var a in World.Aircraft)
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
        }
    }

    private void DrawMap()
    {
        var airport = World.Airport;
        if (airport is null)
        {
            return;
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
            DrawDashedLine(ToScreen(rwy.Threshold), ToScreen(rwy.Threshold.Move(back, 15)), Centerline, 1f, 6f);
            for (int nm = 1; nm <= 15; nm++)
            {
                Vec2 at = rwy.Threshold.Move(back, nm);
                double half = nm % 5 == 0 ? 0.6 : 0.25;
                DrawLine(ToScreen(at.Move(back + 90, half)), ToScreen(at.Move(back - 90, half)), Centerline, 1f, true);
            }
        }
    }

    private void DrawTrack(List<RadarReturn> history)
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
        _labelColor = alert ? AlertColor : LabelColor;

        // 速度向量線：一分鐘後的位置。
        DrawLine(pos, ToScreen(r.Pos.Move(r.HeadingDeg, r.GroundSpeedKt / 60.0)), target, 1f, true);
        DrawRect(new Rect2(pos - new Vector2(3, 3), new Vector2(6, 6)), target, filled: false, width: 1.5f);

        Vector2 label = pos + new Vector2(14, -30);
        DrawLine(pos + new Vector2(4, -4), label + new Vector2(-2, 10), target with { A = 0.6f }, 1f, true);

        // 標籤上的指令欄位讀即時狀態，不等雷達掃描：這是管制員自己輸入的資料，複誦動畫要立刻看得到。
        var aircraft = World.Aircraft.FirstOrDefault(a => a.Callsign == r.Callsign);
        var pilot = aircraft?.Pilot;
        string trend = r.VerticalSpeedFpm < -300 ? "↓" : r.VerticalSpeedFpm > 300 ? "↑" : " ";
        DrawString(_font, label, r.Callsign, fontSize: FontSize, modulate: _labelColor);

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
        Field(pilot?.Speed, v => $"S{v:0}");
        Field(pilot?.Approach, rwy => $"ILS{rwy}");
        Field(pilot?.Landing, _ => "LAND");

        // 飛行員開口：目標脈衝。
        if (pilot?.LastTransmissionTick is { } said && World.TimeSeconds - said * World.TickSeconds is var age and < 0.8)
        {
            float t = (float)(age / 0.8);
            DrawArc(pos, 6 + 18 * t, 0, Mathf.Tau, 32, _labelColor with { A = 1 - t }, 2f, true);
        }

        _hitAreas[r.Callsign] = new Rect2(pos - new Vector2(10, 10), new Vector2(20, 20))
            .Merge(new Rect2(label - new Vector2(0, LineHeight), new Vector2(Math.Max(90, line4.X - label.X), LineHeight * 4.3f)));
    }

    private Color _labelColor = LabelColor;

    private const int FontSize = 12;
    private const float LineHeight = 14;

    private float DrawText(Vector2 at, string text, Color color, bool hollow = false)
    {
        if (hollow)
        {
            DrawStringOutline(_font, at, text, fontSize: FontSize, size: 2, modulate: color);
            DrawString(_font, at, text, fontSize: FontSize, modulate: new Color("0a1422"));
        }
        else
        {
            DrawString(_font, at, text, fontSize: FontSize, modulate: color);
        }

        return _font.GetStringSize(text, HorizontalAlignment.Left, -1, FontSize).X;
    }

    /// <summary>
    /// 空心 = 說了、還沒複誦；實心 = 飛行員複誦的值（可能和說的不同，看起來就是跳了一下）。
    /// Unable 抖動變紅、Say again 淡出，之後退回上一個已確認的值。
    /// </summary>
    private float DrawClearance<T>(Vector2 at, Clearance<T> c, Func<T, string> format)
        where T : notnull
    {
        double age = World.TimeSeconds - c.PhaseTick * World.TickSeconds;
        switch (c.Phase)
        {
            case ClearancePhase.Sent:
                return DrawText(at, format(c.Commanded), _labelColor, hollow: true);
            case ClearancePhase.ReadBack or ClearancePhase.Executing:
                return DrawText(at, format(c.ReadBack), age < 1 ? Colors.White : _labelColor);
            case ClearancePhase.Unable when age < 2:
                return DrawText(at + new Vector2(3 * MathF.Sin((float)age * 40), 0), format(c.Commanded), UnableColor);
            case ClearancePhase.SayAgain when age < 1.5:
                return DrawText(at, format(c.Commanded), _labelColor with { A = (float)(1 - age / 1.5) }, hollow: true);
            default:
                return c.Previous is { } p ? DrawClearance(at, p, format) : 0;
        }
    }

    private static string LateralText(LateralClearance l) => l switch
    {
        HeadingClearance h => $"H{(h.HeadingDeg == 0 ? 360 : h.HeadingDeg):000}",
        DirectClearance d => $">{d.Fix}",
        OwnNavigationClearance o => $">{o.Fix}",
        GoAroundClearance => "GA",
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
