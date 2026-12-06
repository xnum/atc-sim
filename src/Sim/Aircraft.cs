using AtcSim.Sim.Data;

namespace AtcSim.Sim;

/// <summary>飛機在哪個階段。到場飛機一出現就是 Airborne。</summary>
public enum FlightPhase
{
    Airborne,

    /// <summary>離場飛機在跑道頭的等待點排隊，雷達上看不到，只在進度條上。</summary>
    Holding,

    /// <summary>正在滑進跑道（約 20 秒），跑道已被占用。</summary>
    LiningUp,

    /// <summary>在跑道頭對正跑道等待。</summary>
    LinedUp,

    /// <summary>起飛滑跑中（或中止起飛減速中）。</summary>
    TakeoffRoll,

    /// <summary>落地後在跑道上減速，減到滑行速度就脫離跑道、離開模擬。</summary>
    Rollout,
}

/// <summary>航路上的一個點，已經把航點名稱解析成座標。</summary>
public sealed record RoutePoint(string Name, Vec2 Pos, double? AltFt, double? SpeedKt);

/// <summary>
/// 一架飛機的模擬狀態與飛行行為（相當於飛行員加自動駕駛）。
/// 沒有收到管制指令時，照到場程序飛，並遵守程序上的高度與速度限制。
/// </summary>
public sealed class Aircraft
{
    /// <summary>標準轉率：兩分鐘轉 360°。</summary>
    public const double StandardTurnRateDegPerSec = 3.0;

    /// <summary>客機的最大坡度。高速時標準轉率需要的坡度超過這個值，所以轉得比較慢。</summary>
    public const double MaxBankDeg = 25.0;

    /// <summary>10,000 呎以下限速 250 節，飛行員會自行遵守。</summary>
    public const double SpeedLimitBelow10000Kt = 250.0;

    /// <summary>LOC 追蹤：每偏一海浬修正幾度，最多修正幾度。截獲後用轉率有限的轉彎回到中線，切入角太大就會衝過頭。</summary>
    private const double LocGainDegPerNm = 100;
    private const double LocMaxCorrectionDeg = 30;

    /// <summary>落地滑跑的減速率與脫離跑道的速度。</summary>
    private const double RolloutDecelKtPerSec = 3;
    private const double VacateSpeedKt = 30;
    private const double LandingConfigDecelKtPerSec = 1.5;

    /// <summary>
    /// 能量管理：慢車時阻力是固定的，要分給下降和減速，不能同時用最大下降率下降又照常減速。
    /// 下降角每 1° 吃掉約 0.33 kt/s 的減速能力（g·sinγ）。預算（換算成平飛減速率）：
    /// 乾淨外形加減速板 = 平飛減速率 × 1.5，約 4.5° 下降不減速；乾淨外形不用減速板時 3° 剛好減不了速（Airbus、SKYbrary 都這麼說）。
    /// 截獲 LOC 後可以放輪子和襟翼，至少 2.0；五海浬內落地外形 2.5。3° 下滑道上分別剩 1.0、1.5 kt/s，
    /// 約每海浬 20、30 節，在 SKYbrary（進場外形 10–20）和 Airbus（落地外形 20–30）的上緣；再被平飛減速率限制，所以下滑道上和原本一樣。
    /// 下降優先：要下降就先下降，減速用剩下的；在下滑道上高度被鎖住，只能少減速。
    /// </summary>
    private const double SpeedbrakeFactor = 1.5;
    private const double ApproachConfigBudgetKtPerSec = 2.0;
    private const double LandingConfigBudgetKtPerSec = 2.5;
    private const double FtPerMinPerKt = 6076.12 / 60;

    /// <summary>起飛：滑進跑道的時間、地面加速率、中止起飛的減速率、之後還能中止的最高速度。</summary>
    private const double LineUpSeconds = 20;
    private const double GroundAccelKtPerSec = 4.5; // B738 約 35 秒到 Vr
    private const double RejectDecelKtPerSec = 4;
    public const double MaxRejectSpeedKt = 80;

    /// <summary>起飛後這個高度（離地）以下不轉彎，沿跑道航向爬升。</summary>
    private const double MinTurnHeightFt = 400;

    private const double GravityMps2 = 9.80665;
    private const double MpsPerKt = 0.514444;
    private const double DecelKtPerSecPerRadian = GravityMps2 / MpsPerKt;

    private readonly List<RoutePoint> _route;
    private int _nextIndex;
    private int _descendingToIndex = -1;
    private int _slowingToIndex = -1;
    private TurnDirection? _forcedTurn;

    /// <summary>這一段航點曾經在機頭前方（<see cref="SequenceRoute"/> 用來判斷飛過），-1 表示還沒有。</summary>
    private int _aheadIndex = -1;

    /// <summary>航點在轉彎圓裡、正維持航向往外飛（<see cref="Toward"/>）。</summary>
    private bool _extending;

    /// <summary>往外飛到航點離轉彎圓心多遠（半徑的倍數）才開始轉回來。</summary>
    private const double ExtendMargin = 1.2;
    private double? _previousGlidepathDelta;
    private double _lineUpRemainingSec;
    private HoldState? _hold;

    /// <summary>原地轉一圈：往哪邊轉、已經轉了幾度。轉完就回到原本的航向或程序。</summary>
    private (TurnDirection Direction, double TurnedDeg)? _orbit;

    private enum HoldLeg { ToFix, Outbound, Inbound }

    private sealed class HoldState(Vec2 fix, double inboundDeg)
    {
        public Vec2 Fix { get; } = fix;
        public double InboundDeg { get; } = inboundDeg;
        public HoldLeg Leg { get; set; } = HoldLeg.ToFix;
        public double OutboundSec { get; set; }
    }

    /// <summary>等待航線的出航航段長度（秒），從轉到出航航向起算；沒有速度指示時的等待速度（14000 呎以下上限 230 節）。</summary>
    private const double HoldLegSec = 60;
    private const double HoldingSpeedKt = 230;

