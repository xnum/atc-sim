using System;
using AtcSim.Sim;
using Godot;

namespace AtcSim.Game;

/// <summary>
/// 指令欄位的複誦動畫，雷達標籤和進度條共用，同一種狀態在哪裡看起來都一樣。
/// 框起來的藍字 = 排隊等頻率、還沒講出去；框起來的淡色字 = 說了、還沒複誦；實心 = 飛行員複誦的值（可能和說的不同，看起來就是跳了一下）。
/// Unable 抖動變紅、Say again 淡出，之後退回上一個已確認的值。
/// </summary>
public static class ClearanceText
{
    private static readonly Color UnableColor = new("ff5a5a");

    /// <summary>已截獲 localizer（對準延長線），進度條色條也用這個顏色。</summary>
    public static readonly Color LocalizerColor = new("f0c060");

    /// <summary>已截獲下滑道（完全建立），進度條色條也用這個顏色。</summary>
    public static readonly Color GlideslopeColor = new("8fe39a");

    /// <summary>排隊等頻率、還沒講出去：用管制員的藍色（和對話框裡管制員的話同色）。</summary>
    public static readonly Color QueuedColor = new("9fc3e6");

    private static readonly Color ChipText = new(0.04f, 0.08f, 0.12f);

    /// <summary>標籤、進度條上的速度：「S160」；說了守到 4 海浬就是「S160/4」。</summary>
    public static string Speed(SpeedClearance s) => s.UntilNm is { } n ? $"S{s.Kt:0}/{n:0}" : $"S{s.Kt:0}";

    public static float Draw(CanvasItem canvas, Font font, int fontSize, Vector2 at, string text, Color color, bool pending = false)
    {
        if (pending)
        {
            // 不用描邊挖空的空心字：細筆畫（尤其中文）會糊成一團。改成框起來的淡色字。
            // 框只包住字身（不含行距），雷達標籤一行只有 14px，不能碰到上下行。
            float width = font.GetStringSize(text, HorizontalAlignment.Left, -1, fontSize).X;
            canvas.DrawRect(new Rect2(at.X - 2, at.Y - fontSize * 0.9f - 2, width + 4, fontSize * 0.9f + 5), color, filled: false, width: 1);
            canvas.DrawString(font, at, text, fontSize: fontSize, modulate: color with { A = color.A * 0.55f });
        }
        else
        {
            canvas.DrawString(font, at, text, fontSize: fontSize, modulate: color);
        }

        return font.GetStringSize(text, HorizontalAlignment.Left, -1, fontSize).X;
    }

    /// <summary>
    /// ILS 欄位：複誦動畫照舊；複誦完之後依截獲階段換樣子，一眼看得出飛機吃到了沒——
    /// 淡色 ILS05 = 等截獲；金色 LOC05 = 對準延長線；綠底 ILS05 = 上了下滑道。
    /// 標籤本身是淡綠色，所以最後一段用反白小塊，不用綠字。
    /// </summary>
    public static float DrawApproach(CanvasItem canvas, Font font, int fontSize, double nowSeconds, Vector2 at, Clearance<string> c, Aircraft aircraft, Color color)
    {
        bool settled = c.Phase is ClearancePhase.ReadBack or ClearancePhase.Executing && nowSeconds - c.PhaseTick * World.TickSeconds >= 1;
        if (!settled)
        {
            return Draw(canvas, font, fontSize, nowSeconds, at, c, rwy => $"ILS{rwy}", color);
        }

        if (aircraft.GlideslopeCaptured)
        {
            string text = $"ILS{c.ReadBack}";
            float width = font.GetStringSize(text, HorizontalAlignment.Left, -1, fontSize).X;
            canvas.DrawRect(new Rect2(at.X - 2, at.Y - fontSize * 0.9f - 2, width + 4, fontSize * 0.9f + 5), GlideslopeColor);
            canvas.DrawString(font, at, text, fontSize: fontSize, modulate: ChipText);
            return width;
        }

        return aircraft.LocalizerCaptured
            ? Draw(canvas, font, fontSize, at, $"LOC{c.ReadBack}", LocalizerColor)
            : Draw(canvas, font, fontSize, at, $"ILS{c.ReadBack}", color with { A = color.A * 0.55f });
    }

    /// <summary>畫出欄位目前該顯示的樣子，回傳寬度；沒有東西可顯示回傳 0。</summary>
    public static float Draw<T>(CanvasItem canvas, Font font, int fontSize, double nowSeconds, Vector2 at, Clearance<T> c, Func<T, string> format, Color color)
        where T : notnull
    {
        double age = nowSeconds - c.PhaseTick * World.TickSeconds;
        switch (c.Phase)
        {
            case ClearancePhase.Queued:
                return Draw(canvas, font, fontSize, at, format(c.Commanded), QueuedColor, pending: true);
            case ClearancePhase.Sent or ClearancePhase.NoResponse: // 沒反應看起來就是一直等不到複誦
                return Draw(canvas, font, fontSize, at, format(c.Commanded), color, pending: true);
            case ClearancePhase.ReadBack or ClearancePhase.Executing:
                return Draw(canvas, font, fontSize, at, format(c.ReadBack), age < 1 ? Colors.White : color);
            case ClearancePhase.Unable when age < 2:
                return Draw(canvas, font, fontSize, at + new Vector2(3 * MathF.Sin((float)age * 40), 0), format(c.Commanded), UnableColor);
            case ClearancePhase.SayAgain when age < 1.5:
                return Draw(canvas, font, fontSize, at, format(c.Commanded), color with { A = (float)(1 - age / 1.5) }, pending: true);
            default:
                return c.Previous is { } p ? Draw(canvas, font, fontSize, nowSeconds, at, p, format, color) : 0;
        }
    }
}
