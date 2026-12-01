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
/// 不斷產生到場飛機，並在跑道頭的等待點產生離場飛機。用自己的亂數，不和飛行員共用，
/// 所以玩家的指令不會改變之後出現的飛機；同樣的種子得到同樣的交通。
/// </summary>
internal sealed class TrafficGenerator
{
    private static readonly string[] Airlines = { "KTR", "BLU", "NAV", "SKY", "ORC", "JDE" };
    private static readonly (string Type, double Weight)[] Mix = { ("B738", 0.55), ("AT72", 0.25), ("A333", 0.20) };

    /// <summary>入口附近有飛機時延後，免得新飛機一出現就和別人失隔。</summary>
    private const double EntryClearNm = 8;
    private const double EntryClearFt = 2000;
    private const double RetrySec = 20;

    private readonly Random _rng;
    private readonly DataCatalog _catalog;
    private readonly AirportData _airport;
    private readonly TrafficSettings _settings;
    private readonly HashSet<string> _callsigns = new();
    private double _nextArrivalSec;
    private double _nextDepartureSec;

    public TrafficGenerator(DataCatalog catalog, AirportData airport, TrafficSettings settings, int seed)
    {
        _catalog = catalog;
        _airport = airport;
        _settings = settings;
        _rng = new Random(unchecked(seed * 7919 + 17));
        _nextArrivalSec = 5;
        _nextDepartureSec = 60;
    }

    public IEnumerable<Aircraft> Spawn(double timeSec, IReadOnlyList<Aircraft> existing)
    {
        if (SpawnDeparture(timeSec, existing) is { } departure)
        {
            yield return departure;
        }

        if (timeSec < _nextArrivalSec)
        {
            yield break;
        }

        // 抽一條到場程序；入口有人就換一條，都有人就晚點再來。
        var stars = _airport.Stars.OrderBy(_ => _rng.Next()).ToList();
        var star = stars.FirstOrDefault(s => EntryIsClear(World.RouteOf(_airport, s)[0], existing));
        if (star is null)
        {
            _nextArrivalSec = timeSec + RetrySec;
            yield break;
        }

        _nextArrivalSec = timeSec + _settings.ArrivalIntervalSec * (0.6 + 0.8 * _rng.NextDouble());
        yield return World.CreateArrival(NewCallsign(), _catalog.AircraftTypes[PickType()], World.RouteOf(_airport, star));
    }

    private Aircraft? SpawnDeparture(double timeSec, IReadOnlyList<Aircraft> existing)
    {
        var runway = _airport.Runways.FirstOrDefault();
        var sids = runway is null ? new List<Sid>() : _airport.Departures.Where(s => s.Runway == runway.Id).ToList();
        if (timeSec < _nextDepartureSec || sids.Count == 0)
        {
            return null;
        }

        if (existing.Count(a => a.Phase == FlightPhase.Holding) >= TrafficSettings.MaxDepartureQueue)
        {
            _nextDepartureSec = timeSec + RetrySec;
            return null;
        }

        _nextDepartureSec = timeSec + _settings.DepartureIntervalSec * (0.6 + 0.8 * _rng.NextDouble());
        var sid = sids[_rng.Next(sids.Count)];
        var route = sid.Fixes.Select(f => new RoutePoint(f.Fix, _airport.Fixes.First(x => x.Name == f.Fix).Pos, f.AltFt, f.SpeedKt)).ToList();
        return Aircraft.Departure(NewCallsign(), _catalog.AircraftTypes[PickType()], runway!, route, sid.Name);
    }

    private static bool EntryIsClear(RoutePoint entry, IReadOnlyList<Aircraft> existing) =>
        !existing.Any(a => Vec2.Distance(a.Position, entry.Pos) < EntryClearNm
            && Math.Abs(a.AltitudeFt - entry.AltFt!.Value) < EntryClearFt);

    private string PickType()
    {
        double roll = _rng.NextDouble();
        foreach (var (type, weight) in Mix)
        {
            if ((roll -= weight) < 0)
            {
                return type;
            }
        }

        return Mix[^1].Type;
    }

    private string NewCallsign()
    {
        while (true)
        {
            string callsign = $"{Airlines[_rng.Next(Airlines.Length)]}{_rng.Next(100, 1000)}";
            if (_callsigns.Add(callsign))
            {
                return callsign;
            }
        }
    }
}
