namespace AtcSim.Sim;

/// <summary>指令面板上能選的值。複誦錯誤也只會落在這些格子上，玩家才看得出「跳了一格」。</summary>
public static class ClearanceGrid
{
    public const double HeadingStepDeg = 5;
    public const double AltitudeStepFt = 1000;
    public const double MinAltitudeFt = 2000;
    public const double MaxAltitudeFt = 16000;
    public const double SpeedStepKt = 10;
    public const double MinSpeedKt = 120;
    public const double MaxSpeedKt = 300;
}

/// <summary>一個指令欄位走到哪一步。</summary>
public enum ClearancePhase
{
    /// <summary>管制員按了送出，頻率正忙，還沒講出去。飛行員還沒聽到。</summary>
    Queued,

    /// <summary>管制員說了，飛行員還沒複誦。</summary>
    Sent,

    /// <summary>飛行員已複誦（值可能和管制員說的不同），還在反應延遲中。</summary>
    ReadBack,

    /// <summary>飛行員已照複誦的值操作。</summary>
    Executing,

    /// <summary>飛行員回 Unable，這個欄位不執行。</summary>
    Unable,

    /// <summary>飛行員沒聽清楚，整句通話都不執行。</summary>
    SayAgain,

    /// <summary>
    /// 飛行員沒聽到，整句沒回也不執行。畫面和「說了還沒複誦」一樣，一直等不到複誦；管制員要自己發現、重講。
    /// </summary>
    NoResponse,
}

public abstract record LateralClearance;

public sealed record HeadingClearance(double HeadingDeg, TurnDirection? Turn) : LateralClearance;

public sealed record DirectClearance(string Fix) : LateralClearance;

public sealed record OwnNavigationClearance(string Fix) : LateralClearance;

/// <summary>管制員下令重飛。執行後側向欄位換成跑道航向。</summary>
public sealed record GoAroundClearance(string Runway) : LateralClearance;

/// <summary>在航點等待，右轉，入航航道 InboundDeg。</summary>
public sealed record HoldClearance(string Fix, double InboundDeg) : LateralClearance;

/// <summary>原地轉一圈。轉完後側向欄位退回轉之前的指令（航向，或沒有＝照程序飛）。</summary>
public sealed record OrbitClearance(TurnDirection Direction) : LateralClearance;

/// <summary>
/// 一個欄位（側向、高度或速度）目前的指令狀態，給畫面呈現複誦動畫用。
/// Commanded 是管制員說的值；ReadBack 是飛行員複誦的值，複誦前等於 Commanded。
/// Previous 是這句通話之前已確認的指令，Unable 或 Say again 後畫面退回顯示它。
/// </summary>
public sealed record Clearance<T>(T Commanded, T ReadBack, ClearancePhase Phase, long PhaseTick, Clearance<T>? Previous)
    where T : notnull
{
    internal int TransmissionId { get; init; }
}

/// <summary>
/// 塔台給到場飛機的落地許可。Cleared = false 是「continue approach」：跑道還沒淨空，
/// 告訴飛行員落地許可晚點給。不是落地許可，到決斷點還沒拿到一樣要重飛。
/// </summary>
public sealed record LandingClearance(string Runway, bool Cleared);

/// <summary>
/// 指定速度。UntilNm 是要守到五邊離跑道頭幾海浬（「reduce speed to 160 knots until 4 miles final」）；
/// null 是平常的做法：守到 5 海浬（<see cref="Ils.SpeedReductionNm"/>），這句不講出來。
/// </summary>
public sealed record SpeedClearance(double Kt, double? UntilNm = null);

/// <summary>塔台給離場飛機的跑道許可。</summary>
public enum GroundClearance { LineUpAndWait, Takeoff, CancelTakeoff, LineUpBehind }
