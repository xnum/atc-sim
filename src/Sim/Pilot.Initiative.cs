using AtcSim.Sim.Data;

namespace AtcSim.Sim;

/// <summary>
/// 飛行員自己的判斷與主動發話：報到、要求、提醒、緊急通報，看進場穩不穩定、要不要自己重飛，條件式進跑道。
/// 不抽亂數。管制員指令的排隊、複誦、執行在 Pilot.cs。
/// </summary>
public sealed partial class Pilot
{
    private bool _gateChecked;
    private readonly HashSet<PilotRequest> _requested = new();
    private readonly Queue<string> _announcements = new();
    private long? _holdingSinceTick;
    private long? _waitingSinceTick;

    /// <summary>飛行員主動發話的狀況。每種狀況講過一次就不再講，直到狀況重來（重飛、新的進場許可、離開等待航線）。</summary>
    private enum PilotRequest { ReadyForDeparture, StillWaiting, FurtherInstructions, Lower, ThroughLocalizer, Established, LandingClearance, ShortFinal, HoldTooLong, UnableApproach }

    // 主動發話的門檻（暫定）。
    /// <summary>報到後這麼久沒人回，再叫一次（真實的飛行員大約等半分鐘到一分鐘）。</summary>
    public const double CheckInRecallSec = 60;
    private const double StillWaitingSec = 240;
    private const double HoldTooLongSec = 480;
    private const double FurtherInstructionsNm = 3;
    private const double LandingClearanceRequestNm = 4;
    /// <summary>短五邊 2 海浬：到決斷點還有半分鐘左右，聽到後補落地許可、複誦都來得及。</summary>
    private const double ShortFinalReportNm = 2;
    private const double TooHighAboveGlidepathFt = 1500;
    private const double TooHighMaxNm = 20;

    /// <summary>直飛四邊點至少要少飛這麼多才開口要（暫定）。ZKES 只有 HOLMA1A 的三邊夠長（約 3.5 海浬），MIRRA1A、TALON1A 不到 2。</summary>
    public const double ShortcutMinSavingNm = 3;

    /// <summary>
    /// 條件式進跑道：複誦後在等待點看著那架到場機。它落地（開始落地滑跑）或已經離開跑道，就自己進跑道等待；
    /// 它不再是五邊上要落地的飛機（重飛、被叫去別的航向、交接走了），條件不會成立，就留在等待點並說出來，
    /// 管制員要重新給指令。
    /// </summary>
    private void LineUpBehindTraffic(long tick, PilotEnvironment env)
    {
        if (Ground is not { ReadBack: GroundClearance.LineUpBehind, Phase: ClearancePhase.Executing }
            || _aircraft is not { Phase: FlightPhase.Holding, DepartureRunway: { } dep })
        {
            return;
        }

        var traffic = env.Find?.Invoke(_lineUpTraffic!);
        if (traffic is null || traffic.Phase == FlightPhase.Rollout)
        {
            if (!env.ThresholdOccupied(dep, _aircraft))
            {
                _aircraft.LineUp();
            }
        }
        else if (!SpecialCommands.IsLandingTraffic(traffic, dep))
        {
            Ground = null;
            Announce(env, tick, $"Holding position, {traffic.SpokenCallsign} is not landing, {_aircraft.SpokenCallsign}");
        }
    }

    /// <summary>
    /// 飛行員自己的通報（重飛、看到跑道上有飛機不進去）：動作已經做了，話要等頻率空出來才講。
    /// 比管制員排隊的指令先講（World 在管制員開口前先呼叫一次）。
    /// </summary>
    internal void SayAnnouncements(long tick, PilotEnvironment env)
    {
        while (_announcements.Count > 0 && env.FrequencyFree(tick))
        {
            Say(env, tick, _announcements.Dequeue());
        }
    }

    /// <summary>宣告緊急：和重飛通報一樣是飛行員自己的通報，不等頻率安靜，比管制員排隊的指令先講。</summary>
    internal void DeclareEmergency(EmergencyReason reason, string runway, long tick, PilotEnvironment env)
    {
        _aircraft.Emergency = new Emergency(reason, tick);
        Announce(env, tick, Phraseology.Mayday(_aircraft, reason, runway));
        env.Event(new SimEvent(tick, SimEventKind.Emergency, _aircraft.Callsign, Detail: reason.ToString()));
    }

