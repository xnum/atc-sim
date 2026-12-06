using AtcSim.Sim.Data;

namespace AtcSim.Sim;

public enum Speaker { Controller, Pilot }

/// <summary>無線電上的一句話：從 Tick 開始講，講 DurationTicks 步，期間頻率被佔住。</summary>
public sealed record RadioMessage(long Tick, string Callsign, Speaker Speaker, string Text, long DurationTicks = 0)
{
    public long EndTick => Tick + DurationTicks;
}

/// <summary>
/// 飛行員需要知道的外界資訊，由 World 提供。
/// FrequencyQuiet：現在沒人在講（複誦可以開口，頻率本來就留給它）。
/// FrequencyFree：沒人在講、也沒人等著複誦（主動發話可以開口）。
/// RoutineCallAllowed：不急的主動發話（準備好起飛、問還要等多久、要求下降）可以開口：頻率空了一陣子，
/// 管制員有空檔接著講；也沒有五邊上的飛機在等落地許可。
/// ChatterAllowed：非例行的閒聊、報告（<see cref="Chatter"/>）可以開口：RoutineCallAllowed，而且離上一次閒聊夠久。
/// </summary>
internal sealed record PilotEnvironment(
    PilotModel Model,
    Random Rng,
    Func<string, Vec2?> FixPosition,
    Func<string?, Runway?> Runway,
    Func<Runway, Aircraft, bool> RunwayOccupied,
    Func<Runway, Aircraft, bool> ThresholdOccupied,
    Action<RadioMessage> Radio,
    Action<SimEvent> Event,
    Func<long, bool> FrequencyQuiet,
    Func<long, bool> FrequencyFree,
    Func<long, bool> RoutineCallAllowed,
    string Facility = "",
    Weather? Weather = null,
    Func<Aircraft, int>? LandingNumber = null,
    Func<string, Aircraft?>? Find = null,
    Func<string, string, (string From, IReadOnlyList<RoutePoint> Points)?>? ApproachRoute = null,
    Func<long, bool>? ChatterAllowed = null,
    Action<long, Aircraft, ChatterEvent>? ChatterSaid = null,
    Func<Aircraft, Runway?>? ExpectedRunway = null)
{
    /// <summary>這架用、或預計用的跑道（見 <see cref="World.ExpectedRunway"/>）；沒有 World 的測試環境用許可的、起飛的或預設跑道。</summary>
    public Runway? RunwayOf(Aircraft a) => ExpectedRunway?.Invoke(a) ?? a.ApproachRunway ?? a.DepartureRunway ?? Runway(null);
}

/// <summary>
/// 一架飛機的飛行員：收到通話，延遲後複誦，再延遲後操作自動駕駛。
/// 亂數只在收到通話時抽，由 World 依指令順序呼叫，所以同樣的種子加同樣的指令得到同樣的結果。
/// 同一欄位收到新指令會取代舊的，不論舊的是否已複誦或執行；這就是管制員糾正錯誤的方式。
/// </summary>
public sealed partial class Pilot
{
    private readonly Aircraft _aircraft;
    private readonly List<PendingTransmission> _pending = new();
    private int _nextId = 1;
    private Vec2? _queuedFixPos;
    private CheckInState? _checkIn;
    private long _checkInTick;
    private bool _ackQueued;

    /// <summary>到場機和進近的聯絡：還沒報到 → 報到了等回應 → 聯絡上了。</summary>
    private enum CheckInState { Due, Unanswered, InContact }

    /// <summary>沒聽到的飛機：預計複誦的時間過了這麼久還沒開口，頻率就不再留給它（管制員等不到回應）。</summary>
    private const double NoResponseWaitSec = 3;

    internal Pilot(Aircraft aircraft) => _aircraft = aircraft;

    public Clearance<LateralClearance>? Lateral { get; private set; }
    public Clearance<double>? Altitude { get; private set; }
    public Clearance<SpeedClearance>? Speed { get; private set; }

    /// <summary>許可進場的跑道。</summary>
    public Clearance<string>? Approach { get; private set; }

    /// <summary>落地許可或「continue approach」。</summary>
    public Clearance<LandingClearance>? Landing { get; private set; }

    /// <summary>離場飛機的跑道許可（進跑道等待、起飛、取消起飛）。離地後清除。</summary>
    public Clearance<GroundClearance>? Ground { get; private set; }

