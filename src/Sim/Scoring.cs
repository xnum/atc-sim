namespace AtcSim.Sim;

/// <summary>
/// 計分。數值是暫定，待試玩調整。
/// 原則：把飛機安全送到是本分（加分小），出事扣很多；飛行員自己重飛代表管制失誤，扣得比管制員下令重飛多。
/// 天氣之類不是管制員造成的重飛（<see cref="RandomGoAround"/>）不扣分。
/// </summary>
public static class Scoring
{
    public static int Points(SimEvent e) => e.Kind switch
    {
        SimEventKind.Landed => 10,
        SimEventKind.Departed => 10,
        SimEventKind.GoAround => e.Detail is null ? -5 : RandomGoAround.IsRandom(e.Detail) ? 0 : -15,
        SimEventKind.LossOfSeparation => -50,
        SimEventKind.WakeViolation => -25,
        SimEventKind.LeftAirspace => -30,
        SimEventKind.Emergency when e.Detail == nameof(EmergencyReason.Fuel) => -30, // 等到油不夠，一定是讓它等太久了
        SimEventKind.EmergencyDelayed => -20, // 比插隊那架落地的 +10 多：讓別人插在緊急機前面整體是虧的
        _ => 0,
    };

    public static int Total(IEnumerable<SimEvent> events) => events.Sum(Points);
}