    /// <summary>喊 MINIMUM FUEL：和 MAYDAY 一樣頻率一空就講，管制員要盡早知道。</summary>
    internal void DeclareMinimumFuel(long tick, PilotEnvironment env)
    {
        _aircraft.MinimumFuel = true;
        Announce(env, tick, Phraseology.MinimumFuel(_aircraft));
        env.Event(new SimEvent(tick, SimEventKind.MinimumFuel, _aircraft.Callsign));
    }

    private void Announce(PilotEnvironment env, long tick, string text)
    {
        _announcements.Enqueue(text);
        SayAnnouncements(tick, env);
    }

    /// <summary>
    /// 飛行員覺得該有指令卻沒有時主動開口，給管制員補救的機會。只是提醒，不扣分；不抽亂數。
    /// 自己還有通話沒回完、或這一步已經開過口時先不講，等下一步。
    /// </summary>
    private void MakeRequests(long tick, PilotEnvironment env)
    {
        var a = _aircraft;
        if (a.HandedOff || _pending.Count > 0 || _announcements.Count > 0 || LastTransmissionTick == tick)
        {
            return;
        }

        if (a.IsDeparture)
        {
            // 沒聽到的起飛許可不算：飛行員還在等。
            bool waiting = a.Phase == FlightPhase.Holding && Ground is not { Phase: ClearancePhase.ReadBack or ClearancePhase.Executing };
            if (!waiting || a.DepartureRunway is not { } dep)
            {
                return;
            }

            if (!env.RoutineCallAllowed(tick))
            {
                return;
            }

            if (Once(PilotRequest.ReadyForDeparture))
            {
                Say(env, tick, Phraseology.ReadyForDeparture(a, dep.Id));
                _waitingSinceTick = tick; // 從喊了 ready 起算：被擋很久才喊的，不會緊接著又喊還在等
            }
            else if ((tick - _waitingSinceTick!.Value) * World.TickSeconds >= StillWaitingSec && Once(PilotRequest.StillWaiting))
            {
                Say(env, tick, Phraseology.StillReadyForDeparture(a, dep.Id));
            }

            return;
        }

        if (a.Phase != FlightPhase.Airborne)
        {
            return;
        }

        // 從區管交過來，先報到；報了沒人回，過一陣子再叫。不急，等頻率安靜。還沒報到前不提別的要求。
        if (CheckIn == CheckInState.Due || (CheckIn == CheckInState.Unanswered && (tick - _checkInTick) * World.TickSeconds >= CheckInRecallSec))
        {
            if (env.RoutineCallAllowed(tick))
            {
                Say(env, tick, Phraseology.CheckIn(a, env.Facility, env.Weather?.Atis(tick * World.TickSeconds).Letter));
                _checkIn = CheckInState.Unanswered;
                _checkInTick = tick;
                return;
            }

            if (CheckIn == CheckInState.Due)
            {
                return;
            }
        }

        if (a.IsHolding)
        {
            _holdingSinceTick ??= tick;
            if ((tick - _holdingSinceTick.Value) * World.TickSeconds >= HoldTooLongSec && env.RoutineCallAllowed(tick) && Once(PilotRequest.HoldTooLong))
            {
                Say(env, tick, Phraseology.HowLongToHold(a));
            }

            return;
        }

        _holdingSinceTick = null;
        _requested.Remove(PilotRequest.HoldTooLong);

        // 管制員給過任何橫向指令（航向、直飛、等待、轉圈、恢復程序），就是管制員在安排它的路線，不再自己要。
        if (Lateral is not null)
        {
            a.PlannedDirectRequest = false;
        }

        if (a.PlannedDirectRequest && CheckIn == CheckInState.InContact && env.RoutineCallAllowed(tick) && Shortcut(env) is { } shortcut)
        {
            a.PlannedDirectRequest = false;
            Say(env, tick, Phraseology.RequestDirect(a, shortcut));
            return;
        }

        // 程序快飛完了，還沒有下一步指令。
        if (a.ApproachRunway is null && a.NextFix is { } next && a.Route.Count > 0 && next == a.Route[^1]
            && Vec2.Distance(a.Position, next.Pos) <= FurtherInstructionsNm && Once(PilotRequest.FurtherInstructions))
        {
            Say(env, tick, Phraseology.RequestFurtherInstructions(a, next.Name));
            return;
        }

        if ((a.ApproachRunway ?? env.Runway(null)) is not { } rwy)
        {
            return;
        }

        double along = Ils.AlongTrackNm(rwy, a.Position);
        double cross = Ils.CrossTrackNm(rwy, a.Position);

        if (a.LocalizerCaptured)
        {
            // 截獲時報一聲，管制員不用盯著標籤猜它到底接上了沒。
            if (Once(PilotRequest.Established))
            {
                Say(env, tick, Phraseology.EstablishedLocalizer(a, rwy.Id));
                return;
            }

            // 心算到 3 海浬：就算管制員給最低的高度也太高或太快，先講，讓管制員帶出去重來，不要默默飛到檢查點才重飛。
            // 最低高度是面板上能給的最低高度；在下滑道上方、又低於它的飛機（重飛後之類）就從現在高度算。
            if (along > Ils.StabilizationGateNm && !_requested.Contains(PilotRequest.UnableApproach)
                && a.PredictUnstableAtGate(Math.Min(ClearanceGrid.MinAltitudeFt, a.AltitudeFt)) is { } why && Once(PilotRequest.UnableApproach))
            {
                Say(env, tick, Phraseology.UnableApproach(a, why));
                return;
            }

            // 給低一點就來得及，但許可高度會讓它停在下滑道上方：要求下降。急的，不等頻率安靜。
            if (!a.GlideslopeCaptured && !_requested.Contains(PilotRequest.UnableApproach) && !_requested.Contains(PilotRequest.Lower)
                && a.PredictUnstableAtGate(a.ClearedAltitudeFt) == "too high" && Once(PilotRequest.Lower))
            {
                Say(env, tick, Phraseology.RequestLower(a));
                return;
            }

            // 對準了、快到了，還沒有落地許可（沒聽到的不算）。
            if (along <= LandingClearanceRequestNm && along > Ils.DecisionDistanceNm
                && Landing is not { Phase: ClearancePhase.ReadBack or ClearancePhase.Executing }
                && Once(PilotRequest.LandingClearance))
            {
                Say(env, tick, Phraseology.FinalReport(a, Math.Ceiling(along), rwy.Id));
            }

            // 聽過 continue approach，跑道已經空了，到短五邊還沒等到落地許可：再報一次位置（2026-12-06，使用者「一個發呆就沒給到了」）。
            if (along <= ShortFinalReportNm && along > Ils.DecisionDistanceNm
                && Landing is { Phase: ClearancePhase.Executing } && !a.LandingCleared && !env.RunwayOccupied(rwy, a)
                && Once(PilotRequest.ShortFinal))
            {
                Say(env, tick, Phraseology.FinalReport(a, Math.Ceiling(along), rwy.Id));
            }

            if (a.GlideslopeCaptured)
            {
                return;
            }
        }

        // 照航向飛、沒有進場許可，正要穿過 localizer。
        if (a.ApproachRunway is null && a.AssignedHeadingDeg is { } hdg && along is > Ils.StabilizationGateNm and < Ils.MaxCaptureRangeNm)
        {
            double crossAhead = Ils.CrossTrackNm(rwy, a.Position.Move(a.HeadingDeg, 0.3));
            if (Math.Sign(crossAhead) != Math.Sign(cross) && Math.Abs(cross) <= 0.3 && Once(PilotRequest.ThroughLocalizer))
            {
                Say(env, tick, Phraseology.ThroughTheLocalizer(a, hdg));
                return;
            }
        }

        // 在延長線附近、離跑道不遠，卻還停在下滑道上方很高、也沒有在下降。
        if (along is > LandingClearanceRequestNm and <= TooHighMaxNm && Math.Abs(cross) <= 5
            && a.AltitudeFt > Ils.GlidepathFt(rwy, along) + TooHighAboveGlidepathFt
            && a.ClearedAltitudeFt >= a.AltitudeFt - 100
            && env.RoutineCallAllowed(tick)
            && Once(PilotRequest.Lower))
        {
            Say(env, tick, Phraseology.RequestLower(a));
        }
    }