    public Aircraft(
        string callsign,
        AircraftType type,
        Vec2 position,
        double headingDeg,
        double altitudeFt,
        double iasKt,
        IReadOnlyList<RoutePoint>? route = null,
        string? spokenCallsign = null)
    {
        Callsign = callsign;
        SpokenCallsign = spokenCallsign ?? callsign;
        Type = type;
        Position = position;
        HeadingDeg = Heading.Normalize(headingDeg);
        AltitudeFt = altitudeFt;
        IasKt = iasKt;
        _route = route?.ToList() ?? new List<RoutePoint>();
        Pilot = new Pilot(this);
        if (_route.Count == 0)
        {
            AssignedHeadingDeg = HeadingDeg;
            AssignedAltitudeFt = altitudeFt;
        }
    }

    /// <summary>離場飛機：在跑道頭旁的等待點，停在地面。</summary>
    public static Aircraft Departure(string callsign, AircraftType type, Runway runway, IReadOnlyList<RoutePoint> route, string sid, string? spokenCallsign = null)
    {
        var holdingPoint = runway.Threshold.Move(runway.CourseDeg - 90, 0.15);
        return new Aircraft(callsign, type, holdingPoint, runway.CourseDeg + 90, runway.ElevationFt, 0, route, spokenCallsign)
        {
            Phase = FlightPhase.Holding,
            IsDeparture = true,
            DepartureRunway = runway,
            Procedure = sid,
        };
    }

    public string Callsign { get; }

    /// <summary>無線電上唸的呼號（Dynasty 101）；雷達標籤和進度條用 <see cref="Callsign"/>（CAL101）。</summary>
    public string SpokenCallsign { get; }
    public Pilot Pilot { get; }
    public AircraftType Type { get; }
    public Vec2 Position { get; private set; }
    public double HeadingDeg { get; private set; }
    public double AltitudeFt { get; private set; }
    public double IasKt { get; private set; }
    public double VerticalSpeedFpm { get; private set; }

    /// <summary>管制員指定的航向；null 表示照程序飛。</summary>
    public double? AssignedHeadingDeg { get; private set; }

    /// <summary>管制員指定的高度；null 表示照程序上的高度限制下降。</summary>
    public double? AssignedAltitudeFt { get; private set; }

    /// <summary>管制員指定的速度；null 表示照程序上的速度限制。</summary>
    public double? AssignedSpeedKt { get; private set; }

    private double? _speedUntilNm;

    /// <summary>
    /// 指定速度要守到五邊離跑道頭幾海浬（「160 knots until 4 miles final」）；null 是平常的 5 海浬。
    /// 跟著指定速度走：速度取消了（恢復程序、落地、到了這個距離）它也跟著沒了，之後的速度指令重新決定。
    /// </summary>
    public double? SpeedUntilNm => AssignedSpeedKt is null ? null : _speedUntilNm;

    /// <summary>飛行員在五邊這個距離放掉指定速度、改成落地外形自己減到進場速度。</summary>
    private double SpeedReleaseNm => SpeedUntilNm ?? Ils.SpeedReductionNm;

    public IReadOnlyList<RoutePoint> Route => _route;

    public FlightPhase Phase { get; private set; } = FlightPhase.Airborne;

    /// <summary>離場飛機：照 SID 爬升，交給區管後就不歸玩家管。</summary>
    public bool IsDeparture { get; private init; }

    /// <summary>飛機的程序名稱（STAR 或 SID），進度條上顯示。</summary>
    public string? Procedure { get; init; }

    /// <summary>離場飛機起飛的跑道。</summary>
    public Runway? DepartureRunway { get; private init; }

    /// <summary>已許可起飛（還沒離地）。</summary>
    public bool TakeoffCleared { get; private set; }

    /// <summary>離場飛機已交給區管。</summary>
    public bool HandedOff { get; internal set; }

    /// <summary>程序上的航點都飛過了。</summary>
    public bool RouteComplete => _nextIndex >= _route.Count;

    /// <summary>許可進場的跑道（LOC 已預位）；沒有許可為 null。</summary>
    public Runway? ApproachRunway { get; private set; }

    /// <summary>最後一次許可進場的跑道，重飛、中斷進場後還記著：重新引導時還是排在那條跑道。</summary>
    public Runway? LastApproachRunway { get; private set; }

    /// <summary>已截獲 localizer，沿延長線飛。管制員看不到這個狀態，只能從雷達上判斷。</summary>
    public bool LocalizerCaptured { get; private set; }

    /// <summary>已截獲下滑道，沿下滑道下降。</summary>
    public bool GlideslopeCaptured { get; private set; }

    /// <summary>飛行員已收到落地許可。</summary>
    public bool LandingCleared { get; private set; }

    /// <summary>占用中的跑道：進跑道、起飛滑跑、剛離地還沒飛過跑道尾或 400 呎、落地滑跑。</summary>
    public Runway? OnRunway { get; private set; }

    /// <summary>落地滑跑完成、已脫離跑道，下一步就離開模擬。</summary>
    public bool Vacated { get; private set; }

    /// <summary>已宣告緊急（應答機 7700）；沒有為 null。</summary>
    public Emergency? Emergency { get; internal set; }

    /// <summary>預定在這一步宣告緊急（由 World 判斷那時還能不能宣告）；沒有為 null。</summary>
    internal (long Tick, EmergencyReason Reason)? PlannedEmergency { get; set; }

    /// <summary>
    /// 油量預算：到了 MinimumFuelTick 喊 MINIMUM FUEL，到了 MaydayTick 喊 MAYDAY FUEL。
    /// 只有交通產生器的到場機有；沒有為 null（情境、教學裡的飛機油永遠夠）。
    /// </summary>
    internal (long MinimumFuelTick, long MaydayTick)? Fuel { get; set; }

