using AtcSim.Sim.Data;

namespace AtcSim.Sim.Tests;

public class DataCatalogTests
{
    private const string Types = """
        [{ "icao": "B738", "wake": "Medium", "climbFpm": 2200, "descentFpm": 2000, "accelKtPerSec": 1.5, "decelKtPerSec": 1.0, "minSpeedKt": 160, "maxSpeedKt": 340, "approachSpeedKt": 145, "rotateSpeedKt": 150 }]
        """;

    private static string Airport(string runwayId, string starFix) => $$"""
        {
          "icao": "ZTST", "name": "Test",
          "runways": [{ "id": "{{runwayId}}", "threshold": { "x": 0, "y": 0 }, "courseDeg": 50, "lengthNm": 1.5, "elevationFt": 0 }],
          "fixes": [{ "name": "AAAAA", "pos": { "x": 0, "y": 10 } }, { "name": "BBBBB", "pos": { "x": 0, "y": 5 } }],
          "stars": [{ "name": "AAAAA1A", "fixes": [
            { "fix": "AAAAA", "altFt": 8000, "speedKt": 250 },
            { "fix": "{{starFix}}", "altFt": 6000 }
          ]}],
          "coastline": []
        }
        """;

    [Fact]
    public void Shipped_game_data_loads()
    {
        var catalog = DataCatalog.LoadEmbedded();

        Assert.Contains("demo", catalog.Scenarios.Keys);
    }

    [Fact]
    public void Rejects_an_airline_whose_fleet_names_a_missing_aircraft_type()
    {
        const string airlines = """[{ "icao": "CAL", "telephony": "Dynasty", "fleet": ["B738", "A359"] }]""";

        var ex = Assert.Throws<InvalidDataException>(() =>
            DataCatalog.Load(Types, new[] { Airport("05", "BBBBB") }, Array.Empty<string>(), airlinesJson: airlines));

        Assert.Contains("Airline CAL: unknown aircraft type A359", ex.Message);
    }

    [Fact]
    public void Rejects_an_airport_mix_whose_type_no_listed_airline_flies()
    {
        // 長榮沒有 737：機場只列長榮卻要 737，交通產生器就生不出飛機。
        const string airlines = """[{ "icao": "EVA", "telephony": "EVA", "fleet": ["B738X"] }]""";
        string airport = Airport("05", "BBBBB").Replace("\"coastline\": []",
            "\"traffic\": { \"types\": [{ \"type\": \"B738\", \"weight\": 1 }], \"airlines\": [\"EVA\"] }, \"coastline\": []");

        var ex = Assert.Throws<InvalidDataException>(() =>
            DataCatalog.Load(Types, new[] { airport }, Array.Empty<string>(), airlinesJson: airlines));

        Assert.Contains("ZTST traffic: no listed airline flies B738", ex.Message);
    }

    [Fact]
    public void Rejects_a_STAR_that_names_a_missing_fix()
    {
        var ex = Assert.Throws<InvalidDataException>(() =>
            DataCatalog.Load(Types, new[] { Airport("05", "TYPOO") }, Array.Empty<string>()));

        Assert.Contains("unknown fix TYPOO", ex.Message);
    }

    [Fact]
    public void Rejects_a_runway_number_that_does_not_match_its_course()
    {
        var ex = Assert.Throws<InvalidDataException>(() =>
            DataCatalog.Load(Types, new[] { Airport("23", "BBBBB") }, Array.Empty<string>()));

        Assert.Contains("runway 23", ex.Message);
    }
}
