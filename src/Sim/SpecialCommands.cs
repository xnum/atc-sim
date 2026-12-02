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
    public static bool IsAvailable(World world, Aircraft aircraft, SpecialCommand command)
    {
        if (aircraft.HandedOff)
        {
            return false; // 已交給區管，不在頻道上
        }

        bool airborne = aircraft.Phase == FlightPhase.Airborne;
        // 跑道頭只能站一架：別人已經在進跑道或對正跑道等待，就不能再叫下一架進來。
        // 已經叫了、飛行員還沒動的也算（否則連點兩條進度條，兩架都會被叫進跑道）。
        bool thresholdFree = !world.Aircraft.Any(o => o != aircraft
            && (o.Phase is FlightPhase.LiningUp or FlightPhase.LinedUp
                || (o.Phase == FlightPhase.Holding
                    && (IsPending(o.Pilot.Ground, GroundClearance.LineUpAndWait) || IsPending(o.Pilot.Ground, GroundClearance.Takeoff)))));
        bool onGround = aircraft.Phase is FlightPhase.LiningUp or FlightPhase.LinedUp or FlightPhase.TakeoffRoll;
        bool onApproach = Active(aircraft.Pilot.Approach);
        return command switch
        {
            SpecialCommand.ClearedIlsApproach => airborne && !onApproach,
            SpecialCommand.ProceedDirect => airborne,
            SpecialCommand.Hold => airborne && !aircraft.LocalizerCaptured,
            SpecialCommand.ResumeOwnNavigation => airborne && aircraft.ResumeFix is not null && aircraft.IsOffProcedure,
            SpecialCommand.ClearedToLand => airborne && onApproach && !Active(aircraft.Pilot.Landing),
            SpecialCommand.GoAround => airborne && onApproach,
            SpecialCommand.LineUpAndWait => aircraft.Phase == FlightPhase.Holding && thresholdFree && !Active(aircraft.Pilot.Ground),
            SpecialCommand.ClearedForTakeoff => !aircraft.TakeoffCleared && !IsPending(aircraft.Pilot.Ground, GroundClearance.Takeoff)
                && (aircraft.Phase is FlightPhase.LiningUp or FlightPhase.LinedUp
                    || (aircraft.Phase == FlightPhase.Holding && thresholdFree)),
            SpecialCommand.CancelTakeoffClearance => onGround && (aircraft.TakeoffCleared || IsPending(aircraft.Pilot.Ground, GroundClearance.Takeoff)),
            _ => false,
        };
    }

    /// <summary>這個許可已經送出（含排隊等頻率）、飛行員還沒執行。</summary>
    private static bool IsPending(Clearance<GroundClearance>? c, GroundClearance value) =>
        c is { Phase: ClearancePhase.Queued or ClearancePhase.Sent or ClearancePhase.ReadBack } && c.Commanded == value;

    /// <summary>說了而且沒被拒絕（Unable、Say again 都算沒說成）。</summary>
    private static bool Active<T>(Clearance<T>? c)
        where T : notnull =>
        c is { Phase: not (ClearancePhase.Unable or ClearancePhase.SayAgain) };
}