    /// <summary>下一次進場會因為這個原因自己重飛（不是管制員造成的）；觸發後清掉，之後的進場不會再有。</summary>
    internal RandomGoAroundReason? PlannedGoAround { get; set; }

    /// <summary>這架有機會會要求直飛四邊點（見 Pilot.Initiative）；講過或被管制員引導過就清掉。</summary>
    internal bool PlannedDirectRequest { get; set; }

    /// <summary>交通產生器排好的一句非例行通話：到了 Tick、又在那種通話講的那一段（<see cref="Chatter.InPhase"/>）才講，錯過就不講。</summary>
    internal (ChatterEvent Event, long Tick)? PlannedChatter { get; set; }

    /// <summary>
    /// 從區管交過來的到場機：進頻率先報到，等管制員回應（radar contact）。
    /// 測試、教學直接放進世界的飛機本來就在頻道上，不報到。
    /// </summary>
    public bool ChecksIn { get; init; }

    /// <summary>已經喊過 MINIMUM FUEL：再等下去就會宣告緊急。不是緊急，不必優先。</summary>
    public bool MinimumFuel { get; internal set; }

    /// <summary>到跑道頭的距離（沿延長線）；沒有許可進場為 null。</summary>
    public double? DistanceToThresholdNm => ApproachRunway is { } r ? Ils.AlongTrackNm(r, Position) : null;

    /// <summary>平常不會貼著最大速度（VMO）飛，留這麼多餘裕。</summary>
    public const double VmoMarginKt = 20;

    /// <summary>離場爬升速度。</summary>
    public double DepartureSpeedKt => Math.Min(SpeedLimitBelow10000Kt, Type.MaxSpeedKt - VmoMarginKt);

    /// <summary>截獲 LOC 後、五海浬前，沒有速度指示時飛行員自己飛的速度。</summary>
    public double InitialApproachSpeedKt => Math.Max(Type.MinSpeedKt, Type.ApproachSpeedKt + 30);

    /// <summary>重飛後的速度：比進場速度快 30 節，不低於機型能接受的最低速度，對齊面板格子。</summary>
    public double GoAroundSpeedKt =>
        Math.Ceiling(Math.Max(Type.MinSpeedKt, Type.ApproachSpeedKt + 30) / ClearanceGrid.SpeedStepKt) * ClearanceGrid.SpeedStepKt;

    /// <summary>下一個要飛往的航點；不在程序上時為 null。</summary>
    public RoutePoint? NextFix => AssignedHeadingDeg is null && _hold is null && _nextIndex < _route.Count ? _route[_nextIndex] : null;

    /// <summary>恢復照程序飛時要直飛的航點：被引導離開時原本要去的那一點。程序已飛完則為 null。</summary>
    public RoutePoint? ResumeFix => _nextIndex < _route.Count ? _route[_nextIndex] : null;

    /// <summary>是否偏離程序：被雷達引導，或程序上的高度、速度被指定值取代。</summary>
    public bool IsOffProcedure => AssignedHeadingDeg is not null || _hold is not null || AssignedAltitudeFt is not null || AssignedSpeedKt is not null;

    /// <summary>真空速：同樣的指示空速，越高飛得越快，約每千呎多 2%。</summary>
    public double TasKt => IasKt * (1 + 0.02 * AltitudeFt / 1000.0);

    /// <summary>地速。目前沒有風，等於真空速。</summary>
    public double GroundSpeedKt => TasKt;

    /// <summary>目前的轉彎率：標準轉率，但不超過最大坡度能達到的轉率。</summary>
    public double TurnRateDegPerSec
    {
        get
        {
            double bankLimited = GravityMps2 * Math.Tan(MaxBankDeg * Math.PI / 180.0) / (TasKt * MpsPerKt);
            return Math.Min(StandardTurnRateDegPerSec, bankLimited * 180.0 / Math.PI);
        }
    }

    /// <summary>標籤上顯示的許可高度：指定高度，或程序上最後的高度限制。沿下滑道下降時沒有許可高度，等於目前高度。</summary>
    public double ClearedAltitudeFt => GlideslopeCaptured || Phase != FlightPhase.Airborne
        ? AltitudeFt
        : AssignedAltitudeFt ?? LastRouteAltitude() ?? AltitudeFt;

    /// <summary>
    /// 雷達引導會讓飛機離開程序，程序上的高度限制也隨之失效。
    /// 管制員沒給高度時，飛行員維持目前高度，不會自己繼續下降。
    /// </summary>
    internal void AssignHeading(double headingDeg, TurnDirection? turn = null)
    {
        _hold = null;
        _orbit = null;
        AssignedHeadingDeg = Heading.Normalize(headingDeg);
        AssignedAltitudeFt ??= AltitudeWhenLeavingProcedure();
        _forcedTurn = turn;
    }

    /// <summary>
    /// 直飛航點。航點在程序上：從該點接回程序，高度維持現有指令（被引導時鎖定的高度仍有效，
    /// 要恢復程序高度得另外說 resume）。航點不在程序上：飛到該點後維持航向，並鎖定目前高度。
    /// </summary>
    internal void ProceedDirect(string fixName, Vec2 pos)
    {
        double leaving = AltitudeWhenLeavingProcedure(); // 先算：下面會改掉程序
        int index = _route.FindIndex(_nextIndex, p => p.Name == fixName);
        if (index < 0)
        {
            _route.RemoveRange(_nextIndex, _route.Count - _nextIndex);
            _route.Add(new RoutePoint(fixName, pos, null, null));
            index = _route.Count - 1;
            AssignedAltitudeFt ??= leaving;
        }

        _nextIndex = index;
        AssignedHeadingDeg = null;
        _forcedTurn = null;
        _hold = null;
        _orbit = null;
        ResetProcedureLatches();
    }