    private string? _lineUpTraffic;

    /// <summary>最近一次條件式進跑道等的那架到場機（呼號）。畫面在畫條件式進跑道的許可時用；飛行員等不等看的是 Ground。</summary>
    public string? LineUpTraffic => _lineUpTraffic;

    /// <summary>飛行員最近一次開口的時間（步數），畫面用來做飛機脈衝。</summary>
    public long? LastTransmissionTick { get; private set; }

    private CheckInState CheckIn => _checkIn ??= _aircraft.ChecksIn ? CheckInState.Due : CheckInState.InContact;

    /// <summary>報到了，管制員還沒回（radar contact 或任何指令）。進度條上標出來。</summary>
    public bool CheckInUnanswered => CheckIn == CheckInState.Unanswered;

    private (ChatterEvent Event, long Tick)? _call;

    /// <summary>飛行員報告、詢問或要求了，管制員還沒回（<see cref="Chatter"/>）。回應、批准，或等太久飛行員不再等，就變回 null。</summary>
    public ChatterEvent? UnansweredCall => _call?.Event;

    /// <summary>飛行員在等管制員回話：報到，或一句報告、詢問、要求。什麼都不選直接回應（<see cref="AcknowledgeCheckIn"/>）就是回這個。</summary>
    public bool AwaitingAnswer => CheckInUnanswered || _call is not null;

    /// <summary>飛行員有話要講（MAYDAY、MINIMUM FUEL 這類主動通報），等頻率一空就講。</summary>
    internal bool HasAnnouncements => _announcements.Count > 0;

    /// <summary>有指令排在頻率上，還沒講出去。</summary>
    public bool HasQueued => _ackQueued ||
        Lateral?.Phase == ClearancePhase.Queued || Altitude?.Phase == ClearancePhase.Queued || Speed?.Phase == ClearancePhase.Queued
        || Approach?.Phase == ClearancePhase.Queued || Landing?.Phase == ClearancePhase.Queued || Ground?.Phase == ClearancePhase.Queued;

    /// <summary>管制員講完了，這架還沒複誦：頻率留給它。</summary>
    internal bool AwaitingReadback => _pending.Any(t => !t.ReadBackDone);

    /// <summary>
    /// 管制員按了送出：欄位先排上頻率（畫面看得到），等頻率空出來由 <see cref="Transmit"/> 講出去。
    /// 同一架排隊中的指令會合成一句講，後來的同一欄位取代先前的。
    /// 跟飛機當下狀態有關的判斷（Unable、截獲後的航向）和亂數都留到真的講出去時才做。
    /// </summary>
    internal void Queue(Command command, long tick, PilotEnvironment env)
    {
        string callsign = _aircraft.Callsign;
        switch (command)
        {
            case Transmit c:
                if (c.HeadingDeg is { } h)
                {
                    Lateral = Supersede(Lateral, new HeadingClearance(Heading.Normalize(h), c.Turn), tick);
                }

                if (c.AltitudeFt is { } alt)
                {
                    Altitude = Supersede(Altitude, alt, tick);
                }

                if (c.SpeedKt is { } spd)
                {
                    Speed = Supersede(Speed, new SpeedClearance(spd, c.SpeedUntilNm), tick);
                }

                break;
            case ProceedDirect c:
                _queuedFixPos = FixPosition(c.Fix, env);
                Lateral = Supersede(Lateral, new DirectClearance(c.Fix), tick);
                break;
            case HoldAt c:
                // 入航航道在講出去時才定（看那時飛機在哪），這裡先放現在的估計值給畫面看。
                _queuedFixPos = FixPosition(c.Fix, env);
                Lateral = Supersede(Lateral, new HoldClearance(c.Fix, HoldInbound(_queuedFixPos.Value)), tick);
                break;
            case Orbit c:
                Lateral = Supersede(Lateral, new OrbitClearance(c.Direction), tick);
                break;
            case ResumeOwnNavigation:
                Lateral = Supersede(Lateral, new OwnNavigationClearance(_aircraft.ResumeFix?.Name
                    ?? throw new InvalidOperationException($"{callsign} has no procedure to resume")), tick);
                break;
            case ClearedApproach c:
                Approach = Supersede(Approach, c.Runway, tick);
                break;
            case ClearedToLand c:
                Landing = Supersede(Landing, new LandingClearance(c.Runway, Cleared: true), tick);
                break;
            case ContinueApproach c:
                Landing = Supersede(Landing, new LandingClearance(c.Runway, Cleared: false), tick);
                break;
            case GoAround:
                Lateral = Supersede(Lateral, new GoAroundClearance(_aircraft.ApproachRunway?.Id ?? Approach?.Commanded ?? env.RunwayOf(_aircraft)!.Id), tick);
                break;
            case LineUpAndWait:
                Ground = Supersede(Ground, GroundClearance.LineUpAndWait, tick);
                break;
            case LineUpBehind c:
                Ground = Supersede(Ground, GroundClearance.LineUpBehind, tick);
                _lineUpTraffic = c.Traffic;
                break;
            case ClearedForTakeoff:
                Ground = Supersede(Ground, GroundClearance.Takeoff, tick);
                break;
            case CancelTakeoff:
                Ground = Supersede(Ground, GroundClearance.CancelTakeoff, tick);
                break;
            case AcknowledgeCheckIn:
                _ackQueued = true;
                break;
        }
    }

