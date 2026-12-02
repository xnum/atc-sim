using System;
using AtcSim.Sim;
using Godot;

namespace AtcSim.Game;

/// <summary>
/// 指令欄位的複誦動畫，雷達標籤和進度條共用，同一種狀態在哪裡看起來都一樣。
/// 框起來的淡色字 = 說了、還沒複誦；實心 = 飛行員複誦的值（可能和說的不同，看起來就是跳了一下）。
/// Unable 抖動變紅、Say again 淡出，之後退回上一個已確認的值。
/// </summary>
public static class ClearanceText
{
    private static readonly Color UnableColor = new("ff5a5a");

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

    /// <summary>畫出欄位目前該顯示的樣子，回傳寬度；沒有東西可顯示回傳 0。</summary>
    public static float Draw<T>(CanvasItem canvas, Font font, int fontSize, double nowSeconds, Vector2 at, Clearance<T> c, Func<T, string> format, Color color)
        where T : notnull
    {
        double age = nowSeconds - c.PhaseTick * World.TickSeconds;
        switch (c.Phase)
        {
            case ClearancePhase.Sent:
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