    /// <summary>
    /// 在航點等待：先直飛航點，之後右轉出航一分鐘、右轉回航點，一直重複。維持目前高度與速度。
    /// 程序的位置保留，恢復照程序飛時從原本要去的航點接回。
    /// </summary>
    internal void Hold(Vec2 fix, double inboundDeg)
    {
        _hold = new HoldState(fix, inboundDeg);
        _orbit = null;
        AssignedHeadingDeg = null;
        AssignedAltitudeFt ??= AltitudeWhenLeavingProcedure();
        _forcedTurn = null;
        ResetProcedureLatches();
    }

    /// <summary>
    /// 原地轉一圈：往指定方向轉 360°，高度、速度照舊，轉完接回原本的航向或程序。
    /// 轉的時候不看程序上的航點（不會因為航點跑到身後就當作飛過），也不截獲 localizer：飛行員正在做管制員要的這一圈。
    /// 轉完回到差不多同一個位置、同一個航向，程序的狀態和開始轉之前一樣。
    /// </summary>
    internal void Orbit(TurnDirection direction)
    {
        if (LocalizerCaptured)
        {
            return; // 講的時候還沒截獲、執行前截獲了：已經對準跑道，繼續進場（和截獲前給的切入航向一樣不算中斷）
        }

        _orbit = (direction, 0);
        _forcedTurn = null;
    }

    /// <summary>正在原地轉一圈。</summary>
    public bool IsOrbiting => _orbit is not null;

    /// <summary>是否正在等待（含飛向等待航點的途中）。</summary>
    public bool IsHolding => _hold is not null;

    /// <summary>
    /// 離開程序時飛行員維持的高度。到場維持當下高度；離場的起飛許可就含 SID 頂高度，被引導也繼續爬到那裡。
    /// </summary>
    private double AltitudeWhenLeavingProcedure() =>
        IsDeparture ? Math.Max(AltitudeFt, LastRouteAltitude() ?? AltitudeFt) : AltitudeFt;

    /// <summary>恢復照程序飛：直飛 <see cref="ResumeFix"/>，程序上的高度、速度限制重新生效。</summary>
    internal void ResumeOwnNavigation()
    {
        _hold = null;
        _orbit = null;
        AssignedHeadingDeg = null;
        AssignedAltitudeFt = null;
        AssignedSpeedKt = null;
        _forcedTurn = null;
        ResetProcedureLatches();
    }

    private void ResetProcedureLatches()
    {
        _descendingToIndex = -1;
        _slowingToIndex = -1;
        _aheadIndex = -1;
        _extending = false;
    }

    internal void AssignAltitude(double altitudeFt) => AssignedAltitudeFt = altitudeFt;

    internal void AssignSpeed(double speedKt, double? untilNm = null)
    {
        AssignedSpeedKt = speedKt;
        _speedUntilNm = untilNm;
    }

    /// <summary>
    /// 許可 ILS 進場：LOC 預位，飛機繼續照目前的航向或程序飛，直到進入 localizer 訊號範圍。
    /// 正照程序飛（沒被引導、沒在等待或轉圈）而且程序有公告的進場路線（<paramref name="transition"/>）時，接著飛那段路線：
    /// 程序還沒飛完就接在程序終點後面；被叫去直飛路線上的某一點，就從那一點接。接上後照路線上的高度下降，先前指定的高度作廢。
    /// 回傳有沒有接上。
    /// </summary>
    internal bool ClearForApproach(Runway runway, (string From, IReadOnlyList<RoutePoint> Points)? transition = null)
    {
        ApproachRunway = runway;
        LastApproachRunway = runway;
        LocalizerCaptured = false;
        GlideslopeCaptured = false;
        _previousGlidepathDelta = null;
        if (transition is not var (from, points) || IsDeparture || AssignedHeadingDeg is not null || _hold is not null || _orbit is not null
            || _nextIndex >= _route.Count)
        {
            return false;
        }

        int join = points.ToList().FindIndex(p => p.Name == _route[_nextIndex].Name);
        if (join >= 0)
        {
            _route.RemoveRange(_nextIndex, _route.Count - _nextIndex);
            _route.AddRange(points.Skip(join));
        }
        else if (_route[^1].Name == from && !_route.Any(p => points.Any(q => q.Name == p.Name)))
        {
            _route.AddRange(points);
        }
        else
        {
            return false;
        }

        AssignedAltitudeFt = null;
        OnApproachRoute = true;
        ResetProcedureLatches();
        return true;
    }

    /// <summary>對準 localizer 時在下滑道上方，照進場圖自己下降中（管制員沒給這個高度）。</summary>
    public bool DescendingOnChart { get; private set; }

    /// <summary>許可進場時接上了公告的進場路線，正照路線飛向五邊。</summary>
    public bool OnApproachRoute { get; private set; }

    internal void ClearToLand() => LandingCleared = true;

    /// <summary>
    /// 中斷進場（截獲後又收到航向或高度指令）。已在下滑道上就鎖定目前高度（往上對齊千呎），
    /// 不會爬回原本的指定高度。
    /// </summary>
    internal void CancelApproach()
    {
        if (GlideslopeCaptured)
        {
            AssignedAltitudeFt = MaintainAfterGlideslope();
        }

        if (LocalizerCaptured)
        {
            AssignedHeadingDeg ??= HeadingDeg;
        }

        ApproachRunway = null;
        LocalizerCaptured = false;
        GlideslopeCaptured = false;
        LandingCleared = false;
        OnApproachRoute = false;
        DescendingOnChart = false;
    }

    internal double MaintainAfterGlideslope() =>
        Math.Max(ClearanceGrid.MinAltitudeFt, Math.Ceiling(AltitudeFt / ClearanceGrid.AltitudeStepFt) * ClearanceGrid.AltitudeStepFt);

