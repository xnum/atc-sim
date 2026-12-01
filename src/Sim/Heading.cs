namespace AtcSim.Sim;

public static class Heading
{
    /// <summary>把角度正規化到 [0, 360)。</summary>
    public static double Normalize(double deg)
    {
        double r = deg % 360.0;
        return r < 0 ? r + 360.0 : r;
    }

    /// <summary>從 from 轉到 to 的最短角度，範圍 [-180, 180)；正值為右轉。</summary>
    public static double ShortestDelta(double from, double to) => Normalize(to - from + 180.0) - 180.0;
}
