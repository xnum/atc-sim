using AtcSim.Sim.Data;

namespace AtcSim.Sim;

public enum TrafficLevel { Light, Medium, Heavy }

/// <summary>
/// 交通量。輕：固定平均多久來一架到場、一架離場（<see cref="ArrivalIntervalSec"/>、<see cref="DepartureIntervalSec"/>），給熟悉操作用。
/// 中、重：照機場資料裡真實的每小時班表（<see cref="HourlyFlights"/>）從 <see cref="ScheduleStartHour"/> 點開始，
/// 加快 <see cref="ScheduleSpeedup"/> 倍播放：有尖峰、有空檔，到場和離場的高峰錯開。
/// 兩種都是一架接一架，間隔在平均值的 60%–140% 之間取亂數。數值暫定，見 design.md「交通與計分」。
/// </summary>
public sealed record TrafficSettings(
    double ArrivalIntervalSec = 0,
    double DepartureIntervalSec = 0,
    double ScheduleStartHour = 0,
    double ScheduleSpeedup = 0)
{
    public bool FollowsSchedule => ScheduleSpeedup > 0;

    /// <summary>等待點最多排幾架；滿了就晚點再來（現實中是地面管制擋在停機坪）。</summary>
    public const int MaxDepartureQueue = 5;

    /// <summary>
    /// 每架到場機宣告緊急的機率（暫定）。真實約每 1600 次落地 1 次（Charlotte 機場 2017 年，含 PAN）；
    /// 和隨機重飛（<see cref="RandomGoAround.Chance"/>）一樣照真實比例放大 50 倍（2026-12-04 使用者選的），
    /// 中等交通量每小時約 0.6 次。照真實機率玩七十幾個小時才遇到一次。
    /// 進來後 <see cref="EmergencyMinDelaySec"/>–<see cref="EmergencyMaxDelaySec"/> 秒宣告，那時多半還在 25–35 海浬外。
    /// </summary>
    public const double EmergencyChance = 50.0 / 1600;
    public const double EmergencyMinDelaySec = 60;
    public const double EmergencyMaxDelaySec = 240;

    /// <summary>
    /// 油量預算（暫定）：從進來起還能飛幾分鐘就要宣告 MAYDAY FUEL；剩 <see cref="MinimumFuelLeadMin"/> 分鐘時先喊 MINIMUM FUEL。
    /// 大部分很寬（60 分鐘），<see cref="TightFuelChance"/> 的飛機只有 35–45 分鐘，約在進來後 20–30 分鐘喊 MINIMUM FUEL。
    /// 對照：不排序的規則機器人帶的到場機，進來到落地中位數約 16 分鐘，最慢約 35 分鐘（2026-12-04 量）。
    /// </summary>
    public const double RoomyFuelMin = 60;
    public const double TightFuelChance = 0.25;
    public const double TightFuelMinMin = 35;
    public const double TightFuelMaxMin = 45;
    public const double MinimumFuelLeadMin = 15;

    /// <summary>
    /// 有機會就要求直飛四邊點、少飛一段的機率（暫定）。每架都抽，但只有直飛真的能少飛不少的程序才會開口，
    /// 見 <see cref="Pilot.ShortcutMinSavingNm"/>（ZKES 目前只有 HOLMA1A）。
    /// </summary>
    public const double DirectRequestChance = 0.5;

    /// <summary>
    /// 每架飛機有這個機率在我們的頻率上講一句非例行通話（data/chatter.json，見 <see cref="Chatter"/>）。暫定：
    /// 真實的頻率上每幾架就有一架多講點什麼（ATCO2 航空公司電台的句子裡約兩成是問候、道別、感謝）。
    /// </summary>
    public const double ChatterChance = 0.3;

    /// <summary>空中閒聊（<see cref="ChatterPhase.Descent"/>）在進來後這段時間內隨機挑一刻；其他階段到了就講。</summary>
    public const double ChatterMinDelaySec = 30;
    public const double ChatterMaxDelaySec = 480;

    public static TrafficSettings For(TrafficLevel level) => level switch
    {
        TrafficLevel.Light => new(ArrivalIntervalSec: 240, DepartureIntervalSec: 300),
        TrafficLevel.Medium => new(ScheduleStartHour: 13, ScheduleSpeedup: 1.8),
        _ => new(ScheduleStartHour: 13, ScheduleSpeedup: 2.2),
    };
}

