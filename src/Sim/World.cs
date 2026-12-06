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

    /// <summary>離場飛機飛完 SID，或離機場超過這個距離，就交給區管。</summary>
    public const double HandoffRangeNm = 30;

    /// <summary>到場飛機出現前多久就知道它要來（進度條架上的預告條）。真實系統提早 15–30 分鐘印出進度條，遊戲縮短成 3 分鐘。</summary>
    public const double ArrivalNoticeSec = 180;

    /// <summary>離場飛機開始滑行到抵達等待點的時間（真實約 5–15 分鐘，遊戲縮短，和到場預告一樣）。</summary>
    public const double DepartureTaxiSec = 120;

    /// <summary>Heavy 起飛後，後面的 Medium / Light 要等這麼久才能開始滑跑（ICAO 起飛尾流間隔）。</summary>
    public const double DepartureWakeSec = 120;

    /// <summary>
    /// 不急的主動發話要等頻率安靜這麼久：一輪問答剛結束，管制員多半還有下一句要講（真實的飛行員會先聽一下再開口）。
    /// </summary>
    public const double RoutineCallGapSec = 3;

    /// <summary>五邊上這個距離內、已對準卻還沒拿到落地許可的飛機，管制員正要給它落地許可，不急的話先別講。</summary>
    public const double QuietFinalNm = 6;

    // 吸收浮點累加誤差：1/60 秒累加 600 次會略小於 10 秒，不能因此少走一步。
    private const double Epsilon = 1e-9;

    private readonly List<Aircraft> _aircraft = new();
    private readonly Queue<Command> _pending = new();
    private readonly List<IssuedCommand> _issued = new();
    private readonly Queue<ScheduledSpawn> _spawns;
    private readonly List<RadioMessage> _radio = new();
    private readonly List<SimEvent> _events = new();
    private readonly List<ChatterRecord> _chatter = new();
    private readonly Random _rng;
    private readonly PilotEnvironment _pilotEnv;
    private readonly TrafficGenerator? _traffic;
    private readonly List<string> _waitingToTransmit = new();
    private long _frequencyBusyUntil;
    private double _accumulator;
    /// <summary>每條跑道上一架開始起飛滑跑的飛機。平行跑道相距 760 公尺以上，起飛尾流各算各的（ICAO Doc 4444 5.8.3）。</summary>
    private readonly Dictionary<string, (long Tick, Aircraft Aircraft)> _lastTakeoff = new();

    // 正在緊急的飛機，各自帶著宣告當下已對準或在跑道上的到場機（它們比緊急機先落地不算插隊）。
    // 隨機的緊急同時最多一架；油量不足是管制員造成的，可以和別的同時發生。
    private readonly List<(Aircraft Aircraft, HashSet<string> Ahead)> _emergencies = new();

    /// <summary>沒給飛行員參數時，飛行員立即複誦、立即執行、永遠正確。</summary>
    public World(AirportData? airport = null, PilotModel? pilot = null, int seed = 0)
        : this(airport, Array.Empty<ScheduledSpawn>(), pilot ?? PilotModel.Instant, seed)
    {
    }

    private World(AirportData? airport, IEnumerable<ScheduledSpawn> spawns, PilotModel pilot, int seed, TrafficGenerator? traffic = null, TrafficLevel? level = null)
    {
        _traffic = traffic;
        _level = level;
        Airport = airport;
        PilotModel = pilot;
        Seed = seed;
        Weather = airport?.Runways.FirstOrDefault() is { } runway ? new Weather(seed, runway.CourseDeg) : null;
        _rng = new Random(seed);
        _spawns = new Queue<ScheduledSpawn>(spawns.OrderBy(s => s.Tick));
        _pilotEnv = new PilotEnvironment(pilot, _rng, FixPosition, FindRunway, IsRunwayOccupied, IsThresholdOccupied, OnRadio, _events.Add,
            tick => tick >= _frequencyBusyUntil, FrequencyFree, RoutineCallAllowed, airport?.Name ?? "", Weather,
            LandingNumber, cs => _aircraft.FirstOrDefault(a => a.Callsign == cs), ApproachRoute, ChatterAllowed,
            (tick, a, chatter) => _chatter.Add(new ChatterRecord(tick, a.Callsign, chatter.Id)), ExpectedRunway);
    }

    public AirportData? Airport { get; }

    /// <summary>風、QNH、ATIS（只用在通話與畫面，不影響飛行）。沒有機場的測試世界沒有天氣。</summary>
    public Weather? Weather { get; }
    public PilotModel PilotModel { get; }
    public int Seed { get; }
    public long Tick { get; private set; }
    public double TimeSeconds => Tick * TickSeconds;
    public IReadOnlyList<Aircraft> Aircraft => _aircraft;

    /// <summary>無線電上說過的每一句話，依時間排列。</summary>
    public IReadOnlyList<RadioMessage> Radio => _radio;

    /// <summary>現在正在講的那一句；頻率空著為 null。</summary>
    public RadioMessage? OnFrequency => _radio.Count > 0 && _radio[^1].EndTick > Tick ? _radio[^1] : null;

    /// <summary>管制員講完了、還在等這架複誦（頻率留給它）；沒有為 null。</summary>
    public string? AwaitingReadback => _aircraft.FirstOrDefault(a => a.Pilot.AwaitingReadback)?.Callsign;

    /// <summary>管制員按了送出、還在等頻率空出來的飛機，依送出順序。</summary>
    public IReadOnlyList<string> WaitingToTransmit => _waitingToTransmit;

    /// <summary>飛行員講過的非例行通話（<see cref="Sim.Chatter"/>），依時間排列。</summary>
    public IReadOnlyList<ChatterRecord> Chatter => _chatter;

    /// <summary>發生過的事件（落地、重飛、失隔……），依時間排列。</summary>
    public IReadOnlyList<SimEvent> Events => _events;

    /// <summary>
    /// 玩家下過的每一個指令，在下指令的當下記錄（不是生效時）。暫停時下的指令也看得到，
    /// 教學靠它判斷玩家做了什麼，不必等模擬推進。
    /// </summary>
    public IReadOnlyList<IssuedCommand> Issued => _issued;

    public SeparationMonitor Separation { get; } = new();

    /// <summary>
    /// <see cref="ArrivalNoticeSec"/> 內會出現的到場飛機，依預計時間排列。過了預計時間還在這裡 = 入口有人，正在等。
    /// </summary>
    public IReadOnlyList<ExpectedArrival> ExpectedArrivals =>
        _spawns.Select(s => new ExpectedArrival(s.Callsign, s.Type, s.Star, s.Route[0].Name, s.Tick * TickSeconds))
            .Concat(_traffic?.Planned ?? Enumerable.Empty<ExpectedArrival>())
            .Where(e => e.DueSec - TimeSeconds <= ArrivalNoticeSec)
            .OrderBy(e => e.DueSec)
            .ToList();

    /// <summary>滑行中、還沒到等待點的離場飛機，依到達時間排列。</summary>
    public IReadOnlyList<ExpectedDeparture> TaxiingDepartures => _traffic?.Taxiing.ToList() ?? new List<ExpectedDeparture>();

    /// <summary>
    /// Heavy 開始起飛滑跑後，Medium / Light 還要等幾秒才能開始滑跑（<see cref="DepartureWakeSec"/>）；不用等為 0。
    /// 從 Heavy 開始滑跑算到下一架開始滑跑，和記尾流間隔不足用的是同一個時間。離場進度條的碼錶就是這個。
    /// </summary>
    public double DepartureWakeWaitSec(Runway runway) =>
        _lastTakeoff.TryGetValue(runway.Id, out var last) && last.Aircraft.Type.Wake == WakeCategory.Heavy
            ? Math.Max(0, DepartureWakeSec - (Tick - last.Tick) * TickSeconds)
            : 0;

    /// <summary>
    /// 五邊間隔標記：每架已截獲 LOC 的到場機後方，下一架（到場進度條上同一條跑道的下一架，玩家排過就照玩家的）最近能到哪裡。
    /// 間隔取 3 海浬雷達隔離和尾流間隔較大的那個，標在延長線上；後機超過這條線就是太近了。
    /// 真實雷達也有類似的工具（例如希斯洛的時間尾流間隔標記）。只畫位置，不判斷夠不夠。
    /// </summary>
    public IReadOnlyList<FinalSpacingMarker> FinalSpacingMarkers()
    {
        var order = ArrivalOrder().Where(a => a.OnRunway is null).ToList();
        var markers = new List<FinalSpacingMarker>();
        for (int i = 0; i + 1 < order.Count; i++)
        {
            var leader = order[i];
            if (!leader.LocalizerCaptured || leader.ApproachRunway is not { } rwy
                || order.Skip(i + 1).FirstOrDefault(a => ExpectedRunway(a)?.Id == rwy.Id) is not { } follower)
            {
                continue;
            }

            double wake = SeparationMonitor.WakeMinimumNm(leader.Type.Wake, follower.Type.Wake) ?? 0;
            double minimum = Math.Max(SeparationMonitor.LateralNm, wake);
            markers.Add(new FinalSpacingMarker(leader.Callsign, follower.Callsign, rwy,
                Ils.AlongTrackNm(rwy, leader.Position) + minimum, minimum, wake > SeparationMonitor.LateralNm));
        }

        return markers;
    }

    /// <summary>
    /// 到場進度條的順序，最上面是下一架落地的。
    /// 多跑道時各跑道混在同一張表上，依各自要落的跑道（<see cref="ExpectedRunway"/>）量距離；「下一架」看同一條跑道的。
    /// 自動排序：跑道上和已對準 localizer 的排前面，依離跑道頭的距離；其他依直線距離。
    /// 直線距離不是還要飛的距離（三邊上的飛機離跑道近、卻還要飛很久），所以已對準的一律排在還沒對準的前面。
    /// 玩家在進度條上拖過順序（<see cref="SetArrivalSequence"/>）就照玩家排的：排過的照順序，
    /// 之後才進來的接在最後（彼此照自動排序），就像新印出的進度條插在架子最下面。
    /// 只有還沒對準的照玩家排：跑道上和已對準 localizer 的在五邊上超不了車，一律照實際位置排在最前面，
    /// 不然間隔標記量的「下一架」和扣分看的「真的跟在後面的那架」會是不同架。
    /// </summary>
    public IReadOnlyList<Aircraft> ArrivalOrder()
    {
        var auto = _aircraft
            .Where(a => !a.IsDeparture)
            .OrderBy(a => a.OnRunway is null && !a.LocalizerCaptured)
            .ThenBy(a => ExpectedRunway(a) is { } rwy ? Vec2.Distance(a.Position, rwy.Threshold) : a.Position.Length)
            .ToList();
        if (_arrivalSequence is null)
        {
            return auto;
        }

        var byCallsign = auto.ToDictionary(a => a.Callsign);
        var established = auto.TakeWhile(a => a.OnRunway is not null || a.LocalizerCaptured).ToList();
        var planned = _arrivalSequence.Select(c => byCallsign[c]).Where(a => !established.Contains(a));
        return established
            .Concat(planned)
            .Concat(auto.Skip(established.Count).Where(a => !_arrivalSequence.Contains(a.Callsign)))
            .ToList();
    }

    private List<string>? _arrivalSequence;

    /// <summary>到場順序是玩家排的（不是自動排序）。</summary>
    public bool ArrivalSequenceIsManual => _arrivalSequence is not null;

    /// <summary>
    /// 玩家在到場進度條上排的落地順序（真實的進度條架上，順序本身就是進場計畫）。null = 回到自動排序。
    /// 只改進度條和五邊間隔標記認定的「下一架」，不改飛機怎麼飛；已對準的照實際位置，見 <see cref="ArrivalOrder"/>。
    /// </summary>
    public void SetArrivalSequence(IEnumerable<string>? callsigns)
    {
        // 只收還在的飛機（畫面上的回波最多晚 4 秒）；記下來，存檔重播時在同一步重排一次。
        _arrivalSequence = callsigns?.Where(c => _aircraft.Exists(a => a.Callsign == c)).ToList();
        _sequences.Add(new SavedSequence(Tick, _arrivalSequence?.ToList()));
    }

    private readonly List<SavedSequence> _sequences = new();

    /// <summary>目前分數，由事件算出。</summary>
    public int Score => Scoring.Total(_events);

    /// <summary>機場的第一條跑道。單跑道機場就是那一條；多跑道時看每架自己的 <see cref="ExpectedRunway"/>。</summary>
    public Runway? ActiveRunway => Airport?.Runways.FirstOrDefault();

    /// <summary>
    /// 這架用、或預計用哪條跑道：離場機是起飛的跑道；到場機是許可了（或剛說了）哪條 ILS，
    /// 中斷進場、重飛後還是最後許可的那條，沒許可過就照到場程序的跑道。
    /// </summary>
    public Runway? ExpectedRunway(Aircraft a) =>
        a.DepartureRunway ?? a.ApproachRunway
        ?? (a.Pilot.Approach?.Commanded is { } said ? FindRunway(said) : null)
        ?? a.LastApproachRunway
        ?? (Airport?.Stars.FirstOrDefault(s => s.Name == a.Procedure) is { } star ? Airport.RunwayOf(star) : null)
        ?? ActiveRunway;

    /// <summary>到場進度條上，同一條跑道的到場機裡排第幾（1 起算）。</summary>
    private int LandingNumber(Aircraft a)
    {
        var rwy = ExpectedRunway(a);
        var order = ArrivalOrder().Where(o => ExpectedRunway(o)?.Id == rwy?.Id).ToList();
        return order.Contains(a) ? order.IndexOf(a) + 1 : 1;
    }

    /// <summary>跑道上有沒有別的飛機（落地滑跑、進跑道、起飛滑跑中）。</summary>
    public bool IsRunwayOccupied(Runway runway, Aircraft? except = null) =>
        _aircraft.Any(a => a != except && a.OnRunway?.Id == runway.Id);

    /// <summary>跑道頭有沒有別架在進跑道或對正等待（含中止起飛後停在跑道上的）。</summary>
    public bool IsThresholdOccupied(Runway runway, Aircraft? except = null) =>
        _aircraft.Any(a => a != except && a.OnRunway?.Id == runway.Id && a.Phase is FlightPhase.LiningUp or FlightPhase.LinedUp);

    /// <summary>
    /// 對正等待的飛機能不能開始滑跑：只看前方。落地滑跑、剛離地、或在跑道上比自己更前面的飛機都擋路；
    /// 在自己後面進跑道或對正等待的不擋，否則中止起飛的前機和後面等待的飛機會互等。
    /// </summary>
    private bool IsRunwayAheadOccupied(Runway runway, Aircraft self)
    {
        double mine = -Ils.AlongTrackNm(runway, self.Position);
        return _aircraft.Any(a => a != self && a.OnRunway?.Id == runway.Id
            && (a.Phase is FlightPhase.Rollout or FlightPhase.Airborne || -Ils.AlongTrackNm(runway, a.Position) > mine + 0.01));
    }

    /// <summary>依情境建立世界：飛機會在指定時間出現在到場程序的第一個航點。</summary>
    public static World FromScenario(DataCatalog catalog, string scenarioName, int seed = 0, PilotModel? pilot = null)
    {
        var scenario = catalog.Scenarios[scenarioName];
        var airport = catalog.Airports[scenario.Airport];
        var stars = airport.Stars.ToDictionary(s => s.Name);

        var spawns = scenario.Spawns.Select(s => new ScheduledSpawn(
            (long)Math.Round(s.AtSec / TickSeconds),
            s.Callsign,
            catalog.SpokenCallsign(s.Callsign),
            catalog.AircraftTypes[s.Type],
            s.Star,
            RouteOf(airport, stars[s.Star])));

        return new World(airport, spawns, pilot ?? catalog.Pilot, seed);
    }

    /// <summary>不斷產生交通的世界，這是正式的玩法；情境（FromScenario）留給除錯與測試。</summary>
    public static World WithTraffic(DataCatalog catalog, string airportIcao, TrafficLevel level, int seed, PilotModel? pilot = null)
    {
        var airport = catalog.Airports[airportIcao];
        return new World(airport, Array.Empty<ScheduledSpawn>(), pilot ?? catalog.Pilot, seed,
            new TrafficGenerator(catalog, airport, TrafficSettings.For(level), seed), level);
    }

    private readonly TrafficLevel? _level;

    /// <summary>
    /// 存檔：只存怎麼開局（機場、交通量、種子、飛行員參數）和玩家每一個輸入與當時的步數，不存飛機狀態。
    /// 模擬是確定的，載入時從頭重播一次就回到同一個世界（<see cref="Load"/>）。只有交通產生器開的局（正式玩法）能存。
    /// </summary>
    public SaveGame Save()
    {
        if (_level is not { } level || Airport is null)
        {
            throw new InvalidOperationException("only games started with WithTraffic can be saved");
        }

        return new SaveGame(SaveGame.CurrentVersion, Airport.Icao, level, Seed, PilotModel, Tick,
            _issued.Select(i => new SavedCommand(i.Tick, i.Command)).ToList(), _sequences.ToList(), Fingerprint());
    }

    /// <summary>
    /// 重播存檔回到存檔那一步。<see cref="LoadedGame.Diverged"/>：重播出來的世界和存檔時不一樣——
    /// 存檔之後模擬規則或資料改過（例如更新了遊戲），同樣的輸入走出不同的結果。
    /// </summary>
    public static LoadedGame Load(DataCatalog catalog, SaveGame save)
    {
        if (save.Version != SaveGame.CurrentVersion)
        {
            throw new InvalidDataException($"save format {save.Version}, expected {SaveGame.CurrentVersion}");
        }

        var world = WithTraffic(catalog, save.Airport, save.Level, save.Seed, save.Pilot);
        int command = 0;
        int sequence = 0;
        while (true)
        {
            // 暫停時下的指令也記在當時那一步，和原本一樣在那一步開始時生效。
            for (; command < save.Commands.Count && save.Commands[command].Tick <= world.Tick; command++)
            {
                world.Issue(save.Commands[command].Command);
            }

            for (; sequence < save.Sequences.Count && save.Sequences[sequence].Tick <= world.Tick; sequence++)
            {
                world.SetArrivalSequence(save.Sequences[sequence].Callsigns);
            }

            if (world.Tick >= save.Tick)
            {
                break;
            }

            world.Step();
        }

        return new LoadedGame(world, world.Fingerprint() != save.Fingerprint);
    }

    /// <summary>比對重播結果用：步數、分數、事件與通話數、每架飛機的位置、高度、速度、航向、階段。</summary>
    public string Fingerprint() =>
        $"{Tick} {Score} {_events.Count} {_radio.Count} " + string.Join(" ", _aircraft.Select(a =>
            FormattableString.Invariant($"{a.Callsign}:{a.Position.X:F3},{a.Position.Y:F3},{a.AltitudeFt:F0},{a.IasKt:F0},{a.HeadingDeg:F0},{a.Phase}")));

    internal static IReadOnlyList<RoutePoint> RouteOf(AirportData airport, Star star) =>
        star.Fixes.Select(f => new RoutePoint(f.Fix, airport.Fixes.First(x => x.Name == f.Fix).Pos, f.AltFt, f.SpeedKt)).ToList();

    /// <summary>到場飛機在程序第一個航點出現，用該點的高度與速度，朝第二個航點飛。</summary>
    internal static Aircraft CreateArrival(string callsign, string spokenCallsign, AircraftType type, IReadOnlyList<RoutePoint> route, string star)
    {
        // 程序上的速度是上限：ATR72 的最大速度就是 250 節，不會照入口的 250 飛。
        var entry = route[0];
        double speedKt = Math.Min(entry.SpeedKt!.Value, type.MaxSpeedKt - Sim.Aircraft.VmoMarginKt);
        return new Aircraft(callsign, type, entry.Pos, entry.Pos.BearingTo(route[1].Pos), entry.AltFt!.Value, speedKt, route, spokenCallsign)
        {
            Procedure = star,
            ChecksIn = true,
        };
    }

    public void Add(Aircraft aircraft) => _aircraft.Add(aircraft);

    /// <summary>
    /// 讓這架在下一步宣告緊急。交通產生器自己會排；這是給情境、測試和除錯參數用的入口，條件一樣：
    /// 空中的到場機、還沒對準 localizer、沒有別架正在緊急，否則不宣告。
    /// </summary>
    public void DeclareEmergency(string callsign, EmergencyReason reason)
    {
        if (_aircraft.Find(a => a.Callsign == callsign) is { } aircraft)
        {
            aircraft.PlannedEmergency = (Tick, reason);
        }
    }

    /// <summary>讓這架下一次進場因為天氣之類的原因自己重飛（不扣分）。交通產生器自己會排；這是給測試和除錯參數用的入口。</summary>
    public void PlanGoAround(string callsign, RandomGoAroundReason reason)
    {
        if (_aircraft.Find(a => a.Callsign == callsign) is { } aircraft)
        {
            aircraft.PlannedGoAround = reason;
        }
    }

    /// <summary>讓這架在 atSec 之後、到了那一段就講這句非例行通話。交通產生器自己會排；這是給測試和除錯參數用的入口。</summary>
    public void PlanChatter(string callsign, ChatterEvent chatter, double atSec = 0)
    {
        if (_aircraft.Find(a => a.Callsign == callsign) is { } aircraft)
        {
            aircraft.PlannedChatter = (chatter, (long)Math.Round(atSec / TickSeconds));
        }
    }

    /// <summary>讓這架有機會時要求直飛四邊點。交通產生器自己會排；這是給測試用的入口。</summary>
    public void PlanDirectRequest(string callsign)
    {
        if (_aircraft.Find(a => a.Callsign == callsign) is { } aircraft)
        {
            aircraft.PlannedDirectRequest = true;
        }
    }

    /// <summary>
    /// 設定這架的油量預算（模擬秒數）：到 <paramref name="minimumFuelAtSec"/> 喊 MINIMUM FUEL，到 <paramref name="maydayAtSec"/> 喊 MAYDAY FUEL。
    /// 交通產生器自己會給；這是給測試和除錯參數用的入口。
    /// </summary>
    public void SetFuel(string callsign, double minimumFuelAtSec, double maydayAtSec)
    {
        if (_aircraft.Find(a => a.Callsign == callsign) is { } aircraft)
        {
            aircraft.Fuel = ((long)Math.Round(minimumFuelAtSec / TickSeconds), (long)Math.Round(maydayAtSec / TickSeconds));
        }
    }

    public void Issue(Command command)
    {
        _issued.Add(new IssuedCommand(Tick, command));
        _pending.Enqueue(command);
    }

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
            _aircraft.Add(CreateArrival(spawn.Callsign, spawn.SpokenCallsign, spawn.Type, spawn.Route, spawn.Star));
        }

        if (_traffic is not null)
        {
            _aircraft.AddRange(_traffic.Spawn(TimeSeconds, _aircraft).ToList());
        }

        while (_pending.TryDequeue(out var command))
        {
            Apply(command);
        }

        DeclareDueEmergencies();

        // 頻率一次只能一個人講。空出來時的順序：欠著的複誦（頻率本來就留給它）、
        // 飛行員自己的通報（重飛）、管制員排隊的指令（先送出的先講）、飛行員主動發話。
        int eventsBefore = _events.Count;
        foreach (var aircraft in _aircraft)
        {
            aircraft.Pilot.SayAnnouncements(Tick, _pilotEnv);
        }

        TransmitNext();

        foreach (var aircraft in _aircraft)
        {
            aircraft.Pilot.Step(Tick, _pilotEnv);
        }

        // 重飛那一刻還在跑道上的（剛離地的離場機、還在滑跑的）：之後和重飛的那架貼在一起，是同一件事。
        // 平行跑道上的也是：另一條跑道上的、剛從那裡起飛的、對準那條跑道五邊的，靠的是重飛航向分開 30° 以上（ICAO Doc 4444 6.7.3），
        // 不是 3 海浬或 1000 呎；一樣在拉開之前、最多兩分鐘不算失隔。
        foreach (var e in _events.Skip(eventsBefore).Where(e => e.Kind == SimEventKind.GoAround).ToList())
        {
            var rwy = _aircraft.FirstOrDefault(a => a.Callsign == e.Callsign) is { } goAround ? ExpectedRunway(goAround) : null;
            foreach (var other in _aircraft.Where(a => a.Callsign != e.Callsign))
            {
                bool sameRunway = other.OnRunway is not null && other.OnRunway.Id == rwy?.Id;
                bool parallel = ExpectedRunway(other)?.Id != rwy?.Id
                    && (other.OnRunway is not null || other.LocalizerCaptured || SeparationMonitor.InRunwayEnvironment(other));
                if (sameRunway || parallel)
                {
                    Separation.GoAroundOver(Tick, e.Callsign, other.Callsign);
                }
            }
        }

        foreach (var aircraft in _aircraft)
        {
            var before = aircraft.Phase;
            aircraft.Step(TickSeconds, IsRunwayAheadOccupied);
            if (before == FlightPhase.LinedUp && aircraft.Phase == FlightPhase.TakeoffRoll)
            {
                CheckDepartureWake(aircraft);
            }
        }

        foreach (var aircraft in _aircraft)
        {
            if (aircraft.Vacated)
            {
                _events.Add(new SimEvent(Tick, SimEventKind.Landed, aircraft.Callsign));
                // 自己也在緊急的不算插隊：兩架都要優先，先落哪一架是管制員的判斷。
                foreach (var (em, ahead) in aircraft is { IsDeparture: false, Emergency: null } ? _emergencies : new())
                {
                    if (!ahead.Contains(aircraft.Callsign))
                    {
                        _events.Add(new SimEvent(Tick, SimEventKind.EmergencyDelayed, em.Callsign, aircraft.Callsign));
                    }
                }
            }
            else if (aircraft.Position.Length > RemovalRangeNm && !aircraft.HandedOff)
            {
                _events.Add(new SimEvent(Tick, SimEventKind.LeftAirspace, aircraft.Callsign));
            }
            else if (aircraft is { IsDeparture: true, HandedOff: false, Phase: FlightPhase.Airborne }
                && (aircraft.RouteComplete || aircraft.Position.Length > HandoffRangeNm))
            {
                aircraft.HandedOff = true; // 交給區管後就不在我們的頻道上，指令不再生效
                _events.Add(new SimEvent(Tick, SimEventKind.Departed, aircraft.Callsign));
            }
        }

        _aircraft.RemoveAll(a => a.Vacated || a.Position.Length > RemovalRangeNm);
        // 落地離開的從玩家的順序拿掉：之後同一個呼號再來是另一個航班，不該回到舊位置。
        // 在這裡拿、不在讀順序時拿：讀的時機跟著畫面走，存檔重播時沒有畫面。
        _arrivalSequence?.RemoveAll(c => !_aircraft.Exists(a => a.Callsign == c));
        _emergencies.RemoveAll(e => !_aircraft.Contains(e.Aircraft));

        Separation.Update(Tick, _aircraft, _events.Add);
        Tick++;
    }

    /// <summary>
    /// 緊急宣告與油量通報。都只在空中、還沒對準 localizer、還沒緊急的到場機身上發生：快落地的飛機沒有什麼要管制員處理的。
    /// 隨機的緊急時間到了卻不能宣告（或已經有別架在緊急）就取消，不延後。
    /// 油量是狀態，不是一次性的：已對準的先不喊，重飛後還是會喊。
    /// </summary>
    private void DeclareDueEmergencies()
    {
        if (ActiveRunway is not { } rwy)
        {
            return;
        }

        foreach (var aircraft in _aircraft)
        {
            bool canDeclare = aircraft is { IsDeparture: false, HandedOff: false, Phase: FlightPhase.Airborne, LocalizerCaptured: false, Emergency: null };
            if (aircraft.PlannedEmergency is var (tick, reason) && tick <= Tick)
            {
                aircraft.PlannedEmergency = null;
                if (canDeclare && _emergencies.Count == 0)
                {
                    Declare(aircraft, reason, ExpectedRunway(aircraft) ?? rwy);
                    continue;
                }
            }

            if (canDeclare && aircraft.Fuel is var (minimumFuelTick, maydayTick))
            {
                if (Tick >= maydayTick)
                {
                    Declare(aircraft, EmergencyReason.Fuel, ExpectedRunway(aircraft) ?? rwy);
                }
                else if (Tick >= minimumFuelTick && !aircraft.MinimumFuel)
                {
                    aircraft.Pilot.DeclareMinimumFuel(Tick, _pilotEnv);
                }
            }
        }
    }

    private void Declare(Aircraft aircraft, EmergencyReason reason, Runway rwy)
    {
        var ahead = _aircraft.Where(a => !a.IsDeparture && (a.LocalizerCaptured || a.OnRunway is not null)).Select(a => a.Callsign).ToHashSet();
        _emergencies.Add((aircraft, ahead));
        aircraft.Pilot.DeclareEmergency(reason, rwy.Id, Tick, _pilotEnv);
    }

    /// <summary>開始起飛滑跑時，前一架起飛的是 Heavy、這架是 Medium / Light，且不到兩分鐘，就是尾流間隔不足。</summary>
    private void CheckDepartureWake(Aircraft aircraft)
    {
        string runway = aircraft.DepartureRunway!.Id;
        if (_lastTakeoff.TryGetValue(runway, out var last) && last.Aircraft is var leader && leader != aircraft
            && leader.Type.Wake == WakeCategory.Heavy && aircraft.Type.Wake != WakeCategory.Heavy
            && (Tick - last.Tick) * TickSeconds < DepartureWakeSec)
        {
            _events.Add(new SimEvent(Tick, SimEventKind.WakeViolation, aircraft.Callsign, leader.Callsign, "2min"));
        }

        _lastTakeoff[runway] = (Tick, aircraft);
    }

    private void Apply(Command command)
    {
        // 畫面看到的是最多 4 秒前的雷達回波，玩家可能點到剛落地或剛離開的飛機：安靜略過。
        // 已交給區管的飛機不在頻道上，也一樣略過。
        if (_aircraft.Find(a => a.Callsign == command.Callsign) is not { HandedOff: false } aircraft)
        {
            return;
        }

        switch (command)
        {
            case Transmit or ProceedDirect or HoldAt or Orbit or ResumeOwnNavigation or ClearedApproach or ClearedToLand or ContinueApproach or GoAround or AcknowledgeCheckIn or LineUpBehind
                or LineUpAndWait or ClearedForTakeoff or CancelTakeoff:
                aircraft.Pilot.Queue(command, Tick, _pilotEnv);
                if (!_waitingToTransmit.Contains(aircraft.Callsign))
                {
                    _waitingToTransmit.Add(aircraft.Callsign);
                }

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

    /// <summary>頻率空著就把下一架排隊的指令講出去。飛機已經不在頻道上（落地、交接）就略過。</summary>
    private void TransmitNext()
    {
        while (_waitingToTransmit.Count > 0 && FrequencyFree(Tick))
        {
            string callsign = _waitingToTransmit[0];
            _waitingToTransmit.RemoveAt(0);
            if (_aircraft.Find(a => a.Callsign == callsign) is not { } aircraft || !aircraft.Pilot.HasQueued)
            {
                continue;
            }

            if (aircraft.HandedOff)
            {
                aircraft.Pilot.DropQueued();
                continue;
            }

            aircraft.Pilot.Transmit(Tick, _pilotEnv);
        }
    }

    /// <summary>現在頻率上沒人在講、沒人欠著複誦，也沒有排隊等著講的指令或通報：一段通話講完了。</summary>
    public bool FrequencyIdle => FrequencyFree(Tick) && _waitingToTransmit.Count == 0 && !_aircraft.Any(a => a.Pilot.HasAnnouncements);

    /// <summary>沒人在講，也沒有人欠著複誦。</summary>
    private bool FrequencyFree(long tick) => tick >= _frequencyBusyUntil && !_aircraft.Any(a => a.Pilot.AwaitingReadback);

    private bool RoutineCallAllowed(long tick) =>
        FrequencyFree(tick)
        && (_radio.Count == 0 || tick >= _frequencyBusyUntil + (long)Math.Round(RoutineCallGapSec / TickSeconds))
        && !_aircraft.Any(a => a is { IsDeparture: false, Phase: FlightPhase.Airborne, LocalizerCaptured: true, LandingCleared: false, ApproachRunway: { } rwy }
            && Ils.AlongTrackNm(rwy, a.Position) <= QuietFinalNm);

    /// <summary>閒聊和不急的主動發話一樣等頻率安靜，另外離上一次閒聊（不論哪一架）要隔 <see cref="Sim.Chatter.MinGapSec"/>。</summary>
    private bool ChatterAllowed(long tick) =>
        RoutineCallAllowed(tick) && (_chatter.Count == 0 || (tick - _chatter[^1].Tick) * TickSeconds >= Sim.Chatter.MinGapSec);

    private void OnRadio(RadioMessage message)
    {
        _radio.Add(message);
        _frequencyBusyUntil = Math.Max(_frequencyBusyUntil, message.EndTick);
    }

    private Vec2? FixPosition(string name) => Airport?.Fixes.FirstOrDefault(f => f.Name == name)?.Pos;

    /// <summary>這條到場程序接到這條跑道的公告進場路線：從哪個航點接、接下來飛哪些點。程序落的是別條跑道就沒有。</summary>
    private (string From, IReadOnlyList<RoutePoint> Points)? ApproachRoute(string star, string runway) =>
        Airport?.Stars.FirstOrDefault(s => s.Name == star) is { Approach: { Count: > 0 } approach } s && Airport.RunwayOf(s)?.Id == runway
            ? (s.Fixes[^1].Fix, approach.Select(f => new RoutePoint(f.Fix, FixPosition(f.Fix)!.Value, f.AltFt, f.SpeedKt)).ToList())
            : null;

    /// <summary>依編號找跑道；null 表示使用中的跑道。</summary>
    private Runway? FindRunway(string? id) => id is null ? ActiveRunway : Airport?.Runways.FirstOrDefault(r => r.Id == id);

    private sealed record ScheduledSpawn(long Tick, string Callsign, string SpokenCallsign, AircraftType Type, string Star, IReadOnlyList<RoutePoint> Route);
}

/// <summary>第 <paramref name="Tick"/> 步，<paramref name="Callsign"/> 講了 <paramref name="Id"/> 這種非例行通話。</summary>
public sealed record ChatterRecord(long Tick, string Callsign, string Id);

/// <summary>一個下過的指令與當時的步數。</summary>
public sealed record IssuedCommand(long Tick, Command Command);

/// <summary>排定要來、還沒出現的到場飛機：從 <paramref name="EntryFix"/>（<paramref name="Star"/> 的第一個點）進入，預計 <paramref name="DueSec"/> 出現。</summary>
public sealed record ExpectedArrival(string Callsign, AircraftType Type, string Star, string EntryFix, double DueSec);

public sealed record ExpectedDeparture(string Callsign, AircraftType Type, string Sid, double DueSec, string Runway);

/// <summary>五邊間隔標記：<paramref name="AlongNm"/> 是延長線上離跑道頭的海浬；<paramref name="Wake"/> 表示是尾流間隔（比 3 海浬大）。</summary>
public sealed record FinalSpacingMarker(string Leader, string Follower, Runway Runway, double AlongNm, double MinimumNm, bool Wake);
