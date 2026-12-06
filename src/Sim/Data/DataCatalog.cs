using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AtcSim.Sim.Data;

/// <summary>
/// 機型、航空公司、機場、情境資料。資料檔放在 repo 的 data/，以內嵌資源打包進 Sim，
/// 所以測試與 Godot 讀的是同一份。載入時就驗證引用關係，資料打錯字會立刻失敗。
/// </summary>
public sealed class DataCatalog
{
    private const string ResourcePrefix = "AtcSim.Data.";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    private DataCatalog(
        IReadOnlyDictionary<string, AircraftType> aircraftTypes,
        IReadOnlyDictionary<string, AirportData> airports,
        IReadOnlyDictionary<string, Scenario> scenarios,
        PilotModel pilot,
        IReadOnlyDictionary<string, Airline> airlines,
        IReadOnlyList<ChatterEvent> chatter)
    {
        Chatter = chatter;
        AircraftTypes = aircraftTypes;
        Airlines = airlines;
        Airports = airports;
        Scenarios = scenarios;
        Pilot = pilot;
    }

    public IReadOnlyDictionary<string, AircraftType> AircraftTypes { get; }
    public IReadOnlyDictionary<string, AirportData> Airports { get; }
    public IReadOnlyDictionary<string, Scenario> Scenarios { get; }
    public PilotModel Pilot { get; }
    public IReadOnlyDictionary<string, Airline> Airlines { get; }

    /// <summary>隨機的非例行通話（data/chatter.json）。</summary>
    public IReadOnlyList<ChatterEvent> Chatter { get; }

    /// <summary>
    /// 無線電上怎麼唸這個呼號：已知航空公司唸通話代號加航班號（CAL101 → Dynasty 101），
    /// 其他（測試用的呼號）照寫的唸。
    /// </summary>
    public string SpokenCallsign(string callsign) =>
        callsign.Length > 3 && Airlines.TryGetValue(callsign[..3], out var airline)
            ? $"{airline.Telephony} {callsign[3..]}"
            : callsign;

