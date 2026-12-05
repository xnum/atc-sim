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
    /// <summary>管制員按了送出，頻率正忙，還沒講出去。飛行員還沒聽到。</summary>
    Queued,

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

    /// <summary>
    /// 飛行員沒聽到，整句沒回也不執行。畫面和「說了還沒複誦」一樣，一直等不到複誦；管制員要自己發現、重講。
    /// </summary>
    NoResponse,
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

/// <summary>
/// 塔台給到場飛機的落地許可。Cleared = false 是「continue approach」：跑道還沒淨空，
/// 告訴飛行員落地許可晚點給。不是落地許可，到決斷點還沒拿到一樣要重飛。
/// </summary>
public sealed record LandingClearance(string Runway, bool Cleared);

/// <summary>
/// 指定速度。UntilNm 是要守到五邊離跑道頭幾海浬（「reduce speed 160 knots until 4 miles final」）；
/// null 是平常的做法：守到 5 海浬（<see cref="Ils.SpeedReductionNm"/>），這句不講出來。
/// </summary>
public sealed record SpeedClearance(double Kt, double? UntilNm = null);

/// <summary>塔台給離場飛機的跑道許可。</summary>
public enum GroundClearance { LineUpAndWait, Takeoff, CancelTakeoff, LineUpBehind }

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
    Func<string, Aircraft?>? Find = null);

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
    private readonly Queue<string> _announcements = new();
    private Vec2? _queuedFixPos;
    private long? _holdingSinceTick;
    private long? _waitingSinceTick;
    private CheckInState? _checkIn;
    private long _checkInTick;
    private bool _ackQueued;

    /// <summary>到場機和進近的聯絡：還沒報到 → 報到了等回應 → 聯絡上了。</summary>
    private enum CheckInState { Due, Unanswered, InContact }

    /// <summary>飛行員主動發話的狀況。每種狀況講過一次就不再講，直到狀況重來（重飛、新的進場許可、離開等待航線）。</summary>
    private enum PilotRequest { ReadyForDeparture, StillWaiting, FurtherInstructions, Lower, ThroughLocalizer, Established, LandingClearance, HoldTooLong, UnableApproach }

    // 主動發話的門檻（暫定）。
    /// <summary>報到後這麼久沒人回，再叫一次（真實的飛行員大約等半分鐘到一分鐘）。</summary>
    public const double CheckInRecallSec = 60;
    private const double StillWaitingSec = 240;
    private const double HoldTooLongSec = 480;
    private const double FurtherInstructionsNm = 3;
    private const double LandingClearanceRequestNm = 4;
    private const double TooHighAboveGlidepathFt = 1500;
    private const double TooHighMaxNm = 20;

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

    /// <summary>有指令排在頻率上，還沒講出去。</summary>
    /// <summary>飛行員有話要講（MAYDAY、MINIMUM FUEL 這類主動通報），等頻率一空就講。</summary>
    internal bool HasAnnouncements => _announcements.Count > 0;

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
                Lateral = Supersede(Lateral, new GoAroundClearance(_aircraft.ApproachRunway?.Id ?? Approach?.Commanded ?? env.Runway(null)!.Id), tick);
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

        if (Lateral is { Phase: ClearancePhase.Queued } lat)
        {
            if (lat.Commanded is HoldClearance hold)
            {
                lat = lat with { Commanded = hold with { InboundDeg = HoldInbound(_queuedFixPos!.Value) } };
                lat = lat with { ReadBack = lat.Commanded };
            }

            Lateral = Speak(lat, tick, id);
            t.Lateral = lat.Commanded;
            t.FixPos = lat.Commanded is DirectClearance or HoldClearance ? _queuedFixPos : null;
        }

        if (Altitude is { Phase: ClearancePhase.Queued } alt)
        {
            Altitude = Speak(alt, tick, id);
            t.Altitude = alt.Commanded;
            // 已在下滑道上，高度由下滑道決定：飛行員不會為了一個高度指令離開進場。要中斷就叫它重飛。
            t.AltitudeUnable = _aircraft.GlideslopeCaptured;
        }

        t.LocalizerCapturedWhenSaid = _aircraft.LocalizerCaptured;

        if (Speed is { Phase: ClearancePhase.Queued } spd)
        {
            Speed = Speak(spd, tick, id);
            t.Speed = spd.Commanded.Kt;
            t.SpeedUntilNm = spd.Commanded.UntilNm;
            double lowestAltitude = Math.Min(_aircraft.AltitudeFt, t.Altitude ?? _aircraft.AltitudeFt);
            t.SpeedUnable = !_aircraft.Type.AcceptsSpeed(t.Speed.Value)
                || (t.Speed > Aircraft.SpeedLimitBelow10000Kt && lowestAltitude < 10000);
        }

        if (Approach is { Phase: ClearancePhase.Queued } app)
        {
            Approach = Speak(app, tick, id);
            t.Approach = app.Commanded;
        }

        if (Landing is { Phase: ClearancePhase.Queued } land)
        {
            Landing = Speak(land, tick, id);
            t.Landing = land.Commanded;
        }

        if (Ground is { Phase: ClearancePhase.Queued } gnd)
        {
            Ground = Speak(gnd, tick, id);
            t.Ground = gnd.Commanded;
            t.Traffic = gnd.Commanded == GroundClearance.LineUpBehind ? Spoken(_lineUpTraffic!, env) : null;
        }

        // 對還沒聯絡上的到場機講的第一句，前面加「Kestrel Approach, radar contact」，這句就是對報到的回應。
        t.Contact = CheckIn != CheckInState.InContact;
        _ackQueued = false;
        double now = tick * World.TickSeconds;
        string? wind = t.Landing is not null || t.Ground == GroundClearance.Takeoff ? env.Weather?.WindNow(now).Spoken : null;
        int? number = t.Landing is { Cleared: false } ? env.LandingNumber?.Invoke(_aircraft) : null;
        t.Qnh = t.Contact ? env.Weather?.Atis(now).Qnh : null;
        string text = Phraseology.Instruction(_aircraft,
            new(t.Lateral, t.Altitude, t.Speed, t.Approach, t.Landing, t.Ground, RadarContact: t.Contact ? env.Facility : null,
                Wind: wind, Number: number, Qnh: t.Qnh, SpeedUntilNm: t.SpeedUntilNm, Traffic: t.Traffic));
        var message = new RadioMessage(tick, _aircraft.Callsign, Speaker.Controller, text, model.SpeechTicks(text));
        env.Radio(message);
        t.ReadbackTick = message.EndTick + t.ReadbackDelayTicks;

        // 講得越長越容易錯：每一項一份機率。錯誤只會落在數值欄位上，沒有數值欄位的句子不會錯。
        int items = new object?[] { t.Lateral, t.Altitude, t.Speed, t.Approach, t.Landing, t.Ground }.Count(x => x is not null);
        if (!t.SayAgain && !t.NoResponse && rng.NextDouble() < model.ReadbackErrorChancePerItem * items)
        {
            PlanReadbackError(t, rng);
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
        if (env.FrequencyFree(tick))
        {
            MakeRequests(tick, env);
        }
    }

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

    private static string Spoken(string callsign, PilotEnvironment env) => env.Find?.Invoke(callsign)?.SpokenCallsign ?? callsign;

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

    /// <summary>沒聽到的那句：還屬於它的欄位標成沒回應，不執行。</summary>
    private void GiveUp(PendingTransmission t, long tick)
    {
        if (Lateral?.TransmissionId == t.Id) Lateral = Lateral with { Phase = ClearancePhase.NoResponse, PhaseTick = tick };
        if (Altitude?.TransmissionId == t.Id) Altitude = Altitude with { Phase = ClearancePhase.NoResponse, PhaseTick = tick };
        if (Speed?.TransmissionId == t.Id) Speed = Speed with { Phase = ClearancePhase.NoResponse, PhaseTick = tick };
        if (Approach?.TransmissionId == t.Id) Approach = Approach with { Phase = ClearancePhase.NoResponse, PhaseTick = tick };
        if (Landing?.TransmissionId == t.Id) Landing = Landing with { Phase = ClearancePhase.NoResponse, PhaseTick = tick };
        if (Ground?.TransmissionId == t.Id) Ground = Ground with { Phase = ClearancePhase.NoResponse, PhaseTick = tick };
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

    /// <summary>這種狀況還沒講過就記下來並回 true。</summary>
    private bool Once(PilotRequest request) => _requested.Add(request);

    /// <summary>重飛或重新許可進場後，進場相關的提醒可以再講一次。</summary>
    private void ResetApproachRequests()
    {
        _requested.Remove(PilotRequest.Lower);
        _requested.Remove(PilotRequest.ThroughLocalizer);
        _requested.Remove(PilotRequest.Established);
        _requested.Remove(PilotRequest.LandingClearance);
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
        if (!ownsLateral && !ownsAltitude && !ownsSpeed && !ownsApproach && !ownsLanding && !ownsGround && !t.Contact)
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
            Say(env, tick, Phraseology.SayAgain(_aircraft));
            return;
        }

        if (t.Contact)
        {
            _checkIn = CheckInState.InContact; // 聽到了才算：沒聽到、要你再說一次的，等一下還會再叫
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
                : Speed! with { ReadBack = new SpeedClearance(speed!.Value, t.SpeedUntilNm), Phase = ClearancePhase.ReadBack, PhaseTick = tick };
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

        Say(env, tick, cannotStop
            ? $"Unable to stop, continuing takeoff, {_aircraft.SpokenCallsign}"
            : Phraseology.Readback(_aircraft,
                new(lateral, altitude, speed, ownsApproach ? t.Approach : null, ownsLanding ? t.Landing : null, ownsGround ? t.Ground : null,
                    Qnh: t.Contact ? t.Qnh : null, SpeedUntilNm: speed is not null ? t.SpeedUntilNm : null,
                    Traffic: ownsGround ? t.Traffic : null),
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

        /// <summary>回應報到時給的 QNH，飛行員要複誦。</summary>
        public int? Qnh { get; set; }
        public bool SayAgain { get; set; }

        /// <summary>飛行員沒聽到：不複誦、不執行，等一下頻率就不再留給它。</summary>
        public bool NoResponse { get; init; }
        public LateralClearance? Lateral { get; set; }
        public double? Altitude { get; set; }
        public double? Speed { get; set; }
        public double? SpeedUntilNm { get; set; }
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
        public LandingClearance? Landing { get; set; }
        public GroundClearance? Ground { get; set; }

        /// <summary>條件式進跑道等的那架（念法）。</summary>
        public string? Traffic { get; set; }
    }
}
