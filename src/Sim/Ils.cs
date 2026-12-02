using AtcSim.Sim.Data;

namespace AtcSim.Sim;

/// <summary>
/// ILS 幾何：localizer（左右）與 glideslope（上下）。
/// 距離一律沿跑道延長線量，跑道頭之前為正。
/// </summary>
public static class Ils
{
    /// <summary>3° 下滑道，每海浬約 318 呎。</summary>
    public const double GlideslopeFtPerNm = 318;

    /// <summary>飛越跑道頭的高度。</summary>
    public const double ThresholdCrossingFt = 50;

    /// <summary>localizer 半寬：偏離角度在這之內才收得到訊號、才會截獲。</summary>
    public const double LocalizerHalfWidthDeg = 2.5;

    /// <summary>localizer 的可用範圍。</summary>
    public const double MaxCaptureRangeNm = 25;

    /// <summary>決斷高度（約 200 呎）對應的距離：到這裡還沒有落地許可就重飛。</summary>
    public const double DecisionDistanceNm = 0.6;

    /// <summary>穩定進場檢查點（約 1000 呎）。</summary>
    public const double StabilizationGateNm = 3.0;

    /// <summary>飛行員在這個距離取消管制員指定的速度，自己減到進場速度。</summary>
    public const double SpeedReductionNm = 5.0;

    /// <summary>沿延長線到跑道頭的距離，跑道頭之前為正，越過後為負。</summary>
    public static double AlongTrackNm(Runway rwy, Vec2 p)
    {
        var d = p - rwy.Threshold;
        double rad = rwy.CourseDeg * Math.PI / 180.0;
        return -(d.X * Math.Sin(rad) + d.Y * Math.Cos(rad));
    }

    /// <summary>偏離延長線的距離，以進場方向看，偏右為正。</summary>
    public static double CrossTrackNm(Runway rwy, Vec2 p)
    {
        var d = p - rwy.Threshold;
        double rad = rwy.CourseDeg * Math.PI / 180.0;
        return d.X * Math.Cos(rad) - d.Y * Math.Sin(rad);
    }

    /// <summary>從 localizer 天線（跑道另一端）看的偏離角度。</summary>
    public static double LocalizerDeviationDeg(Runway rwy, Vec2 p) =>
        Math.Atan2(CrossTrackNm(rwy, p), AlongTrackNm(rwy, p) + rwy.LengthNm) * 180.0 / Math.PI;

    /// <summary>在 localizer 截獲範圍內（跑道頭前 1–25 海浬、偏離角在半寬之內）。航向另外判斷。</summary>
    public static bool InCaptureSector(Runway rwy, Vec2 p)
    {
        double along = AlongTrackNm(rwy, p);
        return along > 1 && along < MaxCaptureRangeNm && Math.Abs(LocalizerDeviationDeg(rwy, p)) <= LocalizerHalfWidthDeg;
    }

    /// <summary>下滑道在這個距離的高度。</summary>
    public static double GlidepathFt(Runway rwy, double alongTrackNm) =>
        rwy.ElevationFt + ThresholdCrossingFt + alongTrackNm * GlideslopeFtPerNm;
}