    /// <summary>排隊的指令講不出去了（飛機已交接）：欄位退回上一個已確認的值。</summary>
    internal void DropQueued()
    {
        Lateral = Unqueue(Lateral);
        Altitude = Unqueue(Altitude);
        Speed = Unqueue(Speed);
        Approach = Unqueue(Approach);
        Landing = Unqueue(Landing);
        Ground = Unqueue(Ground);
        _ackQueued = false;
    }

    private static Clearance<T>? Unqueue<T>(Clearance<T>? c)
        where T : notnull =>
        c is { Phase: ClearancePhase.Queued } ? c.Previous : c;

    private Vec2 FixPosition(string fix, PilotEnvironment env) =>
        env.FixPosition(fix)
        ?? _aircraft.Route.FirstOrDefault(p => p.Name == fix)?.Pos
        ?? throw new InvalidOperationException($"Unknown fix {fix}");

    /// <summary>入航航道取現在飛向航點的方向，對齊 5°；已經在航點上就用目前航向。</summary>
    private double HoldInbound(Vec2 fixPos)
    {
        double inbound = Vec2.Distance(_aircraft.Position, fixPos) < 1
            ? _aircraft.HeadingDeg
            : _aircraft.Position.BearingTo(fixPos);
        return Heading.Normalize(Math.Round(inbound / 5) * 5);
    }

