using AtcSim.Sim.Data;

namespace AtcSim.Sim;

public enum TrafficLevel { Light, Medium, Heavy }

/// <summary>
/// 交通量：平均多久來一架到場、一架離場。實際間隔在平均值的 60%–140% 之間取亂數。
/// 數值是暫定，待試玩調整。單跑道混合運轉實際上限約每小時 40 架次：輕 27、中 37、重 52，重量級刻意超過上限。
/// </summary>
public sealed record TrafficSettings(double ArrivalIntervalSec, double DepartureIntervalSec)
{
    /// <summary>等待點最多排幾架；滿了就晚點再來（現實中是地面管制擋在停機坪）。</summary>
    public const int MaxDepartureQueue = 5;

    public static TrafficSettings For(TrafficLevel level) => level switch
    {
        TrafficLevel.Light => new(240, 300),
        TrafficLevel.Medium => new(170, 220),
        _ => new(120, 160),
    };
}

/// <summary>
/// 不斷產生到場飛機，並在跑道頭的等待點產生離場飛機。用自己的亂數，不和飛行員共用；
/// 同樣的種子得到同樣的交通。
/// 到場飛機提早 <see cref="World.ArrivalNoticeSec"/> 排定（呼號、機型、到場程序、預計時間），進度條架上先出現預告條。
/// 排定只看時間和到場專用的亂數，所以玩家的指令（包括放不放離場機）不會改變之後來的到場飛機。
/// </summary>
internal sealed class TrafficGenerator
{

    /// <summary>入口附近有飛機時延後，免得新飛機一出現就和別人失隔。</summary>
    private const double EntryClearNm = 8;
    private const double EntryClearFt = 2000;
    private const double RetrySec = 20; // 離場隊伍滿了，多久後再試

    private readonly Random _rng;
    private readonly Random _arrivalRng;
    private readonly DataCatalog _catalog;
    private readonly AirportData _airport;
    private readonly TrafficSettings _settings;
    private readonly TrafficMix _mix;
    private readonly HashSet<string> _callsigns = new();
    private readonly List<(ExpectedArrival Flight, IReadOnlyList<RoutePoint> Route)> _planned = new();
    private readonly List<(ExpectedDeparture Flight, IReadOnlyList<RoutePoint> Route)> _taxiing = new();
    private double _nextArrivalSec;
    private double _nextDepartureSec;

    public TrafficGenerator(DataCatalog catalog, AirportData airport, TrafficSettings settings, int seed)
    {
        _catalog = catalog;
        _airport = airport;
        _settings = settings;
        _mix = airport.Traffic ?? throw new InvalidOperationException($"{airport.Icao} has no traffic mix in its airport data");
        _rng = new Random(unchecked(seed * 7919 + 17));
        _arrivalRng = new Random(unchecked(seed * 104729 + 31));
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

        var (flight, route) = _planned[due];
        _planned.RemoveAt(due);
        yield return World.CreateArrival(flight.Callsign, _catalog.SpokenCallsign(flight.Callsign), flight.Type, route, flight.Star);
    }

    private void PlanArrivals(double timeSec)
    {
        while (_nextArrivalSec <= timeSec + World.ArrivalNoticeSec)
        {
            var star = _airport.Stars[_arrivalRng.Next(_airport.Stars.Count)];
            var route = World.RouteOf(_airport, star);
            var (callsign, type) = NewFlight(_arrivalRng);
            _planned.Add((new ExpectedArrival(callsign, type, star.Name, route[0].Name, _nextArrivalSec), route));
            _nextArrivalSec += _settings.ArrivalIntervalSec * (0.6 + 0.8 * _arrivalRng.NextDouble());
        }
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
                _nextDepartureSec += _settings.DepartureIntervalSec * (0.6 + 0.8 * _rng.NextDouble());
            }
        }

        if (_taxiing.Count == 0 || _taxiing[0].Flight.DueSec > timeSec || runway is null)
        {
            return null;
        }

        var (flight, sidRoute) = _taxiing[0];
        _taxiing.RemoveAt(0);
        return Aircraft.Departure(flight.Callsign, flight.Type, runway, sidRoute, flight.Sid, _catalog.SpokenCallsign(flight.Callsign));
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
