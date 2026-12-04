using System;
using System.Linq;
using AtcSim.Sim;
using Godot;

namespace AtcSim.Game;

/// <summary>
/// 下滑道剖面（右下角）：從側面看最後進場，橫軸是離跑道頭的距離，縱軸是高度。
/// 只畫延長線附近的到場機，空心 = 還沒截獲 localizer，實心 = 已截獲。
/// 只呈現位置，不判斷太高太低，判斷留給玩家。屬於「高度輔助」，關掉就不畫；教學時一律顯示。
/// </summary>
public partial class ProfileView : Node2D
{
    private const float Width = 440;
    public const float Height = 220;
    public const float Margin = 16;
    private const double MaxNm = 20;
    private const double MaxFt = 7000;

    /// <summary>離延長線多遠以內的飛機才畫：剖面只有一個維度，太遠的飛機畫上去會誤導。</summary>
    private const double MaxCrossTrackNm = 5;

    private static readonly Color Background = new(0.02f, 0.04f, 0.07f, 0.85f);
    private static readonly Color Frame = new("24405e");
    private static readonly Color Grid = new("16253a");
    private static readonly Color Axis = new("7d93ab");
    private static readonly Color Glidepath = new("51657d");
    private static readonly Color Target = new("8fe39a");
    private static readonly Color Label = new("c4f0c9");

    private readonly Font _font = Fonts.Mono;

    public World World { get; init; } = null!;
    public TutorialRun? Tutorial { get; init; }

    private PanelDrag? _drag;

    /// <summary>按住標題列可以拖走（<see cref="PanelDrag"/>）。框的其他地方照舊讓給底下的雷達（點飛機、平移）。</summary>
    private PanelDrag Drag => _drag ??= new PanelDrag("profile") { Enabled = Tutorial is null };

    private bool Shown => (AssistSettings.AltitudeAssist || Tutorial is not null) && World.ActiveRunway is not null;

    public override void _Process(double delta) => QueueRedraw();

    public override void _Input(InputEvent @event)
    {
        if (Drag.Track(@event))
        {
            GetViewport().SetInputAsHandled();
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (Shown && Drag.Press(@event))
        {
            GetViewport().SetInputAsHandled();
        }
    }

    public override void _Draw()
    {
        if (!Shown || World.ActiveRunway is not { } rwy)
        {
            return;
        }

        Vector2 size = GetViewportRect().Size;
        var home = new Rect2(size.X - Width - Margin, size.Y - Height - Margin, Width, Height);
        var box = new Rect2(home.Position + Drag.Begin(home, size, handleHeight: 28), home.Size);
        DrawStyleBox(UiButton.Box(Background, Frame, 8), box);
        DrawString(_font, box.Position + new Vector2(12, 18), $"下滑道剖面　跑道 {rwy.Id}", fontSize: 12, modulate: Axis);
        Drag.DrawGrip(this);

        // 繪圖區：跑道頭在右邊，飛機由左往右飛近。
        var plot = new Rect2(box.Position + new Vector2(44, 30), box.Size - new Vector2(44 + 16, 30 + 26));
        Vector2 At(double nm, double ft) => new(
            plot.End.X - (float)(nm / MaxNm) * plot.Size.X,
            plot.End.Y - (float)(Math.Clamp(ft, 0, MaxFt) / MaxFt) * plot.Size.Y);

        foreach (int ft in new[] { 3000, 6000 })
        {
            DrawLine(At(MaxNm, ft), At(0, ft), Grid, 1f);
            DrawString(_font, At(MaxNm, ft) + new Vector2(-34, 4), Hundreds(ft), fontSize: 11, modulate: Axis);
        }

        for (int nm = 5; nm <= 15; nm += 5)
        {
            DrawLine(At(nm, 0), At(nm, MaxFt), Grid, 1f);
            DrawString(_font, At(nm, 0) + new Vector2(-12, 16), $"{nm}nm", fontSize: 11, modulate: Axis);
        }

        DrawLine(At(MaxNm, 0), At(0, 0), Axis, 1f);
        DrawLine(At(0, 0), At(0, 120), Axis, 3f); // 跑道頭
        DrawLine(At(0, Ils.GlidepathFt(rwy, 0)), At(MaxNm, Ils.GlidepathFt(rwy, MaxNm)), Glidepath, 2f, true);

        string? focus = Tutorial?.Current?.Focus;
        foreach (var a in World.Aircraft.Where(a => a.Phase == FlightPhase.Airborne && !a.IsDeparture && !a.HandedOff))
        {
            double along = Ils.AlongTrackNm(rwy, a.Position);
            if (along < 0 || along > MaxNm || Math.Abs(Ils.CrossTrackNm(rwy, a.Position)) > MaxCrossTrackNm)
            {
                continue;
            }

            Vector2 p = At(along, a.AltitudeFt);
            if (a.LocalizerCaptured)
            {
                DrawCircle(p, 4f, Target);
            }
            else
            {
                DrawArc(p, 4f, 0, Mathf.Tau, 16, Target, 1.5f, true);
            }

            if (a.Callsign == focus)
            {
                DrawArc(p, 10f, 0, Mathf.Tau, 24, TutorialOverlay.Accent with { A = 0.4f + 0.6f * TutorialOverlay.Pulse }, 2f, true);
            }

            string text = $"{a.Callsign} {Hundreds(a.AltitudeFt)}";
            float x = Math.Min(p.X - 24, box.End.X - 8 - _font.GetStringSize(text, fontSize: 11).X); // 靠近跑道頭時別超出框
            DrawString(_font, new Vector2(x, p.Y - 10), text, fontSize: 11, modulate: Label);
        }
    }

    private static string Hundreds(double ft) => ((int)Math.Round(ft / 100)).ToString("000");
}
