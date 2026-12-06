using System;
using System.Collections.Generic;
using AtcSim.Sim;
using Godot;

namespace AtcSim.Game;

/// <summary>
/// 扣分直接標在雷達上出事的飛機旁邊：扣幾分、為什麼，並圈出相關的兩架。
/// 右上角的得分列表不在視線裡，玩家常常不知道剛剛被扣了什麼。
/// 自己一層、畫在無線電對話框之上，免得被蓋住。
/// </summary>
public partial class PenaltyMarks : Node2D
{
    /// <summary>標多久（真實時間，不跟著模擬倍速縮短）。</summary>
    private const ulong ShowMs = 6000;

    private static readonly Color Background = new(0.08f, 0.02f, 0.02f, 0.85f);

    private readonly Font _sans = Fonts.Sans;
    private readonly List<(SimEvent Event, ulong ShownAtMs)> _shown = new();
    private int _eventsSeen;

    public World World { get; init; } = null!;
    public RadarScope Radar { get; init; } = null!;

    /// <summary>載入的存檔之前扣過的分不再標一次。</summary>
    public override void _Ready() => _eventsSeen = World.Events.Count;

    public override void _Process(double delta)
    {
        // 新的扣分事件：記下第一次看到的真實時間。
        var events = World.Events;
        ulong now = Time.GetTicksMsec();
        for (; _eventsSeen < events.Count; _eventsSeen++)
        {
            if (Scoring.Points(events[_eventsSeen]) < 0)
            {
                _shown.Add((events[_eventsSeen], now));
            }
        }

        _shown.RemoveAll(p => now - p.ShownAtMs > ShowMs);
    }

    public override void _Draw()
    {
        ulong now = Time.GetTicksMsec();
        if (_shown.Count > 0)
        {
            Redraw.Request(); // 淡出
        }

        foreach (var (e, shownAt) in _shown)
        {
            // 已經不在雷達上（飛出範圍、落地離開）就只留在右上角的列表。
            if (Radar.ScreenPositionOf(e.Callsign) is not { } p)
            {
                continue;
            }

            float alpha = Math.Clamp((ShowMs - (now - shownAt)) / 1500f, 0, 1);
            Color color = (e.Kind == SimEventKind.WakeViolation ? RadarScope.WakeColor : RadarScope.AlertColor) with { A = alpha };
            DrawArc(p, 18, 0, Mathf.Tau, 48, color, 2.5f, true);
            if (e.Other is { } other && Radar.ScreenPositionOf(other) is { } q)
            {
                DrawArc(q, 18, 0, Mathf.Tau, 48, color, 2.5f, true);
            }

            string text = $"{Scoring.Points(e)}  {Text(e)}";
            Vector2 size = _sans.GetStringSize(text, HorizontalAlignment.Left, -1, 16);
            var box = new Rect2(p + new Vector2(-size.X / 2 - 6, -50), size + new Vector2(12, 8));
            DrawRect(box, Background with { A = Background.A * alpha });
            DrawRect(box, color, filled: false, width: 1.5f);
            DrawString(_sans, box.Position + new Vector2(6, size.Y - 2), text, fontSize: 16, modulate: color);
        }
    }

    private static string Text(SimEvent e) => e.Kind switch
    {
        SimEventKind.LossOfSeparation => $"失隔 {e.Callsign} / {e.Other}",
        SimEventKind.WakeViolation when e.Detail == "2min" => $"起飛尾流：{e.Other} 後要 2 分鐘",
        SimEventKind.WakeViolation => $"尾流：{e.Other} 後要 {e.Detail}",
        SimEventKind.GoAround => "重飛",
        SimEventKind.EmergencyDelayed => $"{e.Other} 插在緊急機前面落地",
        _ => Hud.Describe(e),
    };
}