    /// <summary>
    /// 管制員把這架排隊中的指令講出去（一句）。講完後等飛行員反應，再複誦；頻率在複誦前都留給它。
    /// 亂數在這裡抽，由 World 依講出去的順序呼叫，所以同樣的種子加同樣的指令得到同樣的結果。
    /// </summary>
    internal void Transmit(long tick, PilotEnvironment env)
    {
        var model = env.Model;
        var rng = env.Rng;
        int id = _nextId++;
        var t = new PendingTransmission(id)
        {
            ReadbackDelayTicks = DelayTicks(model.ReadbackDelayMinSec, model.ReadbackDelayMaxSec, rng),
            ExecutionDelayTicks = DelayTicks(model.ExecutionDelayMinSec, model.ExecutionDelayMaxSec, rng),
            NoResponse = rng.NextDouble() < model.NoResponseChance,
        };
        t.SayAgain = rng.NextDouble() < model.SayAgainChance && !t.NoResponse;

        LateralClearance? lateral = null;
        double? altitude = null;
        SpeedClearance? speed = null;
        string? approach = null;
        LandingClearance? landing = null;
        GroundClearance? ground = null;
        if (Lateral is { Phase: ClearancePhase.Queued } lat)
        {
            if (lat.Commanded is HoldClearance hold)
            {
                lat = lat with { Commanded = hold with { InboundDeg = HoldInbound(_queuedFixPos!.Value) } };
                lat = lat with { ReadBack = lat.Commanded };
            }

            Lateral = Speak(lat, tick, id);
            lateral = lat.Commanded;
            t.FixPos = lateral is DirectClearance or HoldClearance ? _queuedFixPos : null;
        }

        if (Altitude is { Phase: ClearancePhase.Queued } alt)
        {
            Altitude = Speak(alt, tick, id);
            altitude = alt.Commanded;
            // 已在下滑道上，高度由下滑道決定：飛行員不會為了一個高度指令離開進場。要中斷就叫它重飛。
            t.AltitudeUnable = _aircraft.GlideslopeCaptured;
        }

        t.LocalizerCapturedWhenSaid = _aircraft.LocalizerCaptured;

        if (Speed is { Phase: ClearancePhase.Queued } spd)
        {
            Speed = Speak(spd, tick, id);
            speed = spd.Commanded;
            double lowestAltitude = Math.Min(_aircraft.AltitudeFt, altitude ?? _aircraft.AltitudeFt);
            t.SpeedUnable = !_aircraft.Type.AcceptsSpeed(speed.Kt)
                || (speed.Kt > Aircraft.SpeedLimitBelow10000Kt && lowestAltitude < 10000);
        }

        if (Approach is { Phase: ClearancePhase.Queued } app)
        {
            Approach = Speak(app, tick, id);
            approach = app.Commanded;
        }

        if (Landing is { Phase: ClearancePhase.Queued } land)
        {
            Landing = Speak(land, tick, id);
            landing = land.Commanded;
        }

        if (Ground is { Phase: ClearancePhase.Queued } gnd)
        {
            Ground = Speak(gnd, tick, id);
            ground = gnd.Commanded;
            t.Traffic = ground == GroundClearance.LineUpBehind ? Spoken(_lineUpTraffic!, env) : null;
        }

        // 對還沒聯絡上的到場機講的第一句，前面加「Kestrel Approach, radar contact」，這句就是對報到的回應。
        t.Contact = CheckIn != CheckInState.InContact;
        // 飛行員報告、詢問、要求了：管制員什麼都不選就送出是回它（roger、回答、不批准）；給了它要的那種指令就是批准。
        t.Answer = _ackQueued ? _call?.Event : null;
        t.Approves = _call?.Event.ApprovedBy is { } approval && Chatter.Approves(approval, lateral, altitude);
        _ackQueued = false;
        double now = tick * World.TickSeconds;
        string? wind = landing is not null || ground == GroundClearance.Takeoff ? env.Weather?.WindNow(now).Spoken : null;
        int? number = landing is { Cleared: false } ? env.LandingNumber?.Invoke(_aircraft) : null;
        t.Qnh = t.Contact ? env.Weather?.Atis(now).Qnh : null;
        string text = Phraseology.Instruction(_aircraft,
            new(lateral, altitude, speed?.Kt, approach, landing, ground, RadarContact: t.Contact ? env.Facility : null,
                Wind: wind, Number: number, Qnh: t.Qnh, SpeedUntilNm: speed?.UntilNm, Traffic: t.Traffic,
                Answer: t.Answer is { Answer: { } answer } && !t.Approves ? Chatter.Fill(answer, _aircraft, env, tick) : null));
        var message = new RadioMessage(tick, _aircraft.Callsign, Speaker.Controller, text, model.SpeechTicks(text));
        env.Radio(message);
        t.ReadbackTick = message.EndTick + t.ReadbackDelayTicks;

        // 講得越長越容易錯：每一項一份機率。錯誤只會落在數值欄位上，沒有數值欄位的句子不會錯。
        int items = new object?[] { lateral, altitude, speed, approach, landing, ground }.Count(x => x is not null);
        if (!t.SayAgain && !t.NoResponse && rng.NextDouble() < model.ReadbackErrorChancePerItem * items)
        {
            PlanReadbackError(t, lateral, altitude, t.SpeedUnable ? null : speed?.Kt, rng);
        }

        _pending.Add(t);
    }

    private static Clearance<T> Speak<T>(Clearance<T> c, long tick, int id)
        where T : notnull =>
        c with { Phase = ClearancePhase.Sent, PhaseTick = tick, TransmissionId = id };