/// <summary>
/// 不斷產生到場飛機，並在跑道頭的等待點產生離場飛機。用自己的亂數，不和飛行員共用；
/// 同樣的種子得到同樣的交通。
/// 到場飛機提早 <see cref="World.ArrivalNoticeSec"/> 排定（呼號、機型、到場程序、預計時間），進度條架上先出現預告條。
/// 排定只看時間和到場專用的亂數，所以玩家的指令（包括放不放離場機）不會改變之後來的到場飛機。
/// 哪一架會宣告緊急、油量預算多少、第一次進場會不會因天氣重飛，也在排定時決定，各用自己的亂數：加了這些，同一個種子的交通不變。
/// </summary>
internal sealed class TrafficGenerator
{

    /// <summary>入口附近有飛機時延後，免得新飛機一出現就和別人失隔。</summary>
    private const double EntryClearNm = 8;
    private const double EntryClearFt = 2000;
    private const double RetrySec = 20; // 離場隊伍滿了，多久後再試

    private readonly Random _rng;
    private readonly Random _arrivalRng;
    private readonly Random _emergencyRng;
    private readonly Random _fuelRng;
    private readonly Random _goAroundRng;
    private readonly Random _directRng;
    private readonly Random _arrivalChatterRng;
    private readonly Random _departureChatterRng;
    private readonly IReadOnlyList<ChatterEvent> _arrivalChatter;
    private readonly IReadOnlyList<ChatterEvent> _departureChatter;
    private readonly DataCatalog _catalog;
    private readonly AirportData _airport;
    private readonly TrafficSettings _settings;
    private readonly TrafficMix _mix;
    private readonly HashSet<string> _callsigns = new();
    private readonly List<(ExpectedArrival Flight, IReadOnlyList<RoutePoint> Route, (double DelaySec, EmergencyReason Reason)? Emergency, double FuelMin, RandomGoAroundReason? GoAround, bool RequestsDirect)> _planned = new();
    private readonly List<(ExpectedDeparture Flight, IReadOnlyList<RoutePoint> Route)> _taxiing = new();
    private double _nextArrivalSec;
    private double _nextDepartureSec;

    public TrafficGenerator(DataCatalog catalog, AirportData airport, TrafficSettings settings, int seed)
    {
        _catalog = catalog;
        _airport = airport;
        _settings = settings;
        _mix = airport.Traffic ?? throw new InvalidOperationException($"{airport.Icao} has no traffic mix in its airport data");
        if (settings.FollowsSchedule && _mix.Schedule is null)
        {
            throw new InvalidOperationException($"{airport.Icao} has no hourly schedule in its airport data");
        }

        _rng = new Random(unchecked(seed * 7919 + 17));
        _arrivalRng = new Random(unchecked(seed * 104729 + 31));
        _emergencyRng = new Random(unchecked(seed * 15485863 + 43));
        _fuelRng = new Random(unchecked(seed * 32452843 + 59));
        _goAroundRng = new Random(unchecked(seed * 49979687 + 71));
        _directRng = new Random(unchecked(seed * 67867967 + 83)); // 新的一條：加了它，其他幾條抽到的和以前一樣
        // 到場、離場各一條：離場機什麼時候滑出來看等待點排多長（玩家放行得快不快），不能牽動到場機抽到的。
        _arrivalChatterRng = new Random(unchecked(seed * 86028121 + 97));
        _departureChatterRng = new Random(unchecked(seed * 104395301 + 101));
        _arrivalChatter = catalog.Chatter.Where(c => !c.IsDeparture).ToList();
        _departureChatter = catalog.Chatter.Where(c => c.IsDeparture).ToList();
        _nextArrivalSec = 5;
        _nextDepartureSec = 60;
    }

