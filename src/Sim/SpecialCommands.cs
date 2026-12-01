namespace AtcSim.Sim;

/// <summary>右鍵選單上的特殊指令。順序固定，畫面照這個順序列出，讓位置形成肌肉記憶。</summary>
public enum SpecialCommand
{
    ClearedIlsApproach,
    ProceedDirect,
    Hold,
    ResumeOwnNavigation,
    ClearedToLand,
    GoAround,
    LineUpAndWait,
    ClearedForTakeoff,
    CancelTakeoffClearance,
}

public static class SpecialCommands
{
    public static IReadOnlyList<SpecialCommand> MenuOrder { get; } = Enum.GetValues<SpecialCommand>();

    /// <summary>
    /// 這個指令現在說不說得出口。只看流程（例如程序飛完就沒有程序可恢復），不做安全判斷。
    /// 尚未實作的指令一律停用。
    /// </summary>
    public static bool IsAvailable(Aircraft aircraft, SpecialCommand command) => command switch
    {
        SpecialCommand.ProceedDirect => true,
        SpecialCommand.ResumeOwnNavigation => aircraft.ResumeFix is not null && aircraft.IsOffProcedure,
        _ => false,
    };
}
