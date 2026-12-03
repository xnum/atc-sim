using System;
using System.Linq;
using AtcSim.Sim;
using Godot;

namespace AtcSim.Game;

/// <summary>無線電紀錄，淡淡地畫在左下角，給漏看對話框時回頭查。主要的顯示是飛機旁的 <see cref="RadioPopups"/>。
/// 只是輔助：狀態以面板與標籤動畫為準，靜音不看字幕也能玩。</summary>
public partial class RadioSubtitles : Node2D
{
    private const double ShowSeconds = 12;
    private const int MaxLines = 5;

    /// <summary>字幕占用畫面下緣的高度（滿五行時），左側的進度條架不要畫進來。</summary>
    public const float Height = 20 + MaxLines * 20 + 8;

    private static readonly Color ControllerColor = new("9fc3e6");
    private static readonly Color PilotColor = new("c4f0c9");

    private readonly Font _font = Fonts.Mono;

    public World World { get; init; } = null!;

    public override void _Process(double delta) => QueueRedraw();

    public override void _Draw()
    {
        var recent = World.Radio
            .Where(m => World.TimeSeconds - m.Tick * World.TickSeconds < ShowSeconds)
            .TakeLast(MaxLines)
            .ToList();

        float y = GetViewportRect().Size.Y - 20 - (recent.Count - 1) * 20;
        foreach (var m in recent)
        {
            double age = World.TimeSeconds - m.Tick * World.TickSeconds;
            float alpha = (float)Math.Clamp((ShowSeconds - age) / 3, 0, 1);
            bool atc = m.Speaker == Speaker.Controller;
            string text = atc ? m.Text : "    " + m.Text;
            DrawString(_font, new Vector2(16, y), text, fontSize: 13, modulate: (atc ? ControllerColor : PilotColor) with { A = alpha * 0.55f });
            y += 20;
        }
    }
}
