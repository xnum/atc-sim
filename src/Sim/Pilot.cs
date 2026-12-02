using AtcSim.Sim.Data;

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
}

public abstract record LateralClearance;

public sealed record HeadingClearance(double HeadingDeg, TurnDirection? Turn) : LateralClearance;

public sealed record DirectClearance(string Fix) : LateralClearance;

public sealed record OwnNavigationClearance(string Fix) : LateralClearance;

/// <summary>管制員下令重飛。執行後側向欄位換成跑道航向。</summary>
public sealed record GoAroundClearance(string Runway) : LateralClearance;

/// <summary>在航點等待，右轉，入航航道 InboundDeg。</summary>
public sealed record HoldClearance(string Fix, double InboundDeg) : LateralClearance;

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

/// <summary>塔台給離場飛機的跑道許可。</summary>
public enum GroundClearance { LineUpAndWait, Takeoff, CancelTakeoff }

public enum Speaker { Controller, Pilot }

public sealed record RadioMessage(long Tick, string Callsign, Speaker Speaker, string Text);

/// <summary>飛行員需要知道的外界資訊，由 World 提供。</summary>
internal sealed record PilotEnvironment(
    PilotModel Model,
    Random Rng,
    Func<string, Vec2?> FixPosition,
    Func<string?, Runway?> Runway,
    Func<Runway, Aircraft, bool> RunwayOccupied,
    Func<Runway, Aircraft, bool> ThresholdOccupied,
    Action<RadioMessage> Radio,
    Action<SimEvent> Event);

/// <summary>
/// 一架飛機的飛行員：收到通話，延遲後複誦，再延遲後操作自動駕駛。
/// 亂數只在收到通話時抽，由 World 依指令順序呼叫，所以同樣的種子加同樣的指令得到同樣的結果。
/// 同一欄位收到新指令會取代舊的，不論舊的是否已複誦或執行；這就是管制員糾正錯誤的方式。
/// </summary>
public sealed class Pilot
{
    private readonly Aircraft _aircraft;
    private readonly List<PendingTransmission> _pending = new();
    private int _nextId = 1;
    private bool _gateChecked;
    private readonly HashSet<PilotRequest> _requested = new();
    private long? _holdingSinceTick;
    private long? _waitingSinceTick;

    /// <summary>飛行員主動發話的狀況。每種狀況講過一次就不再講，直到狀況重來（重飛、新的進場許可、離開等待航線）。</summary>
    private enum PilotRequest { ReadyForDeparture, StillWaiting, FurtherInstructions, Lower, ThroughLocalizer, Established, LandingClearance, HoldTooLong }

    // 主動發話的門檻（暫定）。
    private const double StillWaitingSec = 240;
    private const double HoldTooLongSec = 480;
    private const double FurtherInstructionsNm = 3;
    private const double LandingClearanceRequestNm = 4;
    private const double TooHighAboveGlidepathFt = 1500;
    private const double TooHighMaxNm = 20;

    internal Pilot(Aircraft aircraft) => _aircraft = aircraft;

    public Clearance<LateralClearance>? Lateral { get; private set; }
    public Clearance<double>? Altitude { get; private set; }
    public Clearance<double>? Speed { get; private set; }

    /// <summary>許可進場的跑道。</summary>
    public Clearance<string>? Approach { get; private set; }

    /// <summary>許可落地的跑道。</summary>
    public Clearance<string>? Landing { get; private set; }

    /// <summary>離場飛機的跑道許可（進跑道等待、起飛、取消起飛）。離地後清除。</summary>
    public Clearance<GroundClearance>? Ground { get; private set; }

    /// <summary>飛行員最近一次開口的時間（步數），畫面用來做飛機脈衝。</summary>
    public long? LastTransmissionTick { get; private set; }

