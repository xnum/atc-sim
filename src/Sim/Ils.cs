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

    /// <summary>
    /// 五邊的「放行」線：下一架到場機還在這條線外，從等待點放行一架離場（許可起飛），它來得及在到場機到決斷點前離開跑道。
    /// 實測（2026-12-06，無頻率排隊）：最慢的 A333 離場從許可到離開跑道約 82 秒；到場機最近能放行的距離 AT76 3.0、
    /// B738 3.8（速度守 180 到 4 海浬時 3.9）、A333 3.7 海浬。多留約半海浬給頻率上排隊的幾秒。
    /// 同一天加了 A320、A21N、A339、A359、B789：最慢的 B789 只比 A333 多 2 秒，每種機型互相放行的測試都過，不用改。只畫位置，不判斷：
    /// 線外不保證前一架落地的已經滑出，也不管後面第二架。
    /// </summary>
    public const double ReleaseDistanceNm = 4.5;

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