    /// <summary>處理到期的複誦與執行，再看進場狀況決定要不要自己重飛。在指令套用之後、飛機移動之前呼叫。</summary>
    internal void Step(long tick, PilotEnvironment env)
    {
        foreach (var t in _pending.ToList())
        {
            if (t.NoResponse)
            {
                if (tick >= t.ReadbackTick + (long)Math.Round(NoResponseWaitSec / World.TickSeconds))
                {
                    GiveUp(t, tick);
                    _pending.Remove(t);
                }

                continue;
            }

            // 頻率留給它複誦；萬一有人還在講（自己的通報），講完再回。
            if (!t.ReadBackDone && t.ReadbackTick <= tick && env.FrequencyQuiet(tick))
            {
                t.ReadBackDone = true;
                t.ExecuteTick = tick + t.ExecutionDelayTicks;
                ReadBack(t, tick, env);
            }

            if (t.ReadBackDone && t.ExecuteTick <= tick)
            {
                Execute(t, tick, env);
                _pending.Remove(t);
            }
        }

        MonitorApproach(tick, env);
        LineUpBehindTraffic(tick, env);
        SayAnnouncements(tick, env);
        ForgetUnansweredCall(tick, env);
        if (env.FrequencyFree(tick))
        {
            MakeRequests(tick, env);
            SayChatter(tick, env); // 最後才輪到：上面該講的這一步講了，頻率就不空，閒聊等下次
        }
    }

    private static string Spoken(string callsign, PilotEnvironment env) => env.Find?.Invoke(callsign)?.SpokenCallsign ?? callsign;

    /// <summary>沒聽到的那句：還屬於它的欄位標成沒回應，不執行。</summary>
    private void GiveUp(PendingTransmission t, long tick) => MarkOwned(t.Id, ClearancePhase.NoResponse, tick);

    /// <summary>還屬於這句通話（沒被後來的取代）的欄位都改成同一個階段。</summary>
    private void MarkOwned(int id, ClearancePhase phase, long tick)
    {
        Lateral = Mark(Lateral);
        Altitude = Mark(Altitude);
        Speed = Mark(Speed);
        Approach = Mark(Approach);
        Landing = Mark(Landing);
        Ground = Mark(Ground);

        Clearance<T>? Mark<T>(Clearance<T>? c)
            where T : notnull =>
            c?.TransmissionId == id ? c with { Phase = phase, PhaseTick = tick } : c;
    }

    private static Clearance<T> KeepQueued<T>(Clearance<T>? current, Clearance<T> shown)
        where T : notnull =>
        current is { Phase: ClearancePhase.Queued } ? current with { Previous = shown } : shown;

    private static Clearance<T> Confirmed<T>(T value, long tick, int id)
        where T : notnull =>
        new(value, value, ClearancePhase.Executing, tick, null) { TransmissionId = id };

    private void ReadBack(PendingTransmission t, long tick, PilotEnvironment env)
    {
        bool ownsLateral = Lateral?.TransmissionId == t.Id;
        bool ownsAltitude = Altitude?.TransmissionId == t.Id;
        bool ownsSpeed = Speed?.TransmissionId == t.Id;
        bool ownsApproach = Approach?.TransmissionId == t.Id;
        bool ownsLanding = Landing?.TransmissionId == t.Id;
        bool ownsGround = Ground?.TransmissionId == t.Id;
        if (!ownsLateral && !ownsAltitude && !ownsSpeed && !ownsApproach && !ownsLanding && !ownsGround && !t.Contact && t.Answer is null)
        {
            return; // 整句都被後來的通話取代，飛行員只回最新的那句。
        }

        if (t.SayAgain)
        {
            MarkOwned(t.Id, ClearancePhase.SayAgain, tick);
            Say(env, tick, Phraseology.SayAgain(_aircraft));
            return;
        }

        if (t.Contact)
        {
            _checkIn = CheckInState.InContact; // 聽到了才算：沒聽到、要你再說一次的，等一下還會再叫
        }

        // 回應或批准也是聽到了才算。
        string? reply = null;
        if ((t.Answer is not null || t.Approves) && _call is { } call)
        {
            reply = t.Approves ? null : call.Event.Reply is { } r ? Chatter.Fill(r, _aircraft, env, tick) : null;
            _call = null;
        }

        // 管制員說的值就在還屬於這句的欄位上（Commanded）；複誦錯誤另外記在 t。
        SpeedClearance? saidSpeed = ownsSpeed ? Speed!.Commanded : null;
        string? approach = ownsApproach ? Approach!.Commanded : null;
        LandingClearance? landing = ownsLanding ? Landing!.Commanded : null;
        GroundClearance? ground = ownsGround ? Ground!.Commanded : null;
        LateralClearance? lateral = ownsLateral ? t.LateralReadBack ?? Lateral!.Commanded : null;
        double? altitude = ownsAltitude && !t.AltitudeUnable ? t.AltitudeReadBack ?? Altitude!.Commanded : null;
        double? unableAltitude = ownsAltitude && t.AltitudeUnable ? Altitude!.Commanded : null;
        double? speed = saidSpeed is not null && !t.SpeedUnable ? t.SpeedReadBack ?? saidSpeed.Kt : null;
        double? unableSpeed = t.SpeedUnable ? saidSpeed?.Kt : null;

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
                : Speed! with { ReadBack = saidSpeed! with { Kt = speed!.Value }, Phase = ClearancePhase.ReadBack, PhaseTick = tick };
        }

