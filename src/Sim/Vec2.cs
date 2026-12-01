namespace AtcSim.Sim;

/// <summary>平面座標，單位海浬：X 向東、Y 向北。</summary>
public readonly record struct Vec2(double X, double Y)
{
    public static Vec2 operator +(Vec2 a, Vec2 b) => new(a.X + b.X, a.Y + b.Y);
    public static Vec2 operator -(Vec2 a, Vec2 b) => new(a.X - b.X, a.Y - b.Y);
    public static Vec2 operator *(Vec2 a, double k) => new(a.X * k, a.Y * k);

    public double Length => Math.Sqrt(X * X + Y * Y);

    public static double Distance(Vec2 a, Vec2 b) => (a - b).Length;

    /// <summary>從這點看向 to 的方位，0 為北、順時針。</summary>
    public double BearingTo(Vec2 to) => Heading.Normalize(Math.Atan2(to.X - X, to.Y - Y) * 180.0 / Math.PI);

    /// <summary>沿方位 bearingDeg 移動 distanceNm 後的位置。</summary>
    public Vec2 Move(double bearingDeg, double distanceNm)
    {
        double rad = bearingDeg * Math.PI / 180.0;
        return new Vec2(X + distanceNm * Math.Sin(rad), Y + distanceNm * Math.Cos(rad));
    }
}
