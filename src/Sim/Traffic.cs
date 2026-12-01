using AtcSim.Sim.Data;

namespace AtcSim.Sim;

public enum TrafficLevel { Light, Medium, Heavy }

/// <summary>
/// 交通量：平均多久來一架到場、一架離場。實際間隔在平均值的 60%–140% 之間取亂數。
/// 數值是暫定，待試玩調整。
/// </summary>
public sealed record TrafficSettings(double ArrivalIntervalSec, double DepartureIntervalSec)
{
    public static TrafficSettings For(TrafficLevel level) => level switch
    {
        TrafficLevel.Light => new(170, 240),
        TrafficLevel.Medium => new(120, 170),
        _ => new(85, 120),
    };
}

/// <summary>
/// 不斷產生到場飛機（之後也產生離場）。用自己的亂數，不和飛行員共用，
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

    public TrafficGenerator(DataCatalog catalog, AirportData airport, TrafficSettings settings, int seed)
    {
        _catalog = catalog;
        _airport = airport;
        _settings = settings;
        _rng = new Random(unchecked(seed * 7919 + 17));
        _nextArrivalSec = 5;
    }

    public IEnumerable<Aircraft> Spawn(double timeSec, IReadOnlyList<Aircraft> existing)
    {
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