        if (ownsApproach) Approach = Approach! with { Phase = ClearancePhase.ReadBack, PhaseTick = tick };
        if (ownsLanding) Landing = Landing! with { Phase = ClearancePhase.ReadBack, PhaseTick = tick };

        // 滑跑速度太快，停不下來：取消起飛許可回 Unable，繼續起飛。
        bool cannotStop = ground == GroundClearance.CancelTakeoff
            && _aircraft.Phase == FlightPhase.TakeoffRoll && _aircraft.IasKt >= Aircraft.MaxRejectSpeedKt;
        if (ownsGround)
        {
            Ground = Ground! with { Phase = cannotStop ? ClearancePhase.Unable : ClearancePhase.ReadBack, PhaseTick = tick };
        }

        Say(env, tick, cannotStop
            ? $"Unable to stop, continuing takeoff, {_aircraft.SpokenCallsign}"
            : Phraseology.Readback(_aircraft,
                new(lateral, altitude, speed, approach, landing, ground,
                    Qnh: t.Contact ? t.Qnh : null, SpeedUntilNm: speed is not null ? saidSpeed!.UntilNm : null,
                    Traffic: ownsGround ? t.Traffic : null, Reply: reply),
                unableSpeed, unableAltitude));
    }

    private void Execute(PendingTransmission t, long tick, PilotEnvironment env)
    {
        if (Approach is { TransmissionId: var pid, Phase: ClearancePhase.ReadBack } app && pid == t.Id
            && env.Runway(app.ReadBack) is { } approachRunway)
        {
            var transition = _aircraft.Procedure is { } procedure ? env.ApproachRoute?.Invoke(procedure, approachRunway.Id) : null;
            if (_aircraft.ClearForApproach(approachRunway, transition)
                && Altitude is { Phase: not ClearancePhase.Queued } && Altitude.TransmissionId < t.Id)
            {
                Altitude = null; // 接上公告的進場路線：照路線上的高度下降，先前給的高度不再適用（同一句給的高度下面照常執行）
            }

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
                Announce(env, tick, $"Unable, traffic lined up on the runway, {_aircraft.SpokenCallsign}");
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
                case GroundClearance.LineUpBehind:
                    break; // 先在等待點等那架落地，見 LineUpBehindTraffic
            }

            Ground = gnd with { Phase = ClearancePhase.Executing, PhaseTick = tick };
        }

        if (Landing is { TransmissionId: var gid, Phase: ClearancePhase.ReadBack } land && gid == t.Id)
        {
            if (land.ReadBack.Cleared)
            {
                _aircraft.ClearToLand();
            }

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
            Approach = null; // 排隊中的進場、落地許可一起作廢：進場已經中斷了
            Landing = null;
            if (wasOnGlideslope && !ownsAltitudeNow)
            {
                Altitude = KeepQueued(Altitude, Confirmed(_aircraft.AssignedAltitudeFt!.Value, tick, t.Id));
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
                case OrbitClearance orbit:
                    _aircraft.Orbit(orbit.Direction);
                    break;
                case OwnNavigationClearance:
                    _aircraft.ResumeOwnNavigation();
                    // 程序上的高度與速度限制取代先前指定的值。
                    // 排隊還沒講出去的是之後的指令，不能清掉。
                    if (Altitude is { Phase: not ClearancePhase.Queued } && Altitude.TransmissionId < t.Id) Altitude = null;
                    if (Speed is { Phase: not ClearancePhase.Queued } && Speed.TransmissionId < t.Id) Speed = null;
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
            _aircraft.AssignSpeed(s.ReadBack.Kt, s.ReadBack.UntilNm);
            Speed = s with { Phase = ClearancePhase.Executing, PhaseTick = tick };
        }
    }

    /// <summary>
    /// 複誦錯誤：在這句通話的數值欄位中挑一個，偏一格（航向 10°）。
    /// 錯的值必須在面板格子上、在可選範圍內，而且和管制員說的、飛機目前的值都不同，
    /// 否則玩家看不出差異，或錯誤剛好等於「維持現狀」。
    /// </summary>
    private void PlanReadbackError(PendingTransmission t, LateralClearance? lateral, double? altitude, double? speed, Random rng)
    {
        var candidates = new List<Action<int>>();
        if (lateral is HeadingClearance h)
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

        if (altitude is { } alt)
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

        if (speed is { } spd)
        {
            candidates.Add(sign =>
            {
                double wrong = spd + sign * ClearanceGrid.SpeedStepKt;
                if (wrong >= ClearanceGrid.MinSpeedKt && wrong <= ClearanceGrid.MaxSpeedKt && _aircraft.Type.AcceptsSpeed(wrong)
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

    private void Say(PilotEnvironment env, long tick, string text)
    {
        LastTransmissionTick = tick;
        env.Radio(new RadioMessage(tick, _aircraft.Callsign, Speaker.Pilot, text, env.Model.SpeechTicks(text)));
    }

    private static Clearance<T> Supersede<T>(Clearance<T>? old, T value, long tick)
        where T : notnull
    {
        // 退回時要顯示的是「上一個已確認的指令」，不是另一個還沒複誦或還在排隊的。
        var confirmed = old is { Phase: ClearancePhase.ReadBack or ClearancePhase.Executing } ? old : old?.Previous;
        return new Clearance<T>(value, value, ClearancePhase.Queued, tick, confirmed is null ? null : confirmed with { Previous = null });
    }

    private static long DelayTicks(double minSec, double maxSec, Random rng) =>
        (long)Math.Round((minSec + rng.NextDouble() * (maxSec - minSec)) / World.TickSeconds);

    private sealed class PendingTransmission(int id)
    {
        public int Id { get; } = id;
        public long ReadbackDelayTicks { get; init; }
        public long ExecutionDelayTicks { get; init; }

        /// <summary>管制員講完再過反應時間。</summary>
        public long ReadbackTick { get; set; }

        /// <summary>真的開口複誦之後再過反應時間（邊複誦邊動手）。</summary>
        public long ExecuteTick { get; set; }
        public bool ReadBackDone { get; set; }

        /// <summary>這句是對報到的回應（前面有 radar contact）。</summary>
        public bool Contact { get; set; }

        /// <summary>這句回應了飛行員的哪一句報告、詢問或要求（管制員什麼都不選就送出）。</summary>
        public ChatterEvent? Answer { get; set; }

        /// <summary>這句給了飛行員要求的那種指令：批准，不用另外回。</summary>
        public bool Approves { get; set; }

        /// <summary>回應報到時給的 QNH，飛行員要複誦。</summary>
        public int? Qnh { get; set; }
        public bool SayAgain { get; set; }

        /// <summary>飛行員沒聽到：不複誦、不執行，等一下頻率就不再留給它。</summary>
        public bool NoResponse { get; init; }
        public bool SpeedUnable { get; set; }

        /// <summary>收到時已在下滑道上：高度回 Unable。</summary>
        public bool AltitudeUnable { get; set; }

        /// <summary>收到時已截獲 localizer：這時給的航向是中斷進場，之前給的只是切入航向。</summary>
        public bool LocalizerCapturedWhenSaid { get; set; }
        public Vec2? FixPos { get; set; }

        /// <summary>複誦錯誤：飛行員念錯的值（見 <see cref="PlanReadbackError"/>）。null 是照說的念。</summary>
        public LateralClearance? LateralReadBack { get; set; }
        public double? AltitudeReadBack { get; set; }
        public double? SpeedReadBack { get; set; }

        /// <summary>條件式進跑道等的那架（念法）。</summary>
        public string? Traffic { get; set; }
    }
}
