using System;
using System.Collections.Generic;
using System.Linq;
using AtcSim.Sim;
using Godot;

namespace AtcSim.Game;

/// <summary>
/// 教學提示框（右側），並掌管教學時的時鐘：說明與要你下指令的步驟暫停，等待的步驟恢復原本的倍速。
/// 框只吃按鈕上的點擊，其餘穿透到地圖。要點的東西由雷達、進度條、面板、選單各自用 <see cref="Accent"/> 標出來。
/// </summary>
public partial class TutorialOverlay : Node2D
{
    /// <summary>教學標示色：要你看或點的東西。</summary>
    public static readonly Color Accent = new("f2c14e");

    private const float Width = 380;

    /// <summary>提示框上緣；右側的離場進度條架在教學時只用到這裡為止。</summary>
    public const float Top = Hud.BarHeight + 150;
    private const float Pad = 18;
    private const int FontSize = 15;

    private static readonly Color Text = new("d6e2ee");
    private static readonly Color Dim = new("8aa1b8");
    private static readonly Color Bad = new("ff7a6b");
    private static readonly Color Good = new("8fe39a");

    private readonly Font _font = Fonts.Sans;
    private readonly List<(UiButton Button, Action OnClick)> _buttons = new();
    private int _lastStep = -1;
    private TutorialState _lastState = TutorialState.Running;
    private double _resumeScale = 1;

    public TutorialRun Run { get; init; } = null!;
    public GameClock Clock { get; init; } = null!;
    public int LessonNumber { get; init; }
    public Action? OnRestart { get; init; }
    public Action? OnNextLesson { get; init; }
    public Action? OnQuit { get; init; }

    /// <summary>第一個按鈕的中心，給除錯用的注入點擊（--clicks 的 tut 目標）。</summary>
    public Vector2? FirstButtonCenter => _buttons.Count > 0 ? _buttons[0].Button.Rect.GetCenter() : null;

    /// <summary>0..1 的脈動，用真實時間：模擬暫停時標示也要會動。畫了脈動就要一直重畫。</summary>
    public static float Pulse
    {
        get
        {
            Redraw.Request();
            return 0.5f + 0.5f * Mathf.Sin(Time.GetTicksMsec() / 1000f * 5f);
        }
    }

    public override void _Process(double delta)
    {
        Run.Update();
        if (Run.StepIndex != _lastStep || Run.State != _lastState)
        {
            _lastStep = Run.StepIndex;
            _lastState = Run.State;
            if (Run.State != TutorialState.Running || Run.WantsPause)
            {
                if (Clock.Scale > 0)
                {
                    _resumeScale = Clock.Scale;
                }

                Clock.Scale = 0;
            }
            else if (Clock.Scale == 0)
            {
                Clock.Scale = _resumeScale;
            }
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click
            && _buttons.FirstOrDefault(b => b.Button.Rect.HasPoint(click.Position)) is { OnClick: { } act })
        {
            GetViewport().SetInputAsHandled();
            act();
        }
    }

    public override void _Draw()
    {
        Vector2 size = GetViewportRect().Size;
        float x = size.X - Width - 16;
        float textWidth = Width - Pad * 2;

        var (title, body, color) = Run.State switch
        {
            TutorialState.Completed => ("完成！", "飛機安全落地了。", Good),
            TutorialState.Failed => ("這次沒成功", Run.FailReason ?? "", Bad),
            _ => ($"第 {LessonNumber} 課　{Run.Lesson.Title}　{Run.StepIndex + 1} / {Run.Lesson.Steps.Count}", Run.Current?.Text ?? "", Text),
        };

        float bodyHeight = _font.GetMultilineStringSize(body, HorizontalAlignment.Left, textWidth, FontSize).Y;
        float hintHeight = Run.Hint is { } hint ? _font.GetMultilineStringSize(hint, HorizontalAlignment.Left, textWidth, FontSize).Y + 12 : 0;
        float height = Pad + 22 + 10 + bodyHeight + hintHeight + 16 + 34 + Pad;
        var rect = new Rect2(x, Top, Width, height);
        DrawStyleBox(UiButton.Box(new Color(0.03f, 0.06f, 0.1f, 0.95f), Accent with { A = 0.7f }, 10), rect);

        float y = rect.Position.Y + Pad + 14;
        DrawString(_font, new Vector2(x + Pad, y), title, fontSize: 14, modulate: Run.State == TutorialState.Running ? Accent : color);
        y += 18;
        DrawMultilineString(_font, new Vector2(x + Pad, y + FontSize), body, HorizontalAlignment.Left, textWidth, FontSize, modulate: color);
        y += bodyHeight + 12;
        if (Run.Hint is { } h)
        {
            DrawMultilineString(_font, new Vector2(x + Pad, y + FontSize), h, HorizontalAlignment.Left, textWidth, FontSize, modulate: Bad);
            y += hintHeight;
        }

        _buttons.Clear();
        float bx = x + Pad;
        float by = rect.End.Y - Pad - 34;
        void Button(string label, Action onClick, float width = 96)
        {
            _buttons.Add((new UiButton(new Rect2(bx, by, width, 34), label), onClick));
            bx += width + 8;
        }

        switch (Run.State)
        {
            case TutorialState.Completed:
                if (OnNextLesson is { } next)
                {
                    Button("下一課", next);
                }

                Button("回主畫面", () => OnQuit?.Invoke());
                break;
            case TutorialState.Failed:
                Button("重來", () => OnRestart?.Invoke());
                Button("回主畫面", () => OnQuit?.Invoke());
                break;
            case TutorialState.Running when Run.Current is InfoStep:
                Button("下一步", Run.Next);
                break;
            case TutorialState.Running when Run.Current is ActionStep:
                Button("幫我做", Run.DoItForMe);
                DrawString(_font, new Vector2(bx + 4, by + 22), "做對了會自動繼續", fontSize: 13, modulate: Dim);
                break;
            case TutorialState.Running:
                DrawString(_font, new Vector2(bx, by + 22), "時間在走，等它發生就會繼續", fontSize: 13, modulate: Dim);
                break;
        }

        foreach (var (button, _) in _buttons)
        {
            button.Draw(this, _font, 15);
        }
    }
}
