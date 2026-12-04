namespace AtcSim.Sim;

/// <summary>
/// 不是管制員造成的重飛：遊戲沒模擬天氣，用亂數代替。不扣分，飛行員在無線電上說出原因。
/// 管制員造成的（沒落地許可、跑道上有飛機、不穩定進場）照舊扣分，同一刻兩種都成立時算管制員的。
/// </summary>
public enum RandomGoAroundReason { Windshear, RunwayNotInSight }

public static class RandomGoAround
{
    /// <summary>
    /// 每架到場機第一次進場重飛的機率（暫定）。真實約每 1000 次進場 1 次是天氣等非管制原因
    /// （全部原因約 1–3 次，EUROCONTROL EVAIR 的分類裡大約一半是隔離、跑道占用、不穩定進場這些遊戲已經模擬的）。
    /// 和緊急狀況一樣照真實比例放大 50 倍（2026-12-04 使用者選的），中等交通量每小時約 1 次。
    /// </summary>
    public const double Chance = 50.0 / 1000;

    /// <summary>無線電上說的原因，也是 <see cref="SimEvent.Detail"/>。</summary>
    public static string Phrase(RandomGoAroundReason reason) => reason switch
    {
        RandomGoAroundReason.Windshear => "windshear",
        _ => "runway not in sight",
    };

    /// <summary>離跑道頭多遠時重飛：風切在 500 呎左右的短五邊，看不到跑道在決斷點。</summary>
    public static double TriggerNm(RandomGoAroundReason reason) => reason switch
    {
        RandomGoAroundReason.Windshear => 1.5,
        _ => Ils.DecisionDistanceNm,
    };

    /// <summary>這次重飛不是管制員造成的（計分用）。</summary>
    public static bool IsRandom(string? detail) =>
        detail is not null && Enum.GetValues<RandomGoAroundReason>().Any(r => Phrase(r) == detail);
}
