using System;
using System.Linq;
using AtcSim.Sim;
using Godot;

namespace AtcSim.Game;

/// <summary>
/// 指令欄位的複誦動畫，雷達標籤和進度條共用，同一種狀態在哪裡看起來都一樣。
/// 空心 = 說了、還沒複誦；實心 = 飛行員複誦的值（可能和說的不同，看起來就是跳了一下）。
/// Unable 抖動變紅、Say again 淡出，之後退回上一個已確認的值。
/// </summary>
public static class ClearanceText
{
    private static readonly Color UnableColor = new("ff5a5a");
    private static readonly Color HollowFill = new("0a1422");

    public static float Draw(CanvasItem canvas, Font font, int fontSize, Vector2 at, string text, Color color, bool hollow = false)
    {
        if (hollow && text.Any(c => c >= '⺀'))
        {
            // 中文筆畫細，描邊再挖空會糊成一團（進度條上的「許可起飛」）：改成框起來的淡色字，一樣表示「說了、還沒複誦」。
            float ascent = font.GetAscent(fontSize);
            float width = font.GetStringSize(text, HorizontalAlignment.Left, -1, fontSize).X;
            canvas.DrawRect(new Rect2(at.X - 3, at.Y - ascent - 1, width + 6, ascent + font.GetDescent(fontSize) + 3), color, filled: false, width: 1);
            canvas.DrawString(font, at, text, fontSize: fontSize, modulate: color with { A = color.A * 0.55f });
        }
        else if (hollow)
        {
            canvas.DrawStringOutline(font, at, text, fontSize: fontSize, size: 2, modulate: color);
            canvas.DrawString(font, at, text, fontSize: fontSize, modulate: HollowFill);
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
                return Draw(canvas, font, fontSize, at, format(c.Commanded), color, hollow: true);
            case ClearancePhase.ReadBack or ClearancePhase.Executing:
                return Draw(canvas, font, fontSize, at, format(c.ReadBack), age < 1 ? Colors.White : color);
            case ClearancePhase.Unable when age < 2:
                return Draw(canvas, font, fontSize, at + new Vector2(3 * MathF.Sin((float)age * 40), 0), format(c.Commanded), UnableColor);
            case ClearancePhase.SayAgain when age < 1.5:
                return Draw(canvas, font, fontSize, at, format(c.Commanded), color with { A = (float)(1 - age / 1.5) }, hollow: true);
            default:
                return c.Previous is { } p ? Draw(canvas, font, fontSize, nowSeconds, at, p, format, color) : 0;
        }
    }
}
