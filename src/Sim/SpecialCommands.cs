using AtcSim.Sim.Data;

namespace AtcSim.Sim;

/// <summary>右鍵選單上的特殊指令。順序固定，畫面照這個順序列出，讓位置形成肌肉記憶。</summary>
public enum SpecialCommand
{
    ClearedIlsApproach,
    ProceedDirect,
    Hold,
    ResumeOwnNavigation,
    ClearedToLand,
    ContinueApproach,
    GoAround,
    LineUpAndWait,
    ClearedForTakeoff,
    CancelTakeoffClearance,
    LineUpBehind,

    /// <summary>原地轉一圈（左或右）。放最後，前面的項目位置不變。</summary>
    Orbit,

    /// <summary>
    /// 回應飛行員：報到回 radar contact，報告回 roger，詢問照實回答，要求就是不批准（<see cref="Chatter"/>）。
    /// 指令面板什麼都不選、點中心飛機也是這個；離場機在等待點時面板打不開，只能從這裡回。
    /// </summary>
    Answer,
}

public static class SpecialCommands
{
    public static IReadOnlyList<SpecialCommand> MenuOrder { get; } = Enum.GetValues<SpecialCommand>();

    /// <summary>
    /// 這個指令現在說不說得出口。大多只看流程（例如程序飛完就沒有程序可恢復），不做安全判斷；
    /// 例外是許可落地：照 ICAO 做法，跑道淨空才給（見 <see cref="LandingBlocker"/>）。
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
                    && (IsPending(o.Pilot.Ground, GroundClearance.LineUpAndWait) || IsPending(o.Pilot.Ground, GroundClearance.Takeoff)
                        || o.Pilot.Ground is { Commanded: GroundClearance.LineUpBehind } && Active(o.Pilot.Ground)))));
        bool onGround = aircraft.Phase is FlightPhase.LiningUp or FlightPhase.LinedUp or FlightPhase.TakeoffRoll;
        bool onApproach = Active(aircraft.Pilot.Approach);
        return command switch
        {
            SpecialCommand.ClearedIlsApproach => airborne && !onApproach,
            SpecialCommand.ProceedDirect => airborne,
            SpecialCommand.Hold => airborne && !aircraft.LocalizerCaptured,
            SpecialCommand.ResumeOwnNavigation => airborne && aircraft.ResumeFix is not null && aircraft.IsOffProcedure,
            SpecialCommand.ClearedToLand => airborne && onApproach && !Cleared(aircraft.Pilot.Landing) && LandingBlocker(world, aircraft) is null,
            SpecialCommand.ContinueApproach => airborne && onApproach && !Active(aircraft.Pilot.Landing),
            SpecialCommand.GoAround => airborne && onApproach,
            // 條件式進跑道還在等的時候，可以改成馬上進跑道（不等那架了）。
            SpecialCommand.LineUpAndWait => aircraft.Phase == FlightPhase.Holding && thresholdFree
                && (!Active(aircraft.Pilot.Ground) || aircraft.Pilot.Ground!.Commanded == GroundClearance.LineUpBehind),
            SpecialCommand.LineUpBehind => aircraft.Phase == FlightPhase.Holding && thresholdFree && !Active(aircraft.Pilot.Ground)
                && LandingTraffic(world, aircraft) is not null,
            SpecialCommand.ClearedForTakeoff => !aircraft.TakeoffCleared && !IsPending(aircraft.Pilot.Ground, GroundClearance.Takeoff)
                && (aircraft.Phase is FlightPhase.LiningUp or FlightPhase.LinedUp
                    || (aircraft.Phase == FlightPhase.Holding && thresholdFree)),
            SpecialCommand.Orbit => airborne && !aircraft.LocalizerCaptured && !aircraft.IsHolding && !aircraft.IsOrbiting,
            SpecialCommand.CancelTakeoffClearance => onGround && (aircraft.TakeoffCleared || IsPending(aircraft.Pilot.Ground, GroundClearance.Takeoff)),
            SpecialCommand.Answer => aircraft.Pilot.AwaitingAnswer && !aircraft.Pilot.HasQueued,
            _ => false,
        };
    }

    /// <summary>
    /// 現在不能許可落地的原因（給選單顯示），可以許可時為 null。照 ICAO 做法，跑道淨空才給：
    /// 跑道上有飛機（落地滑跑、進跑道、起飛滑跑、剛離地還沒到 400 呎或跑道末端）、
    /// 已經叫進跑道或許可起飛的離場、或同一條跑道前面還有到場機沒落地，都不行。
    /// 這時可以先說「continue approach」，等跑道淨空再補落地許可。
    /// </summary>
    public static string? LandingBlocker(World world, Aircraft aircraft)
    {
        if ((aircraft.ApproachRunway ?? world.ActiveRunway) is not { } rwy)
        {
            return null;
        }

        double along = Ils.AlongTrackNm(rwy, aircraft.Position);
        foreach (var o in world.Aircraft)
        {
            if (o == aircraft || o.HandedOff)
            {
                continue;
            }

            if (o.OnRunway?.Id == rwy.Id)
            {
                return o.Phase switch
                {
                    FlightPhase.Rollout => $"{o.Callsign} 還在跑道上",
                    FlightPhase.LiningUp or FlightPhase.LinedUp => $"{o.Callsign} 在跑道上等待",
                    FlightPhase.TakeoffRoll => $"{o.Callsign} 正在起飛滑跑",
                    _ => $"{o.Callsign} 剛起飛，還沒離開跑道",
                };
            }

            if (o.Phase == FlightPhase.Holding && o.DepartureRunway?.Id == rwy.Id)
            {
                if (IsPending(o.Pilot.Ground, GroundClearance.Takeoff))
                {
                    return $"{o.Callsign} 已許可起飛";
                }

                if (IsPending(o.Pilot.Ground, GroundClearance.LineUpAndWait))
                {
                    return $"{o.Callsign} 已叫進跑道";
                }
            }

            // 前面的到場機：已許可進場（含剛說、還沒執行的，免得它進場許可還在頻率上排隊時被漏掉），
            // 而且真的在五邊上（已對準，或在截獲範圍內）。三邊、四邊上預位的，或許可了卻飛過跑道的不算。
            bool onApproach = o.ApproachRunway?.Id == rwy.Id
                || o.Pilot.Approach is { Commanded: var app, Phase: not (ClearancePhase.Unable or ClearancePhase.SayAgain) } && app == rwy.Id;
            bool onFinal = o.LocalizerCaptured || Ils.InCaptureSector(rwy, o.Position);
            if (o.Phase == FlightPhase.Airborne && onApproach && onFinal && Ils.AlongTrackNm(rwy, o.Position) < along)
            {
                return $"{o.Callsign} 在前面還沒落地";
            }
        }

        return null;
    }

    /// <summary>
    /// 條件式進跑道要等的那架：這條跑道五邊上最前面、已對準 localizer 的到場機（等待點上的飛行員看得到、認得出的那架）。
    /// 選單能不能按、送出時填哪一架、飛行員等到什麼時候，都用這個定義。
    /// </summary>
    public static Aircraft? LandingTraffic(World world, Aircraft departure) =>
        departure.DepartureRunway is not { } rwy ? null
            : world.Aircraft.Where(o => o != departure && IsLandingTraffic(o, rwy)).MinBy(o => Ils.AlongTrackNm(rwy, o.Position));

    /// <summary>還是五邊上要落在這條跑道的飛機：在空中、已許可這條跑道的進場而且對準了、還沒過跑道頭。</summary>
    public static bool IsLandingTraffic(Aircraft a, Runway rwy) =>
        !a.HandedOff && a.Phase == FlightPhase.Airborne && a.ApproachRunway?.Id == rwy.Id && a.LocalizerCaptured
        && Ils.AlongTrackNm(rwy, a.Position) > 0;

    /// <summary>這個許可已經送出（含排隊等頻率）、飛行員還沒執行。</summary>
    private static bool IsPending(Clearance<GroundClearance>? c, GroundClearance value) =>
        c is { Phase: ClearancePhase.Queued or ClearancePhase.Sent or ClearancePhase.ReadBack } && c.Commanded == value;

    /// <summary>落地許可（不是 continue approach）說了而且沒被拒絕。</summary>
    private static bool Cleared(Clearance<LandingClearance>? c) => Active(c) && c!.Commanded.Cleared;

    /// <summary>說了而且沒被拒絕（Unable、Say again、沒反應都算沒說成）。</summary>
    private static bool Active<T>(Clearance<T>? c)
        where T : notnull =>
        c is { Phase: not (ClearancePhase.Unable or ClearancePhase.SayAgain or ClearancePhase.NoResponse) };
}