    /// <summary>
    /// 排好的非例行通話（<see cref="Chatter"/>）：時間到了、在那一段、聯絡上了、頻率安靜、離上一次閒聊夠久才講。
    /// 比所有該講的要求、報告都晚：<see cref="Step"/> 在 <see cref="MakeRequests"/> 之後才叫它。
    /// </summary>
    private void SayChatter(long tick, PilotEnvironment env)
    {
        var a = _aircraft;
        if (a.PlannedChatter is not var (chatter, due) || tick < due
            || _pending.Count > 0 || _announcements.Count > 0 || LastTransmissionTick == tick || _call is not null
            || CheckIn != CheckInState.InContact
            || !Chatter.InPhase(chatter.Phase, a, a.ApproachRunway ?? a.DepartureRunway ?? env.Runway(null))
            || env.ChatterAllowed?.Invoke(tick) != true)
        {
            return;
        }

        a.PlannedChatter = null;
        Say(env, tick, Chatter.Fill(chatter.Say, a, env, tick));
        if (chatter.Answer is not null)
        {
            _call = (chatter, tick);
        }

        env.ChatterSaid?.Invoke(tick, a, chatter);
    }

    /// <summary>
    /// 管制員一直沒回，飛行員也就不等了；已經過了那一段（重飛了、許可進場了、起飛了）也不用回了。
    /// 管制員已經按了回應、只是還在等頻率，就不算超時；過了那一段，排著的回應也一起取消，免得講出一句過時的話。
    /// </summary>
    private void ForgetUnansweredCall(long tick, PilotEnvironment env)
    {
        if (_call is not { } call)
        {
            return;
        }

        var a = _aircraft;
        bool passed = a.HandedOff || !Chatter.InPhase(call.Event.Phase, a, a.ApproachRunway ?? a.DepartureRunway ?? env.Runway(null));
        if (passed || (!_ackQueued && (tick - call.Tick) * World.TickSeconds >= Chatter.AnswerWaitSec))
        {
            _call = null;
            _ackQueued &= CheckInUnanswered;
        }
    }

