namespace AtcSim.Sim;

/// <summary>
/// 一架飛機的模擬狀態。座標是以機場為原點的平面，單位海浬：X 向東、Y 向北。
/// </summary>
public sealed class Aircraft
{
    /// <summary>標準轉率：兩分鐘轉 360°。真實飛機不會瞬間轉向，管制員必須提前下指令。</summary>
    public const double StandardTurnRateDegPerSec = 3.0;

    public Aircraft(string callsign, double x, double y, double headingDeg, double groundSpeedKt)
    {
        Callsign = callsign;
        X = x;
        Y = y;
        HeadingDeg = Heading.Normalize(headingDeg);
        AssignedHeadingDeg = HeadingDeg;
        GroundSpeedKt = groundSpeedKt;
    }

    public string Callsign { get; }
    public double X { get; private set; }
    public double Y { get; private set; }
    public double HeadingDeg { get; private set; }
    public double AssignedHeadingDeg { get; private set; }
    public double GroundSpeedKt { get; }

    internal void AssignHeading(double headingDeg) => AssignedHeadingDeg = Heading.Normalize(headingDeg);

    internal void Step(double dt)
    {
        double maxTurn = StandardTurnRateDegPerSec * dt;
        double turn = Math.Clamp(Heading.ShortestDelta(HeadingDeg, AssignedHeadingDeg), -maxTurn, maxTurn);
        HeadingDeg = Heading.Normalize(HeadingDeg + turn);

        double rad = HeadingDeg * Math.PI / 180.0;
        double distanceNm = GroundSpeedKt * dt / 3600.0;
        X += distanceNm * Math.Sin(rad);
        Y += distanceNm * Math.Cos(rad);
    }
}