    /// <summary>重飛：沿重飛航向（通常是跑道航向）爬升到重飛高度，程序作廢，等管制員引導。</summary>
    internal void GoAround(Runway runway)
    {
        CancelApproach();
        _orbit = null;
        AssignedHeadingDeg = runway.MissedApproachCourseDeg;
        AssignedAltitudeFt = Math.Max(runway.MissedApproachAltFt, Math.Ceiling(AltitudeFt / ClearanceGrid.AltitudeStepFt) * ClearanceGrid.AltitudeStepFt);
        AssignSpeed(GoAroundSpeedKt);
        _forcedTurn = null;
        _nextIndex = _route.Count;
        ResetProcedureLatches();
    }

    /// <summary>進跑道等待。已經在跑道上就只是取消起飛許可前的狀態。</summary>
    internal void LineUp()
    {
        if (Phase == FlightPhase.Holding)
        {
            Phase = FlightPhase.LiningUp;
            _lineUpRemainingSec = LineUpSeconds;
            OnRunway = DepartureRunway;
        }
    }

    /// <summary>許可起飛：還在等待點就先滑進跑道，對正後跑道淨空就開始滑跑。</summary>
    internal void ClearForTakeoff()
    {
        LineUp();
        TakeoffCleared = true;
    }

    /// <summary>取消起飛許可。滑跑中就中止起飛（是否還能停由飛行員複誦時判斷）。</summary>
    internal void CancelTakeoff() => TakeoffCleared = false;

    internal void Step(double dt, Func<Runway, Aircraft, bool>? runwayOccupied = null)
    {
        switch (Phase)
        {
            case FlightPhase.Rollout:
                StepRollout(dt);
                return;
            case FlightPhase.Holding:
                return;
            case FlightPhase.LiningUp:
                _lineUpRemainingSec -= dt;
                if (_lineUpRemainingSec <= 0)
                {
                    Phase = FlightPhase.LinedUp;
                    Position = DepartureRunway!.Threshold;
                    HeadingDeg = DepartureRunway.CourseDeg;
                }

                return;
            case FlightPhase.LinedUp:
                // 飛行員看得到跑道：前面有飛機還沒離開跑道就不會開始滑跑。
                if (TakeoffCleared && runwayOccupied?.Invoke(DepartureRunway!, this) != true)
                {
                    Phase = FlightPhase.TakeoffRoll;
                }

                return;
            case FlightPhase.TakeoffRoll:
                StepTakeoffRoll(dt);
                return;
        }

        if (OnRunway is { } rwy0 && (AltitudeFt >= rwy0.ElevationFt + MinTurnHeightFt || Ils.AlongTrackNm(rwy0, Position) < -rwy0.LengthNm))
        {
            OnRunway = null;
        }

        UpdateApproachCapture();
        StepLateral(dt);
        StepVertical(dt);
        StepSpeed(dt);
        Position = Position.Move(HeadingDeg, GroundSpeedKt * dt / 3600.0);

        if (GlideslopeCaptured && LandingCleared && ApproachRunway is { } rwy && Ils.AlongTrackNm(rwy, Position) <= 0)
        {
            Touchdown(rwy);
        }
    }

    private void StepTakeoffRoll(double dt)
    {
        if (TakeoffCleared)
        {
            IasKt += GroundAccelKtPerSec * dt;
            if (IasKt >= Type.RotateSpeedKt)
            {
                Phase = FlightPhase.Airborne; // 離地，之後照一般飛行邏輯爬升
            }
        }
        else
        {
            IasKt = Math.Max(0, IasKt - RejectDecelKtPerSec * dt);
            if (IasKt == 0)
            {
                Phase = FlightPhase.LinedUp; // 停在跑道上，等新的許可
            }
        }

        Position = Position.Move(HeadingDeg, IasKt * dt / 3600.0);
    }

    private void Touchdown(Runway rwy)
    {
        Phase = FlightPhase.Rollout;
        OnRunway = rwy;
        AltitudeFt = rwy.ElevationFt;
        VerticalSpeedFpm = 0;
        HeadingDeg = rwy.CourseDeg;
        AssignedHeadingDeg = null;
        AssignedAltitudeFt = null;
        AssignedSpeedKt = null;
    }

    private void StepRollout(double dt)
    {
        IasKt = Math.Max(0, IasKt - RolloutDecelKtPerSec * dt);
        Position = Position.Move(HeadingDeg, IasKt * dt / 3600.0);
        if (IasKt <= VacateSpeedKt)
        {
            Vacated = true;
            OnRunway = null;
        }
    }

    /// <summary>
    /// LOC 只在跑道前方、朝跑道飛、偏離角在訊號半寬內時截獲。用角度判斷，所以離跑道越近訊號越窄，
    /// 近距離大角度切入更容易衝過頭。下滑道在 LOC 截獲後，飛機高度穿過或貼近下滑道時截獲。
    /// </summary>
    private void UpdateApproachCapture()
    {
        if (ApproachRunway is not { } rwy)
        {
            return;
        }

        double along = Ils.AlongTrackNm(rwy, Position);
        if (!LocalizerCaptured && _orbit is null)
        {
            bool inbound = Math.Abs(Heading.ShortestDelta(HeadingDeg, rwy.CourseDeg)) <= 110; // 90° 切入也要能截獲
            if (inbound && Ils.InCaptureSector(rwy, Position))
            {
                // 進場圖：對準後還在下滑道上方，就自己降到圖上的高度、從上方穿過下滑道時接上；在下方的維持高度等下滑道下來。
                if (AltitudeFt > Ils.GlidepathFt(rwy, along) && ClearedAltitudeFt > rwy.InterceptAltFt)
                {
                    AssignedAltitudeFt = rwy.InterceptAltFt;
                    DescendingOnChart = true;
                }

                LocalizerCaptured = true;
                AssignedHeadingDeg = null;
                _hold = null;
                _forcedTurn = null;
                _nextIndex = _route.Count;
                ResetProcedureLatches();
            }
        }

        if (LocalizerCaptured && !GlideslopeCaptured && along > Ils.DecisionDistanceNm)
        {
            double delta = AltitudeFt - Ils.GlidepathFt(rwy, along);
            bool crossed = _previousGlidepathDelta is { } previous && Math.Sign(previous) != Math.Sign(delta);
            if (Math.Abs(delta) <= GlideslopeCaptureFt || crossed)
            {
                GlideslopeCaptured = true;
            }

            _previousGlidepathDelta = delta;
        }
    }

