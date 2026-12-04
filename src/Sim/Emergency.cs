namespace AtcSim.Sim;

/// <summary>
/// 緊急狀況的原因。第一版只有不影響飛機性能的：飛行員照常飛，只是要優先落地。
/// 發動機失效、艙壓失效這類會改變性能的之後再做。
/// 前三種由亂數抽到；<see cref="Fuel"/> 是油量預算用完（MAYDAY FUEL），是管制員讓它等太久的結果。
/// </summary>
public enum EmergencyReason { SmokeInCabin, Medical, FuelLeak, Fuel }

/// <summary>飛機已宣告緊急（MAYDAY，應答機 7700），從 <paramref name="DeclaredTick"/> 起。落地或離開前不會解除。</summary>
public sealed record Emergency(EmergencyReason Reason, long DeclaredTick);
