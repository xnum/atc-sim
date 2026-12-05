using System;
using System.Collections.Generic;
using System.Linq;
using AtcSim.Sim;
using Godot;

namespace AtcSim.Game;

/// <summary>
/// 無線電對話框：最近一句話以不透明的框顯示在說話的飛機旁邊（在雷達標籤的另一側），
/// 地面上的離場機則顯示在進度條旁。每架飛機只顯示最新一句，新的取代舊的。
/// 顯示時間依句子長短，以「時鐘在走的真實時間」計：暫停時框不會消失，快轉時也不會一閃就過。
/// </summary>
public partial class RadioPopups : Node2D
{
    private const float MaxTextWidth = 300;
    private const float Pad = 8;
    private const int FontSize = 13;

    private static readonly Color Background = new(0.04f, 0.07f, 0.11f, 1f);
    private static readonly Color ControllerColor = new("9fc3e6");
    private static readonly Color PilotColor = new("c4f0c9");

    private readonly Font _font = Fonts.Mono;
    private readonly Dictionary<RadioMessage, double> _firstSeen = new();
    private int _seenCount;
    private double _activeSeconds;

    public World World { get; init; } = null!;
    public GameClock Clock { get; init; } = null!;
    public RadarScope Radar { get; init; } = null!;
    public StripBay Strips { get; init; } = null!;

    /// <summary>一句話顯示多久（秒，不含暫停）：至少 3 秒，長句多一點。</summary>
    private static double ShowSeconds(string text) => 3 + text.Length / 15.0;

    /// <summary>載入的存檔已經講過的話不再跳出來。</summary>
    public override void _Ready() => _seenCount = World.Radio.Count;

    public override void _Process(double delta)
    {
        if (Clock.Scale > 0)
        {
            _activeSeconds += delta;
        }

        for (; _seenCount < World.Radio.Count; _seenCount++)
        {
            _firstSeen[World.Radio[_seenCount]] = _activeSeconds;
        }

        QueueRedraw();
    }

    public override void _Draw()
    {
        // 每架飛機最新的一句。
        var latest = new Dictionary<string, RadioMessage>();
        foreach (var m in World.Radio.Skip(Math.Max(0, World.Radio.Count - 30)))
        {
            latest[m.Callsign] = m;
        }

        foreach (var m in latest.Values)
        {
            if (!_firstSeen.TryGetValue(m, out double seen) || _activeSeconds - seen > ShowSeconds(m.Text))
            {
                continue;
            }

            if (Anchor(m.Callsign) is { } anchor)
            {
                DrawPopup(m, anchor);
            }
        }
    }

    /// <summary>框要貼著的位置：目標點與框往哪一側長。</summary>
    private (Vector2 Point, bool ToRight)? Anchor(string callsign)
    {
        if (Radar.ScreenPositionOf(callsign) is { } p)
        {
            // 標籤在右邊就把框放左邊，反之亦然：不蓋住剛複誦完的標籤。
            bool labelOnRight = Radar.LabelRectOf(callsign) is not { } label || label.Position.X > p.X;
            return (p + new Vector2(labelOnRight ? -14 : 14, 0), !labelOnRight);
        }

        if (Strips.StripRectOf(callsign) is { } strip)
        {
            // 框往畫面中間長：進度條架預設在右側，框往左；被拖到左半邊就往右，不蓋住進度條。
            bool toRight = strip.GetCenter().X < GetViewportRect().Size.X / 2;
            return (new Vector2(toRight ? strip.End.X + 10 : strip.Position.X - 10, strip.GetCenter().Y), toRight);
        }

        return null;
    }

    private void DrawPopup(RadioMessage m, (Vector2 Point, bool ToRight) anchor)
    {
        Color color = m.Speaker == Speaker.Controller ? ControllerColor : PilotColor;
        Vector2 text = _font.GetMultilineStringSize(m.Text, HorizontalAlignment.Left, MaxTextWidth, FontSize);
        var size = new Vector2(Math.Min(text.X, MaxTextWidth), text.Y) + new Vector2(Pad * 2, Pad * 2);
        var pos = new Vector2(anchor.ToRight ? anchor.Point.X : anchor.Point.X - size.X, anchor.Point.Y - size.Y / 2);

        Vector2 screen = GetViewportRect().Size;
        pos = new Vector2(Math.Clamp(pos.X, 4, screen.X - size.X - 4), Math.Clamp(pos.Y, Hud.BarHeight + 4, screen.Y - size.Y - 4));

        var rect = new Rect2(pos, size);
        DrawStyleBox(UiButton.Box(Background, color with { A = 0.8f }, 6), rect);
        DrawMultilineString(_font, pos + new Vector2(Pad, Pad + FontSize), m.Text, HorizontalAlignment.Left, MaxTextWidth, FontSize, modulate: color);
    }
}
