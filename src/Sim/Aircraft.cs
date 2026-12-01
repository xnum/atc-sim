using AtcSim.Sim.Data;

namespace AtcSim.Sim;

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

    private const double GravityMps2 = 9.80665;
    private const double MpsPerKt = 0.514444;

    private readonly List<RoutePoint> _route;
    private int _nextIndex;
    private int _descendingToIndex = -1;
    private int _slowingToIndex = -1;
    private TurnDirection? _forcedTurn;

    public Aircraft(
        string callsign,
        AircraftType type,
        Vec2 position,
        double headingDeg,
        double altitudeFt,
        double iasKt,
        IReadOnlyList<RoutePoint>? route = null)
    {
        Callsign = callsign;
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

    public string Callsign { get; }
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

    public IReadOnlyList<RoutePoint> Route => _route;

    /// <summary>下一個要飛往的航點；不在程序上時為 null。</summary>
    public RoutePoint? NextFix => AssignedHeadingDeg is null && _nextIndex < _route.Count ? _route[_nextIndex] : null;

    /// <summary>恢復照程序飛時要直飛的航點：被引導離開時原本要去的那一點。程序已飛完則為 null。</summary>
    public RoutePoint? ResumeFix => _nextIndex < _route.Count ? _route[_nextIndex] : null;

    /// <summary>是否偏離程序：被雷達引導，或程序上的高度、速度被指定值取代。</summary>
    public bool IsOffProcedure => AssignedHeadingDeg is not null || AssignedAltitudeFt is not null || AssignedSpeedKt is not null;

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

    /// <summary>標籤上顯示的許可高度：指定高度，或程序上最後的高度限制。</summary>
    public double ClearedAltitudeFt => AssignedAltitudeFt ?? LastRouteAltitude() ?? AltitudeFt;

    /// <summary>
    /// 雷達引導會讓飛機離開程序，程序上的高度限制也隨之失效。
    /// 管制員沒給高度時，飛行員維持目前高度，不會自己繼續下降。
    /// </summary>
    internal void AssignHeading(double headingDeg, TurnDirection? turn = null)
    {
        AssignedHeadingDeg = Heading.Normalize(headingDeg);
        AssignedAltitudeFt ??= AltitudeFt;
        _forcedTurn = turn;
    }

    /// <summary>
    /// 直飛航點。航點在程序上：從該點接回程序，高度維持現有指令（被引導時鎖定的高度仍有效，
    /// 要恢復程序高度得另外說 resume）。航點不在程序上：飛到該點後維持航向，並鎖定目前高度。
    /// </summary>
    internal void ProceedDirect(string fixName, Vec2 pos)
    {
        int index = _route.FindIndex(_nextIndex, p => p.Name == fixName);
        if (index < 0)
        {
            _route.RemoveRange(_nextIndex, _route.Count - _nextIndex);
            _route.Add(new RoutePoint(fixName, pos, null, null));
            index = _route.Count - 1;
            AssignedAltitudeFt ??= AltitudeFt;
        }

        _nextIndex = index;
        AssignedHeadingDeg = null;
        _forcedTurn = null;
        ResetProcedureLatches();
    }

    /// <summary>恢復照程序飛：直飛 <see cref="ResumeFix"/>，程序上的高度、速度限制重新生效。</summary>
    internal void ResumeOwnNavigation()
    {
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
    }

    internal void AssignAltitude(double altitudeFt) => AssignedAltitudeFt = altitudeFt;

    internal void AssignSpeed(double speedKt) => AssignedSpeedKt = speedKt;

    internal void Step(double dt)
    {
        StepLateral(dt);
        StepVertical(dt);
        StepSpeed(dt);
        Position = Position.Move(HeadingDeg, GroundSpeedKt * dt / 3600.0);
    }

    private void StepLateral(double dt)
    {
        double targetHeading;
        if (AssignedHeadingDeg is { } assigned)
        {
            targetHeading = assigned;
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
                targetHeading = Position.BearingTo(_route[_nextIndex].Pos);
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
        bool passed = Math.Abs(Heading.ShortestDelta(HeadingDeg, Position.BearingTo(next.Pos))) > 90 && distance < 2;
        if (distance <= lead || passed)
        {
            _nextIndex++;
        }
    }

    private void StepVertical(double dt)
    {
        double target = AssignedAltitudeFt ?? RouteAltitudeTarget();
        double diff = target - AltitudeFt;
        double rateFpm = diff > 0 ? Type.ClimbFpm : Type.DescentFpm;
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
        if (FindNextConstraint(p => p.AltFt) is not var (constraintAlt, distanceNm, index))
        {
            return LastRouteAltitude() ?? AltitudeFt;
        }

        if (AltitudeFt <= constraintAlt)
        {
            return AltitudeFt; // 程序只會讓飛機下降，不會自己爬升。
        }

        // 一旦開始朝這個限制下降就鎖定，一路降到底，不會降一下、平飛一下。
        double minutesNeeded = (AltitudeFt - constraintAlt) / Type.DescentFpm;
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
        double target = AssignedSpeedKt ?? RouteSpeedTarget();
        if (AltitudeFt < 10000)
        {
            target = Math.Min(target, SpeedLimitBelow10000Kt);
        }

        double diff = target - IasKt;
        double maxChange = (diff > 0 ? Type.AccelKtPerSec : Type.DecelKtPerSec) * dt;
        IasKt += Math.Clamp(diff, -maxChange, maxChange);
    }

    /// <summary>照程序減速：在通過有速度限制的航點前減到該速度。</summary>
    private double RouteSpeedTarget()
    {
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
        if (AssignedHeadingDeg is not null)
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

    private double? LastRouteAltitude() => _route.LastOrDefault(p => p.AltFt is not null)?.AltFt;
}