    private void StepLateral(double dt)
    {
        double targetHeading;
        if (LocalizerCaptured && ApproachRunway is { } rwy)
        {
            double correction = Ils.CrossTrackNm(rwy, Position) * LocGainDegPerNm;
            targetHeading = Heading.Normalize(rwy.CourseDeg - Math.Clamp(correction, -LocMaxCorrectionDeg, LocMaxCorrectionDeg));
        }
        else if (_orbit is var (direction, turned))
        {
            double step = Math.Min(TurnRateDegPerSec * dt, 360 - turned);
            HeadingDeg = Heading.Normalize(HeadingDeg + (direction == TurnDirection.Right ? step : -step));
            _orbit = turned + step >= 360 - 1e-9 ? null : (direction, turned + step);
            return;
        }
        else if (AssignedHeadingDeg is { } assigned)
        {
            targetHeading = assigned;
        }
        else if (_hold is { } hold)
        {
            targetHeading = HoldHeading(hold, dt);
        }
        else if (IsDeparture && DepartureRunway is { } dep && AltitudeFt < dep.ElevationFt + MinTurnHeightFt)
        {
            targetHeading = dep.CourseDeg;
        }
        else if (_nextIndex < _route.Count)
        {
            SequenceRoute();
            if (_nextIndex >= _route.Count)
            {
                // 程序飛完：維持目前航向，等管制員引導。
                AssignedHeadingDeg = HeadingDeg;
                targetHeading = HeadingDeg;
            }
            else
            {
                targetHeading = Toward(_route[_nextIndex].Pos);
            }
        }
        else
        {
            targetHeading = HeadingDeg;
        }

        double delta = Heading.ShortestDelta(HeadingDeg, targetHeading);
        if (_forcedTurn is { } forced)
        {
            // 指定反向大轉：剩下的轉角少於 180° 後，最短方向就是同一邊，交回一般邏輯。
            double forcedDelta = forced == TurnDirection.Right
                ? Heading.Normalize(targetHeading - HeadingDeg)
                : -Heading.Normalize(HeadingDeg - targetHeading);
            if (Math.Abs(forcedDelta) < 180)
            {
                _forcedTurn = null;
            }
            else
            {
                delta = forcedDelta;
            }
        }

        double maxTurn = TurnRateDegPerSec * dt;
        double turn = Math.Clamp(delta, -maxTurn, maxTurn);
        HeadingDeg = Heading.Normalize(HeadingDeg + turn);
    }

    /// <summary>等待航線：到航點後右轉出航，出航一分鐘後右轉回航點。回程直接對準航點飛，風和轉彎誤差都會自己修掉。</summary>
    private double HoldHeading(HoldState hold, double dt)
    {
        double outbound = Heading.Normalize(hold.InboundDeg + 180);
        switch (hold.Leg)
        {
            case HoldLeg.ToFix or HoldLeg.Inbound:
                double distance = Vec2.Distance(Position, hold.Fix);
                // 飛過航點：大致在入航方向上、航點已在身後。轉回航點的途中航點也在身後，那不算。
                bool passed = distance < 2 && Math.Abs(Heading.ShortestDelta(HeadingDeg, hold.InboundDeg)) < 90
                    && Math.Abs(Heading.ShortestDelta(HeadingDeg, Position.BearingTo(hold.Fix))) > 90;
                if (distance > 0.3 && !passed)
                {
                    return Toward(hold.Fix);
                }

                hold.Leg = HoldLeg.Outbound;
                hold.OutboundSec = 0;
                _forcedTurn = TurnDirection.Right;
                return outbound;
            default:
                if (Math.Abs(Heading.ShortestDelta(HeadingDeg, outbound)) < 5)
                {
                    hold.OutboundSec += dt;
                }

                if (hold.OutboundSec < HoldLegSec)
                {
                    return outbound;
                }

                hold.Leg = HoldLeg.Inbound;
                _forcedTurn = TurnDirection.Right;
                return Position.BearingTo(hold.Fix);
        }
    }

    /// <summary>
    /// 飛向航點的航向。航點在轉彎圓裡面時，一直朝它轉只會繞著它打轉，永遠到不了：
    /// 先維持航向飛出去，等轉得到了再轉回來，和飛行員或 FMS 的做法一樣。
    /// 要飛到航點離轉彎圓有一段餘裕才開始轉：剛好在圓上就轉，每一步都會掉回圓裡、又改直飛，結果繞著航點兜大圈。
    /// </summary>
    private double Toward(Vec2 fix)
    {
        double bearing = Position.BearingTo(fix);
        double side = Math.Sign(Heading.ShortestDelta(HeadingDeg, bearing));
        double radiusNm = GroundSpeedKt / 3600.0 / (TurnRateDegPerSec * Math.PI / 180.0);
        double fromCenter = Vec2.Distance(Position.Move(HeadingDeg + 90 * side, radiusNm), fix);
        _extending = side != 0 && fromCenter < radiusNm * (_extending ? ExtendMargin : 1);
        return _extending ? HeadingDeg : bearing;
    }