    /// <summary>這種狀況還沒講過就記下來並回 true。</summary>
    private bool Once(PilotRequest request) => _requested.Add(request);

    /// <summary>
    /// 照程序飛到最後一段（或已經接上進場路線）時，直飛進場路線的四邊點能少飛 <see cref="ShortcutMinSavingNm"/> 以上，就回傳那一點。
    /// 只看現在還沒飛的路線，不事先決定：中途被引導、許可進場都會改變剩下的路。
    /// </summary>
    private string? Shortcut(PilotEnvironment env)
    {
        var a = _aircraft;
        if (a.Procedure is not { } procedure || env.ApproachRoute?.Invoke(procedure) is not var (from, points) || points.Count < 2
            || a.NextFix is not { } next || a.IsOrbiting || a.LocalizerCaptured)
        {
            return null;
        }

        var target = points[^2];
        var ahead = a.Route.SkipWhile(p => p != next).ToList();
        if (ahead[^1].Name == from)
        {
            ahead.AddRange(points); // 還沒許可進場：照程序飛完會接上的那段
        }
        else if (!ahead.Any(p => p.Name == from || points.Any(q => q.Name == p.Name)))
        {
            return null;
        }

        int at = ahead.FindIndex(p => p.Name == target.Name);
        bool lastLeg = next.Name == from || points.Any(p => p.Name == next.Name);
        if (at <= 0 || !lastLeg)
        {
            return null; // 已經直飛它了；或還在程序前段，太高太遠，直飛下去會降不下來
        }

        double along = Vec2.Distance(a.Position, ahead[0].Pos);
        for (int i = 0; i < at; i++)
        {
            along += Vec2.Distance(ahead[i].Pos, ahead[i + 1].Pos);
        }

        return along - Vec2.Distance(a.Position, target.Pos) >= ShortcutMinSavingNm ? target.Name : null;
    }

    /// <summary>重飛或重新許可進場後，進場相關的提醒可以再講一次。</summary>
    private void ResetApproachRequests()
    {
        _requested.Remove(PilotRequest.Lower);
        _requested.Remove(PilotRequest.ThroughLocalizer);
        _requested.Remove(PilotRequest.Established);
        _requested.Remove(PilotRequest.LandingClearance);
        _requested.Remove(PilotRequest.ShortFinal);
        _requested.Remove(PilotRequest.UnableApproach);
    }

