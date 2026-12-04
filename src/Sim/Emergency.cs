namespace AtcSim.Sim;

/// <summary>
/// 緊急狀況的原因。第一版只有不影響飛機性能的：飛行員照常飛，只是要優先落地。
/// 發動機失效、艙壓失效這類會改變性能的之後再做。
/// </summary>
public enum EmergencyReason { SmokeInCabin, Medical, FuelLeak }

/// <summary>飛機已宣告緊急（MAYDAY，應答機 7700），從 <paramref name="DeclaredTick"/> 起。落地或離開前不會解除。</summary>
public sealed record Emergency(EmergencyReason Reason, long DeclaredTick);