    internal void Receive(Command command, long tick, PilotEnvironment env)
    {
        var model = env.Model;
        var rng = env.Rng;
        string callsign = _aircraft.Callsign;
        int id = _nextId++;
        var t = new PendingTransmission(id)
        {
            ReadbackTick = tick + DelayTicks(model.ReadbackDelayMinSec, model.ReadbackDelayMaxSec, rng),
        };
        t.ExecuteTick = t.ReadbackTick + DelayTicks(model.ExecutionDelayMinSec, model.ExecutionDelayMaxSec, rng);
        t.SayAgain = rng.NextDouble() < model.SayAgainChance;

        LateralClearance? lateral = null;
        double? altitude = null;
        double? speed = null;
        string? approach = null;
        string? landing = null;
        GroundClearance? ground = null;
        switch (command)
        {
            case Transmit c:
                if (c.HeadingDeg is { } h)
                {
                    lateral = new HeadingClearance(Heading.Normalize(h), c.Turn);
                }

                altitude = c.AltitudeFt;
                speed = c.SpeedKt;
                break;
            case ProceedDirect c:
                lateral = new DirectClearance(c.Fix);
                t.FixPos = env.FixPosition(c.Fix)
                    ?? _aircraft.Route.FirstOrDefault(p => p.Name == c.Fix)?.Pos
                    ?? throw new InvalidOperationException($"Unknown fix {c.Fix}");
                break;
            case HoldAt c:
                t.FixPos = env.FixPosition(c.Fix)
                    ?? _aircraft.Route.FirstOrDefault(p => p.Name == c.Fix)?.Pos
                    ?? throw new InvalidOperationException($"Unknown fix {c.Fix}");
                // 入航航道取現在飛向航點的方向，對齊 5°；已經在航點上就用目前航向。
                double inbound = Vec2.Distance(_aircraft.Position, t.FixPos.Value) < 1
                    ? _aircraft.HeadingDeg
                    : _aircraft.Position.BearingTo(t.FixPos.Value);
                lateral = new HoldClearance(c.Fix, Heading.Normalize(Math.Round(inbound / 5) * 5));
                break;
            case ResumeOwnNavigation:
                lateral = new OwnNavigationClearance(_aircraft.ResumeFix?.Name
                    ?? throw new InvalidOperationException($"{callsign} has no procedure to resume"));
                break;
            case ClearedApproach c:
                approach = c.Runway;
                break;
            case ClearedToLand c:
                landing = c.Runway;
                break;
            case GoAround:
                lateral = new GoAroundClearance(_aircraft.ApproachRunway?.Id ?? Approach?.Commanded ?? env.Runway(null)!.Id);
                break;
            case LineUpAndWait:
                ground = GroundClearance.LineUpAndWait;
                break;
            case ClearedForTakeoff:
                ground = GroundClearance.Takeoff;
                break;
            case CancelTakeoff:
                ground = GroundClearance.CancelTakeoff;
                break;
        }

        env.Radio(new RadioMessage(tick, callsign, Speaker.Controller,
            Phraseology.Instruction(_aircraft, new(lateral, altitude, speed, approach, landing, ground))));

        if (lateral is not null)
        {
            Lateral = Supersede(Lateral, lateral, tick, id);
            t.Lateral = lateral;
        }

        if (altitude is { } alt)
        {
            Altitude = Supersede(Altitude, alt, tick, id);
            t.Altitude = alt;
            // 已在下滑道上，高度由下滑道決定：飛行員不會為了一個高度指令離開進場。要中斷就叫它重飛。
            t.AltitudeUnable = _aircraft.GlideslopeCaptured;
        }

        t.LocalizerCapturedWhenSaid = _aircraft.LocalizerCaptured;

        if (speed is { } spd)
        {
            Speed = Supersede(Speed, spd, tick, id);
            t.Speed = spd;
            double lowestAltitude = Math.Min(_aircraft.AltitudeFt, altitude ?? _aircraft.AltitudeFt);
            t.SpeedUnable = spd < _aircraft.Type.MinSpeedKt || spd > _aircraft.Type.MaxSpeedKt
                || (spd > Aircraft.SpeedLimitBelow10000Kt && lowestAltitude < 10000);
        }

        if (approach is not null)
        {
            Approach = Supersede(Approach, approach, tick, id);
            t.Approach = approach;
        }

        if (landing is not null)
        {
            Landing = Supersede(Landing, landing, tick, id);
            t.Landing = landing;
        }

        if (ground is { } g)
        {
            Ground = Supersede(Ground, g, tick, id);
            t.Ground = g;
        }

        if (!t.SayAgain && rng.NextDouble() < model.ReadbackErrorChance)
        {
            PlanReadbackError(t, rng);
        }

        _pending.Add(t);
    }