    /// <summary>
    /// 飛行員自己的判斷，不抽亂數：
    /// 截獲後不再飛指定航向、高度；五海浬內自己減速；1000 呎（約 3 海浬）不穩定就重飛；
    /// 決斷高度沒有落地許可、或跑道上有飛機就重飛。
    /// </summary>
    private void MonitorApproach(long tick, PilotEnvironment env)
    {
        var a = _aircraft;
        if (a.Phase == FlightPhase.Airborne && Ground is { Phase: ClearancePhase.Executing })
        {
            Ground = null; // 離地了，跑道許可不再需要顯示
        }

        // 轉完一圈：標籤退回轉之前的航向（照程序飛就是沒有）。
        if (Lateral is { Phase: ClearancePhase.Executing, ReadBack: OrbitClearance } && !a.IsOrbiting)
        {
            Lateral = Lateral.Previous;
        }

        // 飛過直飛（或恢復程序時接回）的那一點：接著照程序飛的，標籤改回「程序>下一點」；不在程序上的維持航向，標籤不再寫那一點。
        if (Lateral is { Phase: ClearancePhase.Executing, ReadBack: DirectClearance or OwnNavigationClearance } toFix
            && a.NextFix?.Name != (toFix.ReadBack is DirectClearance d ? d.Fix : ((OwnNavigationClearance)toFix.ReadBack).Fix))
        {
            Lateral = null;
        }

        if (a.Phase != FlightPhase.Airborne || a.ApproachRunway is not { } rwy || !a.LocalizerCaptured)
        {
            return;
        }

        // 截獲後畫面不再顯示已經不飛的航向、高度、速度（還在通話中的新指令除外）。
        if (Lateral is { Phase: ClearancePhase.Executing } && Lateral.ReadBack is HeadingClearance or DirectClearance or OwnNavigationClearance or HoldClearance or OrbitClearance)
        {
            Lateral = null;
        }

        if (a.GlideslopeCaptured && Altitude is { Phase: ClearancePhase.Executing })
        {
            Altitude = null;
        }

        // 照進場圖自己下降：你先前給的高度不再適用，標籤改顯示圖上的高度。
        if (a.DescendingOnChart && Altitude is { Phase: ClearancePhase.Executing } given && given.ReadBack > a.ClearedAltitudeFt)
        {
            Altitude = null;
        }

        if (a.AssignedSpeedKt is null && Speed is { Phase: ClearancePhase.Executing })
        {
            Speed = null;
        }

        double along = Ils.AlongTrackNm(rwy, a.Position);
        if (!_gateChecked && along <= Ils.StabilizationGateNm)
        {
            _gateChecked = true;
            string? unstable = !a.GlideslopeCaptured
                    ? a.AltitudeFt > Ils.GlidepathFt(rwy, along) ? "too high" : "not established"
                : Math.Abs(Ils.CrossTrackNm(rwy, a.Position)) > 0.25 ? "not established"
                : a.IasKt > a.Type.ApproachSpeedKt + 20 ? "too fast"
                : null;
            if (unstable is not null)
            {
                InitiateGoAround(rwy, tick, env, $"unstable approach, {unstable}");
                return;
            }
        }

        if (along <= Ils.DecisionDistanceNm)
        {
            if (Landing is not { Phase: ClearancePhase.ReadBack or ClearancePhase.Executing } || !a.LandingCleared)
            {
                InitiateGoAround(rwy, tick, env, "no landing clearance");
            }
            else if (env.RunwayOccupied(rwy, a))
            {
                InitiateGoAround(rwy, tick, env, "runway occupied");
            }
        }

        // 天氣之類的原因，在管制員造成的之後才看：同一刻兩種都成立時算管制員的。
        if (a.ApproachRunway is not null && a.PlannedGoAround is { } random && along <= RandomGoAround.TriggerNm(random))
        {
            a.PlannedGoAround = null;
            InitiateGoAround(rwy, tick, env, RandomGoAround.Phrase(random));
        }
    }

    private void InitiateGoAround(Runway rwy, long tick, PilotEnvironment env, string reason)
    {
        _aircraft.GoAround(rwy);
        ResetApproachRequests();
        ShowMissedApproach(rwy, tick, _nextId++);
        Announce(env, tick, $"Going around, {reason}, {_aircraft.SpokenCallsign}");
        env.Event(new SimEvent(tick, SimEventKind.GoAround, _aircraft.Callsign, Detail: reason));
    }

    /// <summary>重飛後欄位顯示飛行員實際在飛的值：跑道航向、重飛高度、重飛速度。</summary>
    private void ShowMissedApproach(Runway rwy, long tick, int id)
    {
        // 排隊還沒講出去的航向、高度、速度留著，頻率空出來照樣講（例如重飛後要給的航向）。
        // 排隊中的進場、落地許可作廢：這次進場已經結束，重飛後才聽到「cleared to land」是錯的。
        Lateral = KeepQueued(Lateral, Confirmed<LateralClearance>(new HeadingClearance(rwy.CourseDeg, null), tick, id));
        Altitude = KeepQueued(Altitude, Confirmed(_aircraft.AssignedAltitudeFt!.Value, tick, id));
        Speed = KeepQueued(Speed, Confirmed(new SpeedClearance(_aircraft.AssignedSpeedKt!.Value), tick, id));
        Approach = null;
        Landing = null;
    }
}
