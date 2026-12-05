using System;
using AtcSim.Sim;
using Godot;

namespace AtcSim.Game;

/// <summary>
/// 正式遊戲裡第一次碰到某件事（MAYDAY、複誦錯、重型機……）時，畫面上方中間跳出兩三句說明並暫停，按「知道了」繼續。
/// 講什麼由 <see cref="TipWatcher"/> 決定；這裡只管時鐘與畫框。玩家用上方的「繼續」或倍速按鈕繼續，也當作看過了。
/// 只在模擬走著的時候找新的提示：說明視窗、設定頁開著（時鐘停著）時不跳出來，免得關掉它們時在提示框底下恢復時間。
/// </summary>
public partial class TipOverlay : Node2D
{
    private const float Width = 440;
    private const float Pad = 18;
    private const int FontSize = 15;

    private static readonly Color Text = new("d6e2ee");

    private readonly Font _font = Fonts.Sans;
    private TipText? _shown;
    private double _resumeScale = 1;
    private UiButton? _ok;

    public World World { get; init; } = null!;
    public GameClock Clock { get; init; } = null!;
    public TipWatcher Watcher { get; init; } = null!;

    /// <summary>講過一則就呼叫：寫回設定檔，下一局不再講。</summary>
    public Action<Tip>? OnSeen { get; init; }

    /// <summary>「知道了」按鈕的中心，給除錯用的注入點擊（--clicks 的 tip 目標）。</summary>
    public Vector2? ButtonCenter => _shown is null ? null : _ok?.Rect.GetCenter();

    public override void _Process(double delta)
    {
        if (_shown is null)
        {
            if (Clock.Scale > 0 && Watcher.Next(World) is { } tip)
            {
                _shown = tip;
                _resumeScale = Clock.Scale;
                Clock.Scale = 0;
                OnSeen?.Invoke(tip.Tip);
            }
        }
        else if (Clock.Scale > 0)
        {
            _shown = null;
        }

        QueueRedraw();
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (_shown is not null && _ok is { } ok
            && @event is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click && ok.Rect.HasPoint(click.Position))
        {
            GetViewport().SetInputAsHandled();
            _shown = null;
            Clock.Scale = _resumeScale;
        }
    }

    public override void _Draw()
    {
        if (_shown is not { } tip)
        {
            _ok = null;
            return;
        }

        Vector2 size = GetViewportRect().Size;
        float x = (size.X - Width) / 2;
        float textWidth = Width - Pad * 2;
        float bodyHeight = _font.GetMultilineStringSize(tip.Text, HorizontalAlignment.Left, textWidth, FontSize).Y;
        var rect = new Rect2(x, Hud.BarHeight + 60, Width, Pad + 22 + 10 + bodyHeight + 16 + 34 + Pad);
        DrawStyleBox(UiButton.Box(new Color(0.03f, 0.06f, 0.1f, 0.95f), TutorialOverlay.Accent with { A = 0.7f }, 10), rect);

        float y = rect.Position.Y + Pad + 14;
        DrawString(_font, new Vector2(x + Pad, y), $"第一次碰到：{tip.Title}", fontSize: 14, modulate: TutorialOverlay.Accent);
        y += 18;
        DrawMultilineString(_font, new Vector2(x + Pad, y + FontSize), tip.Text, HorizontalAlignment.Left, textWidth, FontSize, modulate: Text);

        var button = new UiButton(new Rect2(x + Pad, rect.End.Y - Pad - 34, 96, 34), "知道了");
        button.Draw(this, _font, 15);
        _ok = button;
    }
}
