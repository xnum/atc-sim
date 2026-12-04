using Godot;

namespace AtcSim.Game;

/// <summary>自己畫的按鈕。整個介面都是自己畫的，按鈕也一樣，外觀才一致。</summary>
public readonly record struct UiButton(Rect2 Rect, string Label, bool Active = false)
{
    private static readonly StyleBoxFlat Normal = Box(new Color(0.07f, 0.12f, 0.18f, 0.92f), new Color("3a536e"));
    private static readonly StyleBoxFlat Selected = Box(new Color(0.16f, 0.3f, 0.42f, 0.95f), new Color("8fd0ff"));

    public void Draw(CanvasItem canvas, Font font, int fontSize = 14)
    {
        canvas.DrawStyleBox(Active ? Selected : Normal, Rect);
        Vector2 size = font.GetStringSize(Label, HorizontalAlignment.Left, -1, fontSize);
        Vector2 at = Rect.Position + new Vector2((Rect.Size.X - size.X) / 2, (Rect.Size.Y + fontSize * 0.75f) / 2);
        canvas.DrawString(font, at, Label, fontSize: fontSize, modulate: Active ? Colors.White : new Color("b8cbe0"));
    }

    public static StyleBoxFlat Box(Color bg, Color border, int radius = 6) => new()
    {
        BgColor = bg,
        BorderColor = border,
        CornerRadiusTopLeft = radius, CornerRadiusTopRight = radius, CornerRadiusBottomLeft = radius, CornerRadiusBottomRight = radius,
        BorderWidthTop = 1, BorderWidthBottom = 1, BorderWidthLeft = 1, BorderWidthRight = 1,
    };
}

/// <summary>
/// 緊急機（應答機 7700）的標記：紅底白字的「7700」。實心底色和 STCA 的閃紅字分得開，也不會閃。
/// 喊過 MINIMUM FUEL 的是紅框紅字的「FUEL」：同一個紅色表示同一件事，空心表示還沒到緊急。
/// 雷達標籤和到場進度條共用，看起來一樣才認得出是同一件事。
/// </summary>
public static class EmergencyBadge
{
    public static readonly Color Fill = new("d42a2a");

    /// <summary>從 baseline 上的 at 開始畫，回傳占的寬度。</summary>
    public static float Draw(CanvasItem canvas, Font font, int fontSize, Vector2 at)
    {
        const string text = "7700";
        Vector2 size = font.GetStringSize(text, HorizontalAlignment.Left, -1, fontSize);
        var box = new Rect2(at + new Vector2(0, -fontSize + 1), new Vector2(size.X + 6, fontSize + 3));
        canvas.DrawRect(box, Fill);
        canvas.DrawString(font, at + new Vector2(3, 0), text, fontSize: fontSize, modulate: Colors.White);
        return box.Size.X;
    }

    /// <summary>MINIMUM FUEL 的空心「FUEL」，位置和大小同 <see cref="Draw"/>。</summary>
    public static float DrawMinimumFuel(CanvasItem canvas, Font font, int fontSize, Vector2 at)
    {
        const string text = "FUEL";
        Vector2 size = font.GetStringSize(text, HorizontalAlignment.Left, -1, fontSize);
        var box = new Rect2(at + new Vector2(0, -fontSize + 1), new Vector2(size.X + 6, fontSize + 3));
        canvas.DrawRect(box, Outline, filled: false, width: 1.5f);
        canvas.DrawString(font, at + new Vector2(3, 0), text, fontSize: fontSize, modulate: Outline);
        return box.Size.X;
    }

    private static readonly Color Outline = new("ff5a5a");

    /// <summary>緊急畫 7700，喊過 MINIMUM FUEL 畫 FUEL，都沒有就不畫、回傳 0。</summary>
    public static float DrawFor(CanvasItem canvas, Font font, int fontSize, Vector2 at, AtcSim.Sim.Aircraft aircraft) =>
        aircraft.Emergency is not null ? Draw(canvas, font, fontSize, at)
        : aircraft.MinimumFuel ? DrawMinimumFuel(canvas, font, fontSize, at)
        : 0;
}