    /// <summary>已排定、還沒出現的到場飛機，依預計時間排列。</summary>
    public IEnumerable<ExpectedArrival> Planned => _planned.Select(p => p.Flight);

    /// <summary>滑行中、還沒到等待點的離場飛機，依到達時間排列。</summary>
    public IEnumerable<ExpectedDeparture> Taxiing => _taxiing.Select(t => t.Flight);

    public IEnumerable<Aircraft> Spawn(double timeSec, IReadOnlyList<Aircraft> existing)
    {
        if (SpawnDeparture(timeSec, existing) is { } departure)
        {
            yield return departure;
        }

        PlanArrivals(timeSec);

        // 到了預計時間、入口也沒人的第一架進來，一次一架。入口有人就原地等（現實中是區管讓它等），
        // 不換程序：預告條已經寫了它從哪裡來。後面入口沒人的照常進來。
        int due = _planned.FindIndex(p => p.Flight.DueSec <= timeSec && EntryIsClear(p.Route[0], existing));
        if (due < 0)
        {
            yield break;
        }

        var (flight, route, emergency, fuelMin, goAround, requestsDirect) = _planned[due];
        _planned.RemoveAt(due);
        var arrival = World.CreateArrival(flight.Callsign, _catalog.SpokenCallsign(flight.Callsign), flight.Type, route, flight.Star);
        if (emergency is var (delaySec, reason))
        {
            arrival.PlannedEmergency = ((long)Math.Round((timeSec + delaySec) / World.TickSeconds), reason);
        }

        // 從真的進來時算：入口有人、晚進來的不會因為在區管那邊等而少油（那段不歸玩家管）。
        long Tick(double min) => (long)Math.Round((timeSec + min * 60) / World.TickSeconds);
        arrival.Fuel = (Tick(fuelMin - TrafficSettings.MinimumFuelLeadMin), Tick(fuelMin));
        arrival.PlannedGoAround = goAround;
        arrival.PlannedDirectRequest = requestsDirect;
        arrival.PlannedChatter = PlanChatter(_arrivalChatter, _arrivalChatterRng, timeSec);

        yield return arrival;
    }

    private void PlanArrivals(double timeSec)
    {
        while (_nextArrivalSec <= timeSec + World.ArrivalNoticeSec)
        {
            var star = _airport.Stars[_arrivalRng.Next(_airport.Stars.Count)];
            var route = World.RouteOf(_airport, star);
            var (callsign, type) = NewFlight(_arrivalRng);
            _planned.Add((new ExpectedArrival(callsign, type, star.Name, route[0].Name, _nextArrivalSec), route, PlanEmergency(), PlanFuel(), PlanGoAround(),
                _directRng.NextDouble() < TrafficSettings.DirectRequestChance));
            _nextArrivalSec = Next(_nextArrivalSec, _settings.ArrivalIntervalSec, h => h.Arrivals, _arrivalRng);
        }
    }

    /// <summary>
    /// 下一架的時間：平均間隔乘上 60%–140%。照班表時「平均間隔」隨鐘點變：從 fromSec 往後累積班表的班次（每小時班次 × 加快倍數），
    /// 累積到抽到的 0.6–1.4 架就是下一架，所以跨過尖峰和空檔的交界也照比例。兩種都只抽一次亂數。
    /// </summary>
    private double Next(double fromSec, double intervalSec, Func<HourlyFlights, int> count, Random rng)
    {
        double share = 0.6 + 0.8 * rng.NextDouble();
        if (!_settings.FollowsSchedule)
        {
            return fromSec + intervalSec * share;
        }

        // 驗證保證一天裡至少有一班，所以最多累積一整天就停。
        const double StepSec = 1;
        double t = fromSec;
        for (double flights = 0; flights < share; t += StepSec)
        {
            flights += count(ScheduleHour(t)) * _settings.ScheduleSpeedup * StepSec / 3600;
        }

        return t;
    }

