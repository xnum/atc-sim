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
