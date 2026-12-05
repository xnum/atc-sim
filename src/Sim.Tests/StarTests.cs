using AtcSim.Sim.Data;
using Xunit.Abstractions;

namespace AtcSim.Sim.Tests;

/// <summary>
/// 到場程序本身要飛得通：沒人管的飛機照程序飛，每個航點都在公告的高度和速度通過，快飛完時開口要下一步指令。
/// 笨管制員（AutoplayTests.Bot）一出現就引導，從來不照程序飛，所以整局測試看不到程序本身的問題。
/// </summary>
public class StarTests(ITestOutputHelper output)
{
    private static readonly DataCatalog Catalog = DataCatalog.LoadEmbedded();
    private static readonly AirportData Airport = Catalog.Airports["ZKES"];
    private static readonly Runway Rwy = Airport.Runways[0];

    public static TheoryData<string, string> StarsAndTypes()
    {
        var data = new TheoryData<string, string>();
        foreach (var star in Airport.Stars)
        {
            foreach (string type in new[] { "B738", "AT72", "A333" })
            {
                data.Add(star.Name, type);
            }
        }

        return data;
    }

    private static List<RoutePoint> Route(IEnumerable<StarFix> fixes) =>
        fixes.Select(f => new RoutePoint(f.Fix, Airport.Fixes.First(x => x.Name == f.Fix).Pos, f.AltFt, f.SpeedKt)).ToList();

    /// <summary>照程序飛、沒有報到流程（報到在 CheckInTests 測）的到場機。</summary>
    private static Aircraft Arrival(string callsign, string starName, string type = "B738")
    {
        var star = Airport.Stars.Single(s => s.Name == starName);
        var route = Route(star.Fixes);
        var t = Catalog.AircraftTypes[type];
        return new Aircraft(callsign, t, route[0].Pos, route[0].Pos.BearingTo(route[1].Pos), route[0].AltFt!.Value,
            Math.Min(route[0].SpeedKt!.Value, t.MaxSpeedKt - Aircraft.VmoMarginKt), route) { Procedure = star.Name };
    }

    [Theory]
    [MemberData(nameof(StarsAndTypes))]
    public void An_arrival_left_alone_flies_its_STAR_meeting_every_restriction_and_asks_what_next(string starName, string type)
    {
        var aircraft = Arrival("KTR1", starName, type);
        var world = new World(Airport);
        world.Add(aircraft);
        var route = aircraft.Route.ToList();
        var closest = route.Select(_ => (Nm: double.MaxValue, Alt: 0.0, Ias: 0.0)).ToArray();

        while (!aircraft.RouteComplete && world.TimeSeconds < 1800)
        {
            world.Advance(World.TickSeconds);
            for (int i = 0; i < route.Count; i++)
            {
                double d = Vec2.Distance(aircraft.Position, route[i].Pos);
                if (d < closest[i].Nm)
                {
                    closest[i] = (d, aircraft.AltitudeFt, aircraft.IasKt);
                }
            }
        }

        Assert.True(aircraft.RouteComplete, "never finished the STAR");
        for (int i = 0; i < route.Count; i++)
        {
            var (nm, alt, ias) = closest[i];
            output.WriteLine($"{route[i].Name}: {nm:F2} nm, {alt:F0} ft, {ias:F0} kt");
            Assert.True(nm < 1.5, $"{route[i].Name}: passed {nm:F2} nm away");
            if (route[i].AltFt is { } restriction)
            {
                Assert.True(Math.Abs(alt - restriction) <= 200, $"{route[i].Name}: crossed at {alt:F0} ft, published {restriction}");
            }

            if (route[i].SpeedKt is { } speed)
            {
                // 轉彎提前量：大轉角的航點在離它半海浬時就換下一段，減速是算到航點本身，那時還差幾節，之後照樣減完。
                Assert.True(ias <= speed + 10, $"{route[i].Name}: crossed at {ias:F0} kt, published {speed}");
            }
        }

        Assert.Contains(world.Radio, m => m.Callsign == "KTR1" && m.Text.EndsWith($"approaching {route[^1].Name}, request further instructions"));
    }

    [Theory]
    [InlineData("NORTA1D")]
    [InlineData("ESKER1D")]
    public void The_arrival_from_behind_the_runway_stays_clear_of_departures_flying_their_SID(string sidName)
    {
        // HOLMA1A 從北邊、跑道的另一頭進來，三邊在跑道西北側；離場往東北爬。程序本身要把兩股分開：
        // 沒人管的到場機和沒人管的離場機，不論離場機什麼時候起飛，都不會失去隔離。
        var sid = Airport.Departures.Single(s => s.Name == sidName);
        var sidRoute = Route(sid.Fixes);
        var departureFlown = 0;
        for (double takeoffSec = 0; takeoffSec <= 600; takeoffSec += 30)
        {
            var world = new World(Airport);
            var arrival = Arrival("ARR1", "HOLMA1A");
            var departure = Aircraft.Departure("DEP1", Catalog.AircraftTypes["B738"], Rwy, sidRoute, sid.Name);
            world.Add(arrival);
            world.Add(departure);
            world.Advance(takeoffSec);
            world.Issue(new ClearedForTakeoff("DEP1"));
            while (!arrival.RouteComplete && world.TimeSeconds < 1800)
            {
                world.Advance(World.TickSeconds);
            }

            departureFlown += departure.Phase == FlightPhase.Airborne ? 1 : 0;
            Assert.DoesNotContain(world.Events, e => e.Kind == SimEventKind.LossOfSeparation);
        }

        Assert.True(departureFlown > 10, "the departures should have taken off");
    }

    [Fact]
    public void The_arrival_from_behind_the_runway_stays_clear_of_a_go_around()
    {
        // 重飛沿跑道航向爬到 3000 呎，正好朝三邊的起點方向飛。
        for (double goAroundSec = 0; goAroundSec <= 900; goAroundSec += 30)
        {
            var world = new World(Airport);
            var arrival = Arrival("ARR1", "HOLMA1A");
            world.Add(arrival);
            world.Advance(goAroundSec);
            var missed = new Aircraft("GA1", Catalog.AircraftTypes["B738"], Rwy.Threshold.Move(Rwy.CourseDeg + 180, 1), Rwy.CourseDeg, 400, 150);
            world.Add(missed);
            world.Issue(new Transmit("GA1", AltitudeFt: Rwy.MissedApproachAltFt)); // 重飛：跑道航向、爬到重飛高度
            for (double t = 0; t < 300 && !arrival.RouteComplete; t += World.TickSeconds)
            {
                world.Advance(World.TickSeconds);
            }

            Assert.DoesNotContain(world.Events, e => e.Kind == SimEventKind.LossOfSeparation);
        }
    }
}