    /// <summary>接近航點時提前轉向下一段（轉彎提前量），飛過最後一個航點時結束程序。</summary>
    private void SequenceRoute()
    {
        var next = _route[_nextIndex];
        double distance = Vec2.Distance(Position, next.Pos);

        double lead = 0.2;
        if (_nextIndex + 1 < _route.Count)
        {
            double inbound = Position.BearingTo(next.Pos);
            double outbound = next.Pos.BearingTo(_route[_nextIndex + 1].Pos);
            double change = Math.Abs(Heading.ShortestDelta(inbound, outbound)) * Math.PI / 180.0;
            double turnRadiusNm = (GroundSpeedKt / 3600.0) / (TurnRateDegPerSec * Math.PI / 180.0);
            lead = Math.Max(lead, turnRadiusNm * Math.Tan(change / 2));
        }

        // 已經飛過航點（航點在身後）也要換下一段，避免繞回去。
        // 只算這一段曾經朝著航點飛過的：剛叫它直飛身後的航點，它要轉回去，不是當作飛過。
        double offNose = Math.Abs(Heading.ShortestDelta(HeadingDeg, Position.BearingTo(next.Pos)));
        if (offNose < 90)
        {
            _aheadIndex = _nextIndex;
        }

        bool passed = _aheadIndex == _nextIndex && offNose > 90 && distance < 2;
        if (distance <= lead || passed)
        {
            _nextIndex++;
        }
    }

    private void StepVertical(double dt)
    {
        double target = AssignedAltitudeFt ?? RouteAltitudeTarget();
        double rateFpm;
        if (GlideslopeCaptured && ApproachRunway is { } rwy)
        {
            target = Ils.GlidepathFt(rwy, Ils.AlongTrackNm(rwy, Position));
            rateFpm = 2500; // 下滑道上依地速調整下降率，不受一般下降率限制
        }
        else
        {
            rateFpm = target > AltitudeFt ? Type.ClimbFpm : MaxDescentFpm;
        }

        double diff = target - AltitudeFt;
        double maxChange = rateFpm / 60.0 * dt;
        double change = Math.Clamp(diff, -maxChange, maxChange);
        AltitudeFt += change;
        VerticalSpeedFpm = change / dt * 60.0;
    }

    /// <summary>
    /// 照程序下降：算出到下一個高度限制還有多遠，時間剛好夠時才開始下降，
    /// 讓飛機在限制高度通過航點，不會太早降到低空。
    /// </summary>
    private double RouteAltitudeTarget()
    {
        if (IsDeparture)
        {
            // 照 SID 爬升到頂高度；程序飛完或被引導時維持目前高度。
            return AssignedHeadingDeg is null && !RouteComplete ? Math.Max(AltitudeFt, LastRouteAltitude() ?? AltitudeFt) : AltitudeFt;
        }

        if (FindNextConstraint(p => p.AltFt) is not var (constraintAlt, distanceNm, index))
        {
            return LastRouteAltitude() ?? AltitudeFt;
        }

        if (AltitudeFt <= constraintAlt)
        {
            return AltitudeFt; // 程序只會讓飛機下降，不會自己爬升。
        }

        // 一旦開始朝這個限制下降就鎖定，一路降到底，不會降一下、平飛一下。
        // 同一點之前要減速的話，減速要在下降完之後平飛做（下降時減不了速），所以再提早這段時間。
        double minutesNeeded = (AltitudeFt - constraintAlt) / MaxDescentFpm;
        if (FindNextConstraint(p => p.SpeedKt) is var (constraintSpeed, _, speedIndex) && speedIndex <= index && IasKt > constraintSpeed)
        {
            minutesNeeded += (IasKt - constraintSpeed) / Type.DecelKtPerSec / 60.0;
        }
        double minutesToFix = distanceNm / GroundSpeedKt * 60.0;
        if (_descendingToIndex == index || minutesToFix <= minutesNeeded * 1.1 + 0.25)
        {
            _descendingToIndex = index;
            return constraintAlt;
        }

        return AltitudeFt;
    }

    private void StepSpeed(double dt)
    {
        // 五海浬內（管制員說了 until 4 miles 就是四海浬）飛行員自己減到進場速度，管制員指定的速度到此為止。
        bool shortFinal = LocalizerCaptured && ApproachRunway is { } rwy && Ils.AlongTrackNm(rwy, Position) <= SpeedReleaseNm;
        if (shortFinal)
        {
            AssignedSpeedKt = null;
        }

        // 截獲 LOC 後沒有速度指示，飛行員自己減到進場階段的速度（進場速度 + 30），不會一直維持高速。
        double target = shortFinal ? Type.ApproachSpeedKt
            : AssignedSpeedKt ?? (LocalizerCaptured ? Math.Min(IasKt, InitialApproachSpeedKt) : RouteSpeedTarget());
        if (AltitudeFt < 10000)
        {
            target = Math.Min(target, SpeedLimitBelow10000Kt);
        }

        if (_hold is not null && AssignedSpeedKt is null)
        {
            target = Math.Min(target, Math.Max(Type.MinSpeedKt, HoldingSpeedKt)); // 進等待自己減到等待速度
        }

        // 五邊上放襟翼、放輪子，減速比平飛快。下降中只能用下降剩下的能量減速。
        double decel = LevelDecelKtPerSec(shortFinal);
        if (VerticalSpeedFpm < 0)
        {
            decel = Math.Min(decel, Math.Max(0, EnergyBudgetKtPerSec - DescentCostKtPerSec(-VerticalSpeedFpm, TasKt)));
        }
        double diff = target - IasKt;
        double maxChange = (diff > 0 ? Type.AccelKtPerSec : decel) * dt;
        IasKt += Math.Clamp(diff, -maxChange, maxChange);
    }

    private double LevelDecelKtPerSec(bool shortFinal) =>
        shortFinal ? Math.Max(Type.DecelKtPerSec, LandingConfigDecelKtPerSec) : Type.DecelKtPerSec;

    /// <summary>現在的外形能消耗多少能量（換算成平飛減速率）。</summary>
    private double EnergyBudgetKtPerSec =>
        EnergyBudget(LocalizerCaptured, LocalizerCaptured && ApproachRunway is { } rwy && Ils.AlongTrackNm(rwy, Position) <= SpeedReleaseNm);

    private double EnergyBudget(bool localizerCaptured, bool shortFinal) =>
        shortFinal ? LandingConfigBudgetKtPerSec
            : Math.Max(Type.DecelKtPerSec * SpeedbrakeFactor, localizerCaptured ? ApproachConfigBudgetKtPerSec : 0);

