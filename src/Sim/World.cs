using AtcSim.Sim.Data;

namespace AtcSim.Sim;

/// <summary>
/// 模擬世界。以固定時間步長推進，指令只在步長邊界生效，
/// 所以同樣的初始狀態加同樣的指令序列，不論畫面幀率如何切分時間，結果都相同。
/// </summary>
public sealed class World
{
    public const double TickSeconds = 0.25;

    /// <summary>飛出這個距離（以機場為中心）就離開模擬範圍。</summary>
    public const double RemovalRangeNm = 60;

    // 吸收浮點累加誤差：1/60 秒累加 600 次會略小於 10 秒，不能因此少走一步。
    private const double Epsilon = 1e-9;

    private readonly List<Aircraft> _aircraft = new();
    private readonly Queue<Command> _pending = new();
    private readonly Queue<ScheduledSpawn> _spawns;
    private readonly List<RadioMessage> _radio = new();
    private readonly Random _rng;
    private double _accumulator;

    /// <summary>沒給飛行員參數時，飛行員立即複誦、立即執行、永遠正確。</summary>
    public World(AirportData? airport = null, PilotModel? pilot = null, int seed = 0)
        : this(airport, Array.Empty<ScheduledSpawn>(), pilot ?? PilotModel.Instant, seed)
    {
    }

    private World(AirportData? airport, IEnumerable<ScheduledSpawn> spawns, PilotModel pilot, int seed)
    {
        Airport = airport;
        PilotModel = pilot;
        Seed = seed;
        _rng = new Random(seed);
        _spawns = new Queue<ScheduledSpawn>(spawns.OrderBy(s => s.Tick));
    }

    public AirportData? Airport { get; }
    public PilotModel PilotModel { get; }
    public int Seed { get; }
    public long Tick { get; private set; }
    public double TimeSeconds => Tick * TickSeconds;
    public IReadOnlyList<Aircraft> Aircraft => _aircraft;

    /// <summary>無線電上說過的每一句話，依時間排列。</summary>
    public IReadOnlyList<RadioMessage> Radio => _radio;

    /// <summary>依情境建立世界：飛機會在指定時間出現在到場程序的第一個航點。</summary>
    public static World FromScenario(DataCatalog catalog, string scenarioName, int seed = 0, PilotModel? pilot = null)
    {
        var scenario = catalog.Scenarios[scenarioName];
        var airport = catalog.Airports[scenario.Airport];
        var fixes = airport.Fixes.ToDictionary(f => f.Name, f => f.Pos);
        var stars = airport.Stars.ToDictionary(s => s.Name);

        var spawns = scenario.Spawns.Select(s => new ScheduledSpawn(
            (long)Math.Round(s.AtSec / TickSeconds),
            s.Callsign,
            catalog.AircraftTypes[s.Type],
            stars[s.Star].Fixes.Select(f => new RoutePoint(f.Fix, fixes[f.Fix], f.AltFt, f.SpeedKt)).ToList()));

        return new World(airport, spawns, pilot ?? catalog.Pilot, seed);
    }

    public void Add(Aircraft aircraft) => _aircraft.Add(aircraft);

    public void Issue(Command command) => _pending.Enqueue(command);

    /// <summary>推進真實經過的秒數；不足一個步長的部分留到下次。</summary>
    public void Advance(double seconds)
    {
        _accumulator += seconds;
        while (_accumulator >= TickSeconds - Epsilon)
        {
            _accumulator -= TickSeconds;
            Step();
        }
    }

    private void Step()
    {
        while (_spawns.TryPeek(out var spawn) && spawn.Tick <= Tick)
        {
            _spawns.Dequeue();
            _aircraft.Add(spawn.Create());
        }

        while (_pending.TryDequeue(out var command))
        {
            Apply(command);
        }

        foreach (var aircraft in _aircraft)
        {
            aircraft.Pilot.Step(Tick, _radio.Add);
        }

        foreach (var aircraft in _aircraft)
        {
            aircraft.Step(TickSeconds);
        }

        _aircraft.RemoveAll(a => a.Position.Length > RemovalRangeNm);
        Tick++;
    }

    private void Apply(Command command)
    {
        var aircraft = _aircraft.Find(a => a.Callsign == command.Callsign)
            ?? throw new InvalidOperationException($"No aircraft with callsign {command.Callsign}");

        switch (command)
        {
            case Transmit or ProceedDirect or ResumeOwnNavigation:
                aircraft.Pilot.Receive(command, Tick, PilotModel, _rng, FixPosition, _radio.Add);
                break;
            case AssignHeading c:
                aircraft.AssignHeading(c.HeadingDeg, c.Turn);
                break;
            case AssignAltitude c:
                aircraft.AssignAltitude(c.AltitudeFt);
                break;
            case AssignSpeed c:
                aircraft.AssignSpeed(c.SpeedKt);
                break;
            default:
                throw new NotSupportedException($"Unhandled command {command.GetType().Name}");
        }
    }

    private Vec2? FixPosition(string name) => Airport?.Fixes.FirstOrDefault(f => f.Name == name)?.Pos;

    private sealed record ScheduledSpawn(long Tick, string Callsign, AircraftType Type, IReadOnlyList<RoutePoint> Route)
    {
        public Aircraft Create()
        {
            var entry = Route[0];
            return new Aircraft(
                Callsign,
                Type,
                entry.Pos,
                entry.Pos.BearingTo(Route[1].Pos),
                entry.AltFt!.Value,
                entry.SpeedKt!.Value,
                Route);
        }
    }
}