    /// <summary>處理到期的複誦與執行，再看進場狀況決定要不要自己重飛。在指令套用之後、飛機移動之前呼叫。</summary>
    internal void Step(long tick, PilotEnvironment env)
    {
        foreach (var t in _pending.ToList())
        {
            if (!t.ReadBackDone && t.ReadbackTick <= tick)
            {
                t.ReadBackDone = true;
                ReadBack(t, tick, env.Radio);
            }

            if (t.ReadBackDone && t.ExecuteTick <= tick)
            {
                Execute(t, tick, env);
                _pending.Remove(t);
            }
        }

        MonitorApproach(tick, env);
        MakeRequests(tick, env);
    }

    /// <summary>
    /// 飛行員覺得該有指令卻沒有時主動開口，給管制員補救的機會。只是提醒，不扣分；不抽亂數。
    /// 自己還有通話沒回完、或這一步已經開過口時先不講，等下一步。
    /// </summary>
    private void MakeRequests(long tick, PilotEnvironment env)
    {
        var a = _aircraft;
        if (a.HandedOff || _pending.Count > 0 || LastTransmissionTick == tick)
        {
            return;
        }

        if (a.IsDeparture)
        {
            bool waiting = a.Phase == FlightPhase.Holding && Ground is not { Phase: ClearancePhase.Sent or ClearancePhase.ReadBack or ClearancePhase.Executing };
            if (!waiting || a.DepartureRunway is not { } dep)
            {
                return;
            }

            _waitingSinceTick ??= tick;
            if (Once(PilotRequest.ReadyForDeparture))
            {
                Say(env.Radio, tick, Phraseology.ReadyForDeparture(a, dep.Id));
            }
            else if ((tick - _waitingSinceTick.Value) * World.TickSeconds >= StillWaitingSec && Once(PilotRequest.StillWaiting))
            {
                Say(env.Radio, tick, Phraseology.StillReadyForDeparture(a, dep.Id));
            }

            return;
        }

        if (a.Phase != FlightPhase.Airborne)
        {
            return;
        }

        if (a.IsHolding)
        {
            _holdingSinceTick ??= tick;
            if ((tick - _holdingSinceTick.Value) * World.TickSeconds >= HoldTooLongSec && Once(PilotRequest.HoldTooLong))
            {
                Say(env.Radio, tick, Phraseology.HowLongToHold(a));
            }

            return;
        }

        _holdingSinceTick = null;
        _requested.Remove(PilotRequest.HoldTooLong);

        // 程序快飛完了，還沒有下一步指令。
        if (a.ApproachRunway is null && a.NextFix is { } next && a.Route.Count > 0 && next == a.Route[^1]
            && Vec2.Distance(a.Position, next.Pos) <= FurtherInstructionsNm && Once(PilotRequest.FurtherInstructions))
        {
            Say(env.Radio, tick, Phraseology.RequestFurtherInstructions(a, next.Name));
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
                Say(env.Radio, tick, Phraseology.EstablishedLocalizer(a, rwy.Id));
                return;
            }

            // 對準了、快到了，還沒有落地許可。
            if (along <= LandingClearanceRequestNm && along > Ils.DecisionDistanceNm
                && Landing is not { Phase: ClearancePhase.Sent or ClearancePhase.ReadBack or ClearancePhase.Executing }
                && Once(PilotRequest.LandingClearance))
            {
                Say(env.Radio, tick, Phraseology.RequestLandingClearance(a, Math.Ceiling(along)));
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
                Say(env.Radio, tick, Phraseology.ThroughTheLocalizer(a, hdg));
                return;
            }
        }

