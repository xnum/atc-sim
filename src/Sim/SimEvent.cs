namespace AtcSim.Sim;

public enum SimEventKind
{
    /// <summary>落地並脫離跑道。</summary>
    Landed,

    /// <summary>離場飛機交給區管。</summary>
    Departed,

    /// <summary>重飛。Detail 是原因；管制員下令的重飛 Detail 為 null。</summary>
    GoAround,

    /// <summary>兩機失去隔離（水平 3 海浬、垂直 1000 呎）。每次進入失隔狀態記一次。</summary>
    LossOfSeparation,

    /// <summary>五邊上的尾流隔離不足。</summary>
    WakeViolation,

    /// <summary>到場飛機沒落地就飛出管制範圍。</summary>
    LeftAirspace,
}

/// <summary>模擬裡發生的事，給計分、統計與畫面用。</summary>
public sealed record SimEvent(long Tick, SimEventKind Kind, string Callsign, string? Other = null, string? Detail = null);
