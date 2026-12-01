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

    private readonly Dictionary<string, List<RadarReturn>> _returns = new();
    private readonly Font _font = new SystemFont { FontNames = new[] { "Menlo", "Monaco", "Courier New" } };
    private long _lastSweep = -1;
    private float _pxPerNm;
    private Vec2 _centerNm = new(-4, 0);

    public World World { get; init; } = null!;
    public double SimSpeed { get; init; } = 1;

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
        foreach (var history in _returns.Values)
        {
            DrawTrack(history);
        }

        DrawHud();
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

        // 速度向量線：一分鐘後的位置。
        DrawLine(pos, ToScreen(r.Pos.Move(r.HeadingDeg, r.GroundSpeedKt / 60.0)), Target, 1f, true);
        DrawRect(new Rect2(pos - new Vector2(3, 3), new Vector2(6, 6)), Target, filled: false, width: 1.5f);

        Vector2 label = pos + new Vector2(14, -30);
        DrawLine(pos + new Vector2(4, -4), label + new Vector2(-2, 10), Target with { A = 0.6f }, 1f, true);

        string trend = r.VerticalSpeedFpm < -300 ? "↓" : r.VerticalSpeedFpm > 300 ? "↑" : " ";
        string cleared = Math.Abs(r.ClearedAltitudeFt - r.AltitudeFt) > 50 ? Hundreds(r.ClearedAltitudeFt) : "";
        DrawString(_font, label, r.Callsign, fontSize: 12, modulate: LabelColor);
        DrawString(_font, label + new Vector2(0, 14), $"{Hundreds(r.AltitudeFt)}{trend}{cleared}", fontSize: 12, modulate: LabelColor);
        DrawString(_font, label + new Vector2(0, 28), $"{r.TypeIcao} {r.Wake} {r.IasKt:000}", fontSize: 12, modulate: LabelColor);
    }

    private void DrawHud()
    {
        string name = World.Airport is { } a ? $"{a.Icao} {a.Name}" : "";
        var t = TimeSpan.FromSeconds(World.TimeSeconds);
        string speed = SimSpeed != 1 ? $"   DEBUG x{SimSpeed:0.#}" : "";
        DrawString(_font, new Vector2(16, 24), $"{name}   {(int)t.TotalMinutes:00}:{t.Seconds:00}{speed}", fontSize: 13, modulate: Hud);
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