        // 在延長線附近、離跑道不遠，卻還停在下滑道上方很高、也沒有在下降。
        if (along is > LandingClearanceRequestNm and <= TooHighMaxNm && Math.Abs(cross) <= 5
            && a.AltitudeFt > Ils.GlidepathFt(rwy, along) + TooHighAboveGlidepathFt
            && a.ClearedAltitudeFt >= a.AltitudeFt - 100
            && Once(PilotRequest.Lower))
        {
            Say(env.Radio, tick, Phraseology.RequestLower(a));
        }
    }

    /// <summary>這種狀況還沒講過就記下來並回 true。</summary>
    private bool Once(PilotRequest request) => _requested.Add(request);

    /// <summary>重飛或重新許可進場後，進場相關的提醒可以再講一次。</summary>
    private void ResetApproachRequests()
    {
        _requested.Remove(PilotRequest.Lower);
        _requested.Remove(PilotRequest.ThroughLocalizer);
        _requested.Remove(PilotRequest.Established);
        _requested.Remove(PilotRequest.LandingClearance);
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

        if (a.Phase != FlightPhase.Airborne || a.ApproachRunway is not { } rwy || !a.LocalizerCaptured)
        {
            return;
        }

        // 截獲後畫面不再顯示已經不飛的航向、高度、速度（還在通話中的新指令除外）。
        if (Lateral is { Phase: ClearancePhase.Executing } && Lateral.ReadBack is HeadingClearance or DirectClearance or OwnNavigationClearance or HoldClearance)
        {
            Lateral = null;
        }

        if (a.GlideslopeCaptured && Altitude is { Phase: ClearancePhase.Executing })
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
    }

    private void InitiateGoAround(Runway rwy, long tick, PilotEnvironment env, string reason)
    {
        _aircraft.GoAround(rwy);
        ResetApproachRequests();
        ShowMissedApproach(rwy, tick, _nextId++);
        Say(env.Radio, tick, $"Going around, {reason}, {_aircraft.SpokenCallsign}");
        env.Event(new SimEvent(tick, SimEventKind.GoAround, _aircraft.Callsign, Detail: reason));
    }

    /// <summary>重飛後欄位顯示飛行員實際在飛的值：跑道航向、重飛高度、重飛速度。</summary>
    private void ShowMissedApproach(Runway rwy, long tick, int id)
    {
        Lateral = Confirmed<LateralClearance>(new HeadingClearance(rwy.CourseDeg, null), tick, id);
        Altitude = Confirmed(_aircraft.AssignedAltitudeFt!.Value, tick, id);
        Speed = Confirmed(_aircraft.AssignedSpeedKt!.Value, tick, id);
        Approach = null;
        Landing = null;
    }

    private static Clearance<T> Confirmed<T>(T value, long tick, int id)
        where T : notnull =>
        new(value, value, ClearancePhase.Executing, tick, null) { TransmissionId = id };

    private void ReadBack(PendingTransmission t, long tick, Action<RadioMessage> radio)
    {
        bool ownsLateral = Lateral?.TransmissionId == t.Id;
        bool ownsAltitude = Altitude?.TransmissionId == t.Id;
        bool ownsSpeed = Speed?.TransmissionId == t.Id;
        bool ownsApproach = Approach?.TransmissionId == t.Id;
        bool ownsLanding = Landing?.TransmissionId == t.Id;
        bool ownsGround = Ground?.TransmissionId == t.Id;
        if (!ownsLateral && !ownsAltitude && !ownsSpeed && !ownsApproach && !ownsLanding && !ownsGround)
        {
            return; // 整句都被後來的通話取代，飛行員只回最新的那句。
        }

        if (t.SayAgain)
        {
            if (ownsLateral) Lateral = Lateral! with { Phase = ClearancePhase.SayAgain, PhaseTick = tick };
            if (ownsAltitude) Altitude = Altitude! with { Phase = ClearancePhase.SayAgain, PhaseTick = tick };
            if (ownsSpeed) Speed = Speed! with { Phase = ClearancePhase.SayAgain, PhaseTick = tick };
            if (ownsApproach) Approach = Approach! with { Phase = ClearancePhase.SayAgain, PhaseTick = tick };
            if (ownsLanding) Landing = Landing! with { Phase = ClearancePhase.SayAgain, PhaseTick = tick };
            if (ownsGround) Ground = Ground! with { Phase = ClearancePhase.SayAgain, PhaseTick = tick };
            Say(radio, tick, Phraseology.SayAgain(_aircraft));
            return;
        }

        LateralClearance? lateral = ownsLateral ? t.LateralReadBack ?? t.Lateral : null;
        double? altitude = ownsAltitude && !t.AltitudeUnable ? t.AltitudeReadBack ?? t.Altitude : null;
        double? unableAltitude = ownsAltitude && t.AltitudeUnable ? t.Altitude : null;
        double? speed = ownsSpeed && !t.SpeedUnable ? t.SpeedReadBack ?? t.Speed : null;
        double? unableSpeed = ownsSpeed && t.SpeedUnable ? t.Speed : null;

        if (ownsLateral) Lateral = Lateral! with { ReadBack = lateral!, Phase = ClearancePhase.ReadBack, PhaseTick = tick };
        if (ownsAltitude)
        {
            Altitude = t.AltitudeUnable
                ? Altitude! with { Phase = ClearancePhase.Unable, PhaseTick = tick }
                : Altitude! with { ReadBack = altitude!.Value, Phase = ClearancePhase.ReadBack, PhaseTick = tick };
        }
        if (ownsSpeed)
        {
            Speed = t.SpeedUnable
                ? Speed! with { Phase = ClearancePhase.Unable, PhaseTick = tick }
                : Speed! with { ReadBack = speed!.Value, Phase = ClearancePhase.ReadBack, PhaseTick = tick };
        }

        if (ownsApproach) Approach = Approach! with { Phase = ClearancePhase.ReadBack, PhaseTick = tick };
        if (ownsLanding) Landing = Landing! with { Phase = ClearancePhase.ReadBack, PhaseTick = tick };

        // 滑跑速度太快，停不下來：取消起飛許可回 Unable，繼續起飛。
        bool cannotStop = ownsGround && t.Ground == GroundClearance.CancelTakeoff
            && _aircraft.Phase == FlightPhase.TakeoffRoll && _aircraft.IasKt >= Aircraft.MaxRejectSpeedKt;
        if (ownsGround)
        {
            Ground = Ground! with { Phase = cannotStop ? ClearancePhase.Unable : ClearancePhase.ReadBack, PhaseTick = tick };
        }

        Say(radio, tick, cannotStop
            ? $"Unable to stop, continuing takeoff, {_aircraft.SpokenCallsign}"
            : Phraseology.Readback(_aircraft,
                new(lateral, altitude, speed, ownsApproach ? t.Approach : null, ownsLanding ? t.Landing : null, ownsGround ? t.Ground : null),
                unableSpeed, unableAltitude));
    }

    private void Execute(PendingTransmission t, long tick, PilotEnvironment env)
    {
        if (Approach is { TransmissionId: var pid, Phase: ClearancePhase.ReadBack } app && pid == t.Id
            && env.Runway(app.ReadBack) is { } approachRunway)
        {
            _aircraft.ClearForApproach(approachRunway);
            _gateChecked = false;
            ResetApproachRequests();
            Approach = app with { Phase = ClearancePhase.Executing, PhaseTick = tick };
        }

        if (Ground is { TransmissionId: var rid, Phase: ClearancePhase.ReadBack } gnd && rid == t.Id)
        {
            // 飛行員看得到跑道頭：已經有別架在進跑道或對正等待，就不會跟著滑進去。
            if (gnd.ReadBack is GroundClearance.LineUpAndWait or GroundClearance.Takeoff
                && _aircraft is { Phase: FlightPhase.Holding, DepartureRunway: { } dep }
                && env.ThresholdOccupied(dep, _aircraft))
            {
                Ground = gnd with { Phase = ClearancePhase.Unable, PhaseTick = tick };
                Say(env.Radio, tick, $"Unable, traffic lined up on the runway, {_aircraft.SpokenCallsign}");
                return;
            }

            switch (gnd.ReadBack)
            {
                case GroundClearance.LineUpAndWait:
                    _aircraft.LineUp();
                    break;
                case GroundClearance.Takeoff:
                    _aircraft.ClearForTakeoff();
                    break;
                case GroundClearance.CancelTakeoff:
                    _aircraft.CancelTakeoff();
                    break;
            }

            Ground = gnd with { Phase = ClearancePhase.Executing, PhaseTick = tick };
        }

        if (Landing is { TransmissionId: var gid, Phase: ClearancePhase.ReadBack } land && gid == t.Id)
        {
            _aircraft.ClearToLand();
            Landing = land with { Phase = ClearancePhase.Executing, PhaseTick = tick };
        }

        // 截獲 localizer 後才說的航向就是中斷進場。看的是說的當下，不是執行的當下：
        // 截獲前幾秒給的切入航向，複誦加執行要 3–7 秒，期間截獲了也不能算中斷。
        // 高度不會中斷進場：截獲 localizer 後給高度是常見的「下降 3000，維持到截獲下滑道」，
        // 截獲下滑道後給的高度飛行員回 Unable。
        bool ownsLateralNow = Lateral is { Phase: ClearancePhase.ReadBack } && Lateral.TransmissionId == t.Id;
        bool ownsAltitudeNow = Altitude is { Phase: ClearancePhase.ReadBack } && Altitude.TransmissionId == t.Id;
        if (ownsLateralNow && Lateral!.ReadBack is not GoAroundClearance && t.LocalizerCapturedWhenSaid)
        {
            bool wasOnGlideslope = _aircraft.GlideslopeCaptured;
            _aircraft.CancelApproach();
            Approach = null;
            Landing = null;
            if (wasOnGlideslope && !ownsAltitudeNow)
            {
                Altitude = Confirmed(_aircraft.AssignedAltitudeFt!.Value, tick, t.Id);
            }
        }

        if (Lateral is { TransmissionId: var lid, Phase: ClearancePhase.ReadBack } lat && lid == t.Id)
        {
            switch (lat.ReadBack)
            {
                case GoAroundClearance g:
                    var rwy = env.Runway(g.Runway)!;
                    _aircraft.GoAround(rwy);
                    ResetApproachRequests();
                    ShowMissedApproach(rwy, tick, t.Id);
                    env.Event(new SimEvent(tick, SimEventKind.GoAround, _aircraft.Callsign));
                    return;
                case HeadingClearance h:
                    _aircraft.AssignHeading(h.HeadingDeg, h.Turn);
                    break;
                case DirectClearance d:
                    _aircraft.ProceedDirect(d.Fix, t.FixPos!.Value);
                    break;
                case HoldClearance hold:
                    _aircraft.Hold(t.FixPos!.Value, hold.InboundDeg);
                    break;
                case OwnNavigationClearance:
                    _aircraft.ResumeOwnNavigation();
                    // 程序上的高度與速度限制取代先前指定的值。
                    if (Altitude?.TransmissionId < t.Id) Altitude = null;
                    if (Speed?.TransmissionId < t.Id) Speed = null;
                    break;
            }

            Lateral = lat with { Phase = ClearancePhase.Executing, PhaseTick = tick };
        }

        if (Altitude is { TransmissionId: var aid, Phase: ClearancePhase.ReadBack } a && aid == t.Id)
        {
            _aircraft.AssignAltitude(a.ReadBack);
            Altitude = a with { Phase = ClearancePhase.Executing, PhaseTick = tick };
        }

        if (Speed is { TransmissionId: var sid, Phase: ClearancePhase.ReadBack } s && sid == t.Id)
        {
            _aircraft.AssignSpeed(s.ReadBack);
            Speed = s with { Phase = ClearancePhase.Executing, PhaseTick = tick };
        }
    }

    /// <summary>
    /// 複誦錯誤：在這句通話的數值欄位中挑一個，偏一格（航向 10°）。
    /// 錯的值必須在面板格子上、在可選範圍內，而且和管制員說的、飛機目前的值都不同，
    /// 否則玩家看不出差異，或錯誤剛好等於「維持現狀」。
    /// </summary>
    private void PlanReadbackError(PendingTransmission t, Random rng)
    {
        var candidates = new List<Action<int>>();
        if (t.Lateral is HeadingClearance h)
        {
            candidates.Add(sign =>
            {
                double wrong = Heading.Normalize(h.HeadingDeg + sign * 2 * ClearanceGrid.HeadingStepDeg);
                if (Math.Abs(Heading.ShortestDelta(wrong, _aircraft.HeadingDeg)) >= ClearanceGrid.HeadingStepDeg / 2)
                {
                    t.LateralReadBack = h with { HeadingDeg = wrong };
                }
            });
        }

        if (t.Altitude is { } alt)
        {
            candidates.Add(sign =>
            {
                double wrong = alt + sign * ClearanceGrid.AltitudeStepFt;
                if (wrong is >= ClearanceGrid.MinAltitudeFt and <= ClearanceGrid.MaxAltitudeFt
                    && Math.Abs(wrong - _aircraft.AltitudeFt) >= ClearanceGrid.AltitudeStepFt / 2)
                {
                    t.AltitudeReadBack = wrong;
                }
            });
        }

        if (t.Speed is { } spd && !t.SpeedUnable)
        {
            candidates.Add(sign =>
            {
                double wrong = spd + sign * ClearanceGrid.SpeedStepKt;
                if (wrong >= Math.Max(ClearanceGrid.MinSpeedKt, _aircraft.Type.MinSpeedKt)
                    && wrong <= Math.Min(ClearanceGrid.MaxSpeedKt, _aircraft.Type.MaxSpeedKt)
                    && Math.Abs(wrong - _aircraft.IasKt) >= ClearanceGrid.SpeedStepKt / 2)
                {
                    t.SpeedReadBack = wrong;
                }
            });
        }

        if (candidates.Count == 0)
        {
            return;
        }

        var pick = candidates[rng.Next(candidates.Count)];
        int first = rng.Next(2) == 0 ? -1 : 1;
        pick(first);
        if (t.LateralReadBack is null && t.AltitudeReadBack is null && t.SpeedReadBack is null)
        {
            pick(-first);
        }
    }

    private void Say(Action<RadioMessage> radio, long tick, string text)
    {
        LastTransmissionTick = tick;
        radio(new RadioMessage(tick, _aircraft.Callsign, Speaker.Pilot, text));
    }

    private static Clearance<T> Supersede<T>(Clearance<T>? old, T value, long tick, int id)
        where T : notnull
    {
        // 退回時要顯示的是「上一個已確認的指令」，不是另一個還沒複誦的。
        var confirmed = old is { Phase: ClearancePhase.ReadBack or ClearancePhase.Executing } ? old : old?.Previous;
        return new Clearance<T>(value, value, ClearancePhase.Sent, tick, confirmed is null ? null : confirmed with { Previous = null })
        {
            TransmissionId = id,
        };
    }

    private static long DelayTicks(double minSec, double maxSec, Random rng) =>
        (long)Math.Round((minSec + rng.NextDouble() * (maxSec - minSec)) / World.TickSeconds);

    private sealed class PendingTransmission(int id)
    {
        public int Id { get; } = id;
        public long ReadbackTick { get; set; }
        public long ExecuteTick { get; set; }
        public bool ReadBackDone { get; set; }
        public bool SayAgain { get; set; }
        public LateralClearance? Lateral { get; set; }
        public double? Altitude { get; set; }
        public double? Speed { get; set; }
        public bool SpeedUnable { get; set; }

        /// <summary>收到時已在下滑道上：高度回 Unable。</summary>
        public bool AltitudeUnable { get; set; }

        /// <summary>收到時已截獲 localizer：這時給的航向是中斷進場，之前給的只是切入航向。</summary>
        public bool LocalizerCapturedWhenSaid { get; set; }
        public Vec2? FixPos { get; set; }
        public LateralClearance? LateralReadBack { get; set; }
        public double? AltitudeReadBack { get; set; }
        public double? SpeedReadBack { get; set; }
        public string? Approach { get; set; }
        public string? Landing { get; set; }
        public GroundClearance? Ground { get; set; }
    }
}