    public static DataCatalog LoadEmbedded()
    {
        var assembly = typeof(DataCatalog).Assembly;
        string Read(string name)
        {
            using var stream = assembly.GetManifestResourceStream(name)
                ?? throw new InvalidDataException($"Missing embedded resource {name}");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        IEnumerable<string> ReadAll(string folder) => assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith(ResourcePrefix + folder + "/", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(Read);

        return Load(Read(ResourcePrefix + "aircraft-types.json"), ReadAll("airports"), ReadAll("scenarios"),
            Read(ResourcePrefix + "pilot.json"), Read(ResourcePrefix + "airlines.json"), Read(ResourcePrefix + "chatter.json"));
    }

    /// <summary>沒給飛行員參數時用 <see cref="PilotModel.Instant"/>。</summary>
    public static DataCatalog Load(
        string aircraftTypesJson,
        IEnumerable<string> airportJsons,
        IEnumerable<string> scenarioJsons,
        string? pilotJson = null,
        string? airlinesJson = null,
        string? chatterJson = null)
    {
        var types = Deserialize<List<AircraftType>>(aircraftTypesJson).ToDictionary(t => t.Icao);
        var airports = airportJsons.Select(Deserialize<AirportData>).ToDictionary(a => a.Icao);
        var scenarios = scenarioJsons.Select(Deserialize<Scenario>).ToDictionary(s => s.Name);
        var pilot = pilotJson is null ? PilotModel.Instant : Deserialize<PilotModel>(pilotJson);
        var airlines = airlinesJson is null ? new Dictionary<string, Airline>() : Deserialize<List<Airline>>(airlinesJson).ToDictionary(a => a.Icao);
        var chatter = chatterJson is null ? new List<ChatterEvent>() : Deserialize<List<ChatterEvent>>(chatterJson);

        var errors = new List<string>();
        foreach (var type in types.Values.Where(t => t.MinSpeedKt >= t.MaxSpeedKt))
        {
            errors.Add($"Aircraft type {type.Icao}: minSpeedKt must be below maxSpeedKt");
        }

        if (pilot.ReadbackDelayMinSec < 0 || pilot.ReadbackDelayMinSec > pilot.ReadbackDelayMaxSec
            || pilot.ExecutionDelayMinSec < 0 || pilot.ExecutionDelayMinSec > pilot.ExecutionDelayMaxSec)
        {
            errors.Add("Pilot model: delays must be 0 <= min <= max");
        }

        if (pilot.SpeechWordsPerSec < 0)
        {
            errors.Add("Pilot model: speechWordsPerSec must be >= 0");
        }

        if (pilot.ReadbackErrorChancePerItem is < 0 or > 1 || pilot.SayAgainChance is < 0 or > 1 || pilot.NoResponseChance is < 0 or > 1)
        {
            errors.Add("Pilot model: chances must be between 0 and 1");
        }

        foreach (var airline in airlines.Values)
        {
            if (airline.Icao.Length != 3 || airline.Fleet.Count == 0)
            {
                errors.Add($"Airline {airline.Icao}: needs a 3-letter ICAO code and at least one aircraft type");
            }

            foreach (var type in airline.Fleet.Where(t => !types.ContainsKey(t)))
            {
                errors.Add($"Airline {airline.Icao}: unknown aircraft type {type}");
            }
        }

        foreach (var airport in airports.Values)
        {
            ValidateAirport(airport, errors);
            if (airport.Traffic is { } traffic)
            {
                ValidateTraffic(airport.Icao, traffic, types, airlines, errors);
            }
        }

        foreach (var scenario in scenarios.Values)
        {
            ValidateScenario(scenario, types, airports, errors);
        }

        ValidateChatter(chatter, errors);

        if (errors.Count > 0)
        {
            throw new InvalidDataException("Invalid game data:\n" + string.Join("\n", errors));
        }

        return new DataCatalog(types, airports, scenarios, pilot, airlines, chatter);
    }

    private static T Deserialize<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, JsonOptions) ?? throw new InvalidDataException($"Empty {typeof(T).Name} data");

    private static void ValidateTraffic(
        string icao,
        TrafficMix traffic,
        IReadOnlyDictionary<string, AircraftType> types,
        IReadOnlyDictionary<string, Airline> airlines,
        List<string> errors)
    {
        foreach (var name in traffic.Airlines.Where(a => !airlines.ContainsKey(a)))
        {
            errors.Add($"{icao} traffic: unknown airline {name}");
        }

        var served = traffic.Airlines.Where(airlines.ContainsKey).Select(a => airlines[a]).ToList();
        foreach (var share in traffic.Types)
        {
            if (!types.ContainsKey(share.Type))
            {
                errors.Add($"{icao} traffic: unknown aircraft type {share.Type}");
            }

            if (share.Weight <= 0)
            {
                errors.Add($"{icao} traffic: weight of {share.Type} must be positive");
            }

            if (!served.Any(a => a.Fleet.Contains(share.Type)))
            {
                errors.Add($"{icao} traffic: no listed airline flies {share.Type}");
            }
        }

        foreach (var airline in served.Where(a => !a.Fleet.Any(t => traffic.Types.Any(s => s.Type == t))))
        {
            errors.Add($"{icao} traffic: {airline.Icao} flies none of the listed types");
        }

        if (traffic.Schedule is { } schedule)
        {
            // 每個鐘點剛好一筆，照時間排：班表在一天結束後從頭接，缺一個鐘點會讓那段時間對不上。
            if (!schedule.Select(h => h.Hour).SequenceEqual(Enumerable.Range(0, 24)))
            {
                errors.Add($"{icao} traffic: schedule must list hours 0 to 23 in order, once each");
            }

            if (schedule.Any(h => h.Arrivals < 0 || h.Departures < 0))
            {
                errors.Add($"{icao} traffic: schedule counts must not be negative");
            }

            if (schedule.Sum(h => h.Arrivals) == 0 || schedule.Sum(h => h.Departures) == 0)
            {
                errors.Add($"{icao} traffic: schedule needs at least one arrival and one departure");
            }
        }
    }

    private static void ValidateAirport(AirportData airport, List<string> errors)
    {
        var fixNames = airport.Fixes.Select(f => f.Name).ToHashSet();

        foreach (var runway in airport.Runways)
        {
            // 跑道編號是航向除以 10，例如 05 對應 050°；平行跑道後面加 L / R / C。
            string digits = runway.Id.Length == 3 && runway.Id[2] is 'L' or 'R' or 'C' ? runway.Id[..2] : runway.Id;
            if (digits.Length != 2 || !int.TryParse(digits, out int number)
                || Math.Abs(Heading.ShortestDelta(number * 10, runway.CourseDeg)) > 10)
            {
                errors.Add($"{airport.Icao}: runway {runway.Id} does not match course {runway.CourseDeg}");
            }
        }

        foreach (var sid in airport.Departures)
        {
            if (!airport.Runways.Any(r => r.Id == sid.Runway))
            {
                errors.Add($"{airport.Icao} {sid.Name}: unknown runway {sid.Runway}");
            }

            foreach (var fix in sid.Fixes.Where(f => !fixNames.Contains(f.Fix)))
            {
                errors.Add($"{airport.Icao} {sid.Name}: unknown fix {fix.Fix}");
            }

            if (sid.Fixes.Count == 0 || sid.Fixes[^1].AltFt is null)
            {
                errors.Add($"{airport.Icao} {sid.Name}: last fix needs the top altitude");
            }
        }

        foreach (var star in airport.Stars)
        {
            if (star.Fixes.Count < 2)
            {
                errors.Add($"{airport.Icao} {star.Name}: needs at least 2 fixes");
                continue;
            }

            foreach (var fix in star.Fixes.Concat(star.Approach ?? Array.Empty<StarFix>()).Where(f => !fixNames.Contains(f.Fix)))
            {
                errors.Add($"{airport.Icao} {star.Name}: unknown fix {fix.Fix}");
            }

            if (star.Runway is { } starRunway && !airport.Runways.Any(r => r.Id == starRunway))
            {
                errors.Add($"{airport.Icao} {star.Name}: unknown runway {starRunway}");
            }

            // 進場路線的終點是五邊上的切入點：要在延長線上，高度不高於下滑道，飛機才會從下方接上。
            if (star.Approach is { Count: > 0 } approach && airport.RunwayOf(star) is { } rwy
                && airport.Fixes.FirstOrDefault(f => f.Name == approach[^1].Fix) is { } last)
            {
                if (Math.Abs(Ils.CrossTrackNm(rwy, last.Pos)) > 0.3 || approach[^1].AltFt is not { } alt || alt > Ils.GlidepathFt(rwy, Ils.AlongTrackNm(rwy, last.Pos)))
                {
                    errors.Add($"{airport.Icao} {star.Name}: approach must end on the extended centreline at or below the glidepath");
                }
            }

            // 飛機在第一個點生成，需要知道初始高度與速度。
            if (star.Fixes[0].AltFt is null || star.Fixes[0].SpeedKt is null)
            {
                errors.Add($"{airport.Icao} {star.Name}: first fix needs altitude and speed");
            }
        }
    }

    private static void ValidateScenario(
        Scenario scenario,
        IReadOnlyDictionary<string, AircraftType> types,
        IReadOnlyDictionary<string, AirportData> airports,
        List<string> errors)
    {
        if (!airports.TryGetValue(scenario.Airport, out var airport))
        {
            errors.Add($"Scenario {scenario.Name}: unknown airport {scenario.Airport}");
            return;
        }

        var starNames = airport.Stars.Select(s => s.Name).ToHashSet();
        foreach (var spawn in scenario.Spawns)
        {
            if (!types.ContainsKey(spawn.Type))
            {
                errors.Add($"Scenario {scenario.Name} {spawn.Callsign}: unknown aircraft type {spawn.Type}");
            }

            if (!starNames.Contains(spawn.Star))
            {
                errors.Add($"Scenario {scenario.Name} {spawn.Callsign}: unknown STAR {spawn.Star}");
            }
        }

        foreach (var dup in scenario.Spawns.GroupBy(s => s.Callsign).Where(g => g.Count() > 1))
        {
            errors.Add($"Scenario {scenario.Name}: duplicate callsign {dup.Key}");
        }
    }

    private static void ValidateChatter(IReadOnlyList<ChatterEvent> chatter, List<string> errors)
    {
        foreach (var id in chatter.GroupBy(c => c.Id).Where(g => g.Count() > 1).Select(g => g.Key))
        {
            errors.Add($"Chatter {id}: duplicate id");
        }

        foreach (var c in chatter)
        {
            if (c.Weight is < 1 or > 3)
            {
                errors.Add($"Chatter {c.Id}: weight must be 1 (rare), 2 (weekly) or 3 (daily)");
            }

            if (c.ApprovedBy is not null && c.Answer is null)
            {
                errors.Add($"Chatter {c.Id}: a request needs an answer for when the controller does not approve it");
            }

            if (c.Reply is not null && c.Answer is null)
            {
                errors.Add($"Chatter {c.Id}: a reply needs an answer to reply to");
            }

            foreach (var text in new[] { c.Say, c.Answer, c.Reply }.OfType<string>())
            {
                foreach (var unknown in Sim.Chatter.Placeholders(text).Where(p => !Sim.Chatter.Known(p, c.Phase)))
                {
                    errors.Add($"Chatter {c.Id}: {{{unknown}}} is unknown or not available in {c.Phase}");
                }
            }

            if (!c.Say.Contains("{callsign}", StringComparison.Ordinal) || (c.Reply is { } reply && !reply.Contains("{callsign}", StringComparison.Ordinal)))
            {
                errors.Add($"Chatter {c.Id}: the pilot must say its callsign");
            }

            if (c.Answer?.Contains("{callsign}", StringComparison.Ordinal) == true)
            {
                errors.Add($"Chatter {c.Id}: the answer goes after the callsign the controller already says");
            }
        }
    }
}