    /// <summary>以這個下降率下降、維持速度要用掉的能量（kt/s）。</summary>
    private static double DescentCostKtPerSec(double descentFpm, double tasKt) => DecelKtPerSecPerRadian * descentFpm / (tasKt * FtPerMinPerKt);

    /// <summary>不加速能下降多快：機型的下降率，但不超過能量預算全拿去下降的下降率（越慢越受限）。</summary>
    private double MaxDescentFpm => MaxDescentFpmWith(EnergyBudgetKtPerSec, TasKt);

    private double MaxDescentFpmWith(double budget, double tasKt) => Math.Min(Type.DescentFpm, budget / DecelKtPerSecPerRadian * tasKt * FtPerMinPerKt);

    /// <summary>
    /// 飛行員心算（已對準 localizer 時）：從現在起全力下降追下滑道、追上後照常減速，到穩定檢查點（3 海浬）時
    /// 會是 "too high"、"too fast"，還是來得及（null）。指定速度照樣守到 5 海浬（說了 until 4 miles 就是 4）。
    /// 下滑道上方的飛機最低只降到 <paramref name="floorFt"/>：許可高度（現在的許可夠不夠），或管制員能給的最低高度（怎樣都辦不到嗎）。
    /// 用和實際飛行同一套能量公式，每步 0.05 海浬。太高留餘裕、寧可晚講（誤報會讓玩家把能落地的飛機帶出去重來）；
    /// 太快反過來寧可早講（誤報的代價只是玩家把速度改慢一點，2026-12-06 使用者）。
    /// </summary>
    internal string? PredictUnstableAtGate(double floorFt)
    {
        if (!LocalizerCaptured || ApproachRunway is not { } rwy)
        {
            return null;
        }

        const double stepNm = 0.05;
        double along = Ils.AlongTrackNm(rwy, Position);
        double alt = AltitudeFt, ias = IasKt;
        bool onGlideslope = GlideslopeCaptured;
        double releaseNm = SpeedReleaseNm;
        for (double x = along; x > Ils.StabilizationGateNm; x -= stepNm)
        {
            bool shortFinal = x <= releaseNm;
            double tas = ias * (1 + 0.02 * alt / 1000.0);
            double dt = stepNm / tas * 3600.0;
            double budget = EnergyBudget(true, shortFinal);
            double next = Ils.GlidepathFt(rwy, x - stepNm);
            double vs;
            if (onGlideslope)
            {
                vs = (alt - next) / dt * 60.0;
                alt = next;
            }
            else if (alt > next)
            {
                // 許可高度剛好在下滑道附近時，實際截獲差幾秒就是截不截得到：多給 100 呎，邊界上寧可不講。
                double floor = floorFt - UnstableMarginFt;
                vs = alt > floor ? MaxDescentFpmWith(budget, tas) : 0;
                alt = Math.Max(floor, alt - vs / 60.0 * dt);
                if (alt <= next + GlideslopeCaptureFt) // 和實際截獲一樣：貼近 30 呎內就算
                {
                    alt = next;
                    onGlideslope = true;
                }
            }
            else
            {
                vs = 0; // 在下滑道下方：平飛等下滑道下來
                onGlideslope = alt >= next - GlideslopeCaptureFt;
            }

            double target = shortFinal ? Type.ApproachSpeedKt : AssignedSpeedKt ?? Math.Min(ias, InitialApproachSpeedKt);
            double decel = Math.Min(LevelDecelKtPerSec(shortFinal), Math.Max(0, budget - DescentCostKtPerSec(vs, tas)));
            ias = Math.Max(Math.Min(ias, target), ias - decel * dt);
        }

        return !onGlideslope && alt > Ils.GlidepathFt(rwy, Ils.StabilizationGateNm) + UnstableMarginFt ? "too high"
            : ias > Type.ApproachSpeedKt + 20 - UnstableMarginKt ? "too fast"
            : null;
    }

    private const double GlideslopeCaptureFt = 30;
    private const double UnstableMarginFt = 100;
    private const double UnstableMarginKt = 3;

    /// <summary>照程序減速：在通過有速度限制的航點前減到該速度。</summary>
    private double RouteSpeedTarget()
    {
        if (IsDeparture)
        {
            return Math.Max(IasKt, DepartureSpeedKt); // 離場一路加速到 250 節（機型較慢就低一點）
        }

        if (FindNextConstraint(p => p.SpeedKt) is not var (constraintSpeed, distanceNm, index))
        {
            return IasKt;
        }

        if (IasKt <= constraintSpeed)
        {
            return IasKt;
        }

        // 和下降一樣，開始減速後就鎖定。
        double secondsNeeded = (IasKt - constraintSpeed) / Type.DecelKtPerSec;
        double secondsToFix = distanceNm / GroundSpeedKt * 3600.0;
        if (_slowingToIndex == index || secondsToFix <= secondsNeeded * 1.1 + 10)
        {
            _slowingToIndex = index;
            return constraintSpeed;
        }

        return IasKt;
    }

    /// <summary>沿航路找下一個有限制的航點，回傳限制值、沿航路的距離與航點索引。</summary>
    private (double Value, double DistanceNm, int Index)? FindNextConstraint(Func<RoutePoint, double?> select)
    {
        if (AssignedHeadingDeg is not null || _hold is not null)
        {
            return null;
        }

        double distance = 0;
        Vec2 from = Position;
        for (int i = _nextIndex; i < _route.Count; i++)
        {
            distance += Vec2.Distance(from, _route[i].Pos);
            from = _route[i].Pos;
            if (select(_route[i]) is { } value)
            {
                return (value, distance, i);
            }
        }

        return null;
    }

    internal double? LastRouteAltitude() => _route.LastOrDefault(p => p.AltFt is not null)?.AltFt;
}
