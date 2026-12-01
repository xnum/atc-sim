namespace AtcSim.Sim;

/// <summary>
/// 模擬世界。以固定時間步長推進，指令只在步長邊界生效，
/// 所以同樣的初始狀態加同樣的指令序列，不論畫面幀率如何切分時間，結果都相同。
/// </summary>
public sealed class World
{
    public const double TickSeconds = 0.25;

    // 吸收浮點累加誤差：1/60 秒累加 600 次會略小於 10 秒，不能因此少走一步。
    private const double Epsilon = 1e-9;

    private readonly List<Aircraft> _aircraft = new();
    private readonly Queue<Command> _pending = new();
    private double _accumulator;

    public long Tick { get; private set; }
    public IReadOnlyList<Aircraft> Aircraft => _aircraft;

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
        while (_pending.TryDequeue(out var command))
        {
            Apply(command);
        }

        foreach (var aircraft in _aircraft)
        {
            aircraft.Step(TickSeconds);
        }

        Tick++;
    }

    private void Apply(Command command)
    {
        var aircraft = _aircraft.Find(a => a.Callsign == command.Callsign)
            ?? throw new InvalidOperationException($"No aircraft with callsign {command.Callsign}");

        switch (command)
        {
            case AssignHeading c:
                aircraft.AssignHeading(c.HeadingDeg);
                break;
            default:
                throw new NotSupportedException($"Unhandled command {command.GetType().Name}");
        }
    }
}