    /// <summary>遊戲時間 timeSec 對到班表上的哪個鐘點：從開始的鐘點起加快播放，過了午夜接回 0 點。</summary>
    private HourlyFlights ScheduleHour(double timeSec)
    {
        double clock = _settings.ScheduleStartHour + timeSec * _settings.ScheduleSpeedup / 3600;
        return _mix.Schedule![(int)Math.Floor(clock) % 24];
    }

    /// <summary>每架都抽同樣多次，這一架有沒有緊急不影響後面幾架的抽法。</summary>
    private (double DelaySec, EmergencyReason Reason)? PlanEmergency()
    {
        bool declares = _emergencyRng.NextDouble() < TrafficSettings.EmergencyChance;
        double delay = TrafficSettings.EmergencyMinDelaySec
            + _emergencyRng.NextDouble() * (TrafficSettings.EmergencyMaxDelaySec - TrafficSettings.EmergencyMinDelaySec);
        var reason = RandomReasons[_emergencyRng.Next(RandomReasons.Length)];
        return declares ? (delay, reason) : null;
    }

    /// <summary>亂數抽得到的原因。油量不足不在這裡：那是油量預算用完的結果。</summary>
    private static readonly EmergencyReason[] RandomReasons = { EmergencyReason.SmokeInCabin, EmergencyReason.Medical, EmergencyReason.FuelLeak };

    /// <summary>每架都抽同樣多次。兩種原因各半：找不到可靠的原因分布，EVAIR 只說天氣是重飛的主要原因之一。</summary>
    private RandomGoAroundReason? PlanGoAround()
    {
        bool goesAround = _goAroundRng.NextDouble() < RandomGoAround.Chance;
        var reason = _goAroundRng.Next(2) == 0 ? RandomGoAroundReason.Windshear : RandomGoAroundReason.RunwayNotInSight;
        return goesAround ? reason : null;
    }

    /// <summary>每架都抽同樣多次。</summary>
    private double PlanFuel()
    {
        bool tight = _fuelRng.NextDouble() < TrafficSettings.TightFuelChance;
        double tightMin = TrafficSettings.TightFuelMinMin + _fuelRng.NextDouble() * (TrafficSettings.TightFuelMaxMin - TrafficSettings.TightFuelMinMin);
        return tight ? tightMin : TrafficSettings.RoomyFuelMin;
    }

    /// <summary>
    /// 離場飛機先開始滑行（進度條架上出現滑行中的預告條），<see cref="World.DepartureTaxiSec"/> 後到等待點、進入頻道，
    /// 到了才喊 ready。原本一出現就在等待點喊 ready（2026-12-03 使用者回報「一出現就在喊著要走」）。
    /// </summary>
    private Aircraft? SpawnDeparture(double timeSec, IReadOnlyList<Aircraft> existing)
    {
        var runway = _airport.Runways.FirstOrDefault();
        var sids = runway is null ? new List<Sid>() : _airport.Departures.Where(s => s.Runway == runway.Id).ToList();
        if (sids.Count > 0 && timeSec >= _nextDepartureSec - World.DepartureTaxiSec)
        {
            // 等待點加上滑行中的已經排滿：晚點再開始滑行（現實中是地面管制擋在停機坪）。
            if (existing.Count(a => a.Phase == FlightPhase.Holding) + _taxiing.Count >= TrafficSettings.MaxDepartureQueue)
            {
                _nextDepartureSec = timeSec + World.DepartureTaxiSec + RetrySec;
            }
            else
            {
                var sid = sids[_rng.Next(sids.Count)];
                var route = sid.Fixes.Select(f => new RoutePoint(f.Fix, _airport.Fixes.First(x => x.Name == f.Fix).Pos, f.AltFt, f.SpeedKt)).ToList();
                var (callsign, type) = NewFlight(_rng);
                _taxiing.Add((new ExpectedDeparture(callsign, type, sid.Name, Math.Max(_nextDepartureSec, timeSec)), route));
                _nextDepartureSec = Next(_nextDepartureSec, _settings.DepartureIntervalSec, h => h.Departures, _rng);
            }
        }

        if (_taxiing.Count == 0 || _taxiing[0].Flight.DueSec > timeSec || runway is null)
        {
            return null;
        }

        var (flight, sidRoute) = _taxiing[0];
        _taxiing.RemoveAt(0);
        var departure = Aircraft.Departure(flight.Callsign, flight.Type, runway, sidRoute, flight.Sid, _catalog.SpokenCallsign(flight.Callsign));
        departure.PlannedChatter = PlanChatter(_departureChatter, _departureChatterRng, timeSec);
        return departure;
    }

    /// <summary>
    /// 這架要不要講一句非例行通話、講哪一句（依 <see cref="ChatterEvent.Weight"/>）、空中閒聊在什麼時候。
    /// 每架都抽同樣多次，用自己的亂數：加了這個，交通和其他隨機事件抽到的和以前一樣。
    /// </summary>
    private static (ChatterEvent Event, long Tick)? PlanChatter(IReadOnlyList<ChatterEvent> events, Random rng, double timeSec)
    {
        if (events.Count == 0)
        {
            return null; // 一句都沒有就不抽：測試拿空的清單比對，抓得到誤用別條亂數
        }

        bool chats = rng.NextDouble() < TrafficSettings.ChatterChance;
        double roll = rng.NextDouble() * events.Sum(c => c.Weight);
        double delay = TrafficSettings.ChatterMinDelaySec
            + rng.NextDouble() * (TrafficSettings.ChatterMaxDelaySec - TrafficSettings.ChatterMinDelaySec);
        if (!chats)
        {
            return null;
        }

        var picked = events[^1];
        foreach (var c in events)
        {
            if ((roll -= c.Weight) < 0)
            {
                picked = c;
                break;
            }
        }

        double at = picked.Phase == ChatterPhase.Descent ? timeSec + delay : timeSec;
        return (picked, (long)Math.Round(at / World.TickSeconds));
    }

    private static bool EntryIsClear(RoutePoint entry, IReadOnlyList<Aircraft> existing) =>
        !existing.Any(a => Vec2.Distance(a.Position, entry.Pos) < EntryClearNm
            && Math.Abs(a.AltitudeFt - entry.AltFt!.Value) < EntryClearFt);

    private string PickType(Random rng)
    {
        double roll = rng.NextDouble() * _mix.Types.Sum(s => s.Weight);
        foreach (var share in _mix.Types)
        {
            if ((roll -= share.Weight) < 0)
            {
                return share.Type;
            }
        }

        return _mix.Types[^1].Type;
    }

    /// <summary>先依機場的機型比重抽機型，再從有飛這座機場、也有這個機型的航空公司裡抽一家：比例不變，也不會出現長榮的 737。</summary>
    private (string Callsign, AircraftType Type) NewFlight(Random rng)
    {
        string type = PickType(rng);
        var operators = _mix.Airlines.Select(a => _catalog.Airlines[a]).Where(a => a.Fleet.Contains(type)).ToList();

        while (true)
        {
            string callsign = $"{operators[rng.Next(operators.Count)].Icao}{rng.Next(100, 1000)}";
            if (_callsigns.Add(callsign))
            {
                return (callsign, _catalog.AircraftTypes[type]);
            }
        }
    }
}
