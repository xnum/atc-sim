using AtcSim.Sim.Data;
using Xunit.Abstractions;

namespace AtcSim.Sim.Tests;

/// <summary>
/// 照 ICAO 做法：跑道淨空才許可落地；還不行就先說「continue approach」。
/// 跑道淨空 = 跑道上沒有飛機、沒有已叫進跑道或許可起飛的離場、同一條跑道前面沒有還沒落地的到場機。
/// </summary>
public class LandingClearanceTests(ITestOutputHelper output)
{
    private static readonly DataCatalog Catalog = DataCatalog.LoadEmbedded();
    private static readonly AirportData Airport = Catalog.Airports["ZKES"];
    private static readonly Runway Rwy = Airport.Runways[0];
    private static readonly AircraftType B738 = Catalog.AircraftTypes["B738"];

    /// <summary>延遲照真實，但不會複誦錯或要求再說一次（這裡測的是時間夠不夠，不是糾錯）。</summary>
    private static readonly PilotModel Pilot = Catalog.Pilot.WithMistakes(0);

    private static Aircraft OnFinal(World world, string callsign, double alongNm, double iasKt = 160)
    {
        var a = new Aircraft(callsign, B738, Rwy.Threshold.Move(Rwy.CourseDeg + 180, alongNm), Rwy.CourseDeg,
            Math.Min(3000, Ils.GlidepathFt(Rwy, alongNm) - 150), iasKt); // 從下滑道下方截獲，和真實一樣
        world.Add(a);
        world.Issue(new ClearedApproach(callsign, Rwy.Id));
        return a;
    }

    private static Aircraft Departure(string callsign)
    {
        var sid = Airport.Departures.First(s => s.Name == "NORTA1D");
        return Aircraft.Departure(callsign, B738, Rwy,
            sid.Fixes.Select(f => new RoutePoint(f.Fix, Airport.Fixes.First(x => x.Name == f.Fix).Pos, f.AltFt, f.SpeedKt)).ToList(),
            sid.Name);
    }

    private static bool CanClear(World world, Aircraft a) => SpecialCommands.IsAvailable(world, a, SpecialCommand.ClearedToLand);

    [Fact]
    public void Number_two_cannot_be_cleared_until_number_one_has_landed_and_vacated()
    {
        // 前機落地前跑道可能一瞬間是空的，但前機一定會用到它：只能有一架拿著落地許可。
        var world = new World(Airport, Pilot, seed: 1);
        var first = OnFinal(world, "KTR1", 6);
        var second = OnFinal(world, "KTR2", 10);
        world.Issue(new ClearedToLand("KTR1", Rwy.Id));
        world.Advance(10);

        var seen = new List<string>();
        while (world.TimeSeconds < 300 && !CanClear(world, second))
        {
            string reason = SpecialCommands.LandingBlocker(world, second)!;
            if (seen.LastOrDefault() != reason)
            {
                seen.Add(reason);
            }

            Assert.True(SpecialCommands.IsAvailable(world, second, SpecialCommand.ContinueApproach), "continue approach is the way to answer meanwhile");
            world.Advance(World.TickSeconds);
        }

        Assert.Equal(new[] { "KTR1 在前面還沒落地", "KTR1 還在跑道上" }, seen);
        Assert.DoesNotContain(first, world.Aircraft); // 可以許可的那一刻，前機剛滑出跑道
    }

    [Fact]
    public void An_arrival_ahead_counts_as_soon_as_its_approach_clearance_is_said_not_only_once_it_is_executed()
    {
        // 前機的進場許可還在頻率上排隊或等複誦（要好幾秒），這段時間也不能先給後機落地許可。
        var world = new World(Airport, Pilot, seed: 1);
        var second = OnFinal(world, "KTR2", 10);
        world.Advance(20);
        Assert.True(CanClear(world, second));

        var first = OnFinal(world, "KTR1", 6);
        world.Advance(World.TickSeconds);

        Assert.Null(first.ApproachRunway);
        Assert.False(CanClear(world, second));
        Assert.Equal("KTR1 在前面還沒落地", SpecialCommands.LandingBlocker(world, second));
        Assert.True(CanClear(world, first), "the one behind never blocks the one ahead");
    }

    [Theory]
    [InlineData(5, 3.5, -90)] // 四邊上、已許可 ILS 還沒截獲：離跑道頭沿延長線比較近，但還沒進五邊
    [InlineData(-3, 0, 0)]    // 許可了 ILS 卻沒截獲、飛過跑道（例如太高）：沿延長線的距離是負的
    public void An_approach_cleared_aircraft_not_yet_in_the_landing_sequence_does_not_block_the_one_on_final(
        double alongNm, double rightNm, double headingFromCourse)
    {
        var world = new World(Airport, Pilot, seed: 1);
        var established = OnFinal(world, "KTR2", 8);
        var pos = Rwy.Threshold.Move(Rwy.CourseDeg + 180, alongNm).Move(Rwy.CourseDeg + 90, rightNm);
        var other = new Aircraft("KTR1", B738, pos, Heading.Normalize(Rwy.CourseDeg + headingFromCourse), 4000, 180);
        world.Add(other);
        world.Issue(new ClearedApproach("KTR1", Rwy.Id));
        world.Advance(20);

        Assert.False(other.LocalizerCaptured);
        Assert.True(established.LocalizerCaptured);
        Assert.Null(SpecialCommands.LandingBlocker(world, established));
    }

    [Fact]
    public void A_departure_blocks_landing_clearance_from_takeoff_clearance_until_it_is_clear_of_the_runway()
    {
        var world = new World(Airport, Pilot, seed: 1);
        var departure = Departure("DEP1");
        world.Add(departure);
        var arrival = OnFinal(world, "ARR1", 12);
        world.Advance(10);
        Assert.True(CanClear(world, arrival));

        world.Issue(new ClearedForTakeoff("DEP1"));
        world.Advance(World.TickSeconds); // 指令在下一步才套用
        var seen = new List<string>();
        while (world.TimeSeconds < 300 && !CanClear(world, arrival))
        {
            string reason = SpecialCommands.LandingBlocker(world, arrival)!;
            if (seen.LastOrDefault() != reason)
            {
                seen.Add(reason);
            }

            world.Advance(World.TickSeconds);
        }

        Assert.Equal(new[] { "DEP1 已許可起飛", "DEP1 在跑道上等待", "DEP1 正在起飛滑跑", "DEP1 剛起飛，還沒離開跑道" }, seen);
        Assert.Equal(FlightPhase.Airborne, departure.Phase);
        Assert.Null(departure.OnRunway); // 和飛行員在決斷點看跑道用同一個定義：400 呎或過了跑道末端
    }

    [Fact]
    public void Continue_approach_stops_the_landing_clearance_request_but_is_not_a_landing_clearance()
    {
        // 跑道上一直有離場機在等：飛行員看得到跑道沒空，不會再報短五邊。
        var world = new World(Airport, Pilot, seed: 1);
        var arrival = OnFinal(world, "KTR1", 8);
        world.Add(Departure("DEP1"));
        world.Issue(new LineUpAndWait("DEP1"));
        world.Advance(20);
        world.Issue(new ContinueApproach("KTR1", Rwy.Id));
        world.Advance(300);

        // 照羽田塔台：跑道、continue approach，再報風。前面沒有別架，不報次序號碼。
        Assert.Contains(world.Radio, m => m.Speaker == Speaker.Controller
            && System.Text.RegularExpressions.Regex.IsMatch(m.Text, $@"^KTR1, runway 05, continue approach, {WeatherTests.WindPattern}$"));
        Assert.Contains(world.Radio, m => m is { Speaker: Speaker.Pilot, Text: "Continue approach, KTR1" });
        Assert.DoesNotContain(world.Radio, m => m.Text.Contains("miles final runway"));
        var ga = Assert.Single(world.Events, e => e.Kind == SimEventKind.GoAround);
        Assert.Equal("no landing clearance", ga.Detail);
        Assert.DoesNotContain(world.Events, e => e.Kind == SimEventKind.Landed);
        Assert.False(arrival.LandingCleared);
    }

    /// <summary>
    /// 說了 continue approach、離場機起飛走了，管制員卻忘了補落地許可（2026-12-06 使用者：「一個發呆就沒給到了」）。
    /// 真實的飛行員看到跑道空了還沒拿到許可，會在短五邊再報一次位置；要早到聽到後補許可還來得及落地。
    /// </summary>
    [Fact]
    public void After_continue_approach_a_forgotten_landing_clearance_is_prompted_on_short_final_in_time()
    {
        var world = new World(Airport, Pilot, seed: 1);
        var arrival = OnFinal(world, "KTR1", 8);
        world.Add(Departure("DEP1"));
        world.Issue(new LineUpAndWait("DEP1"));
        world.Advance(20);
        world.Issue(new ContinueApproach("KTR1", Rwy.Id));
        while (Ils.AlongTrackNm(Rwy, arrival.Position) > 5)
        {
            world.Advance(World.TickSeconds);
        }

        world.Issue(new ClearedForTakeoff("DEP1"));
        while (!world.Radio.Any(m => m is { Speaker: Speaker.Pilot } && m.Text.Contains("miles final runway")) && world.TimeSeconds < 600)
        {
            world.Advance(World.TickSeconds);
        }

        Assert.Equal("KTR1, 2 miles final runway 05", Assert.Single(world.Radio, m => m.Text.Contains("miles final runway")).Text);
        world.Issue(new ClearedToLand("KTR1", Rwy.Id));
        world.Advance(300);

        Assert.Contains(world.Events, e => e is { Kind: SimEventKind.Landed, Callsign: "KTR1" });
        Assert.DoesNotContain(world.Events, e => e.Kind == SimEventKind.GoAround);
        Assert.Single(world.Radio, m => m.Text.Contains("miles final runway"));
    }

    [Fact]
    public void After_continue_approach_the_landing_clearance_can_still_be_given()
    {
        var world = new World(Airport, Pilot, seed: 1);
        var arrival = OnFinal(world, "KTR1", 8);
        world.Advance(20);
        world.Issue(new ContinueApproach("KTR1", Rwy.Id));
        world.Advance(20);
        Assert.False(SpecialCommands.IsAvailable(world, arrival, SpecialCommand.ContinueApproach));
        Assert.True(CanClear(world, arrival));

        world.Issue(new ClearedToLand("KTR1", Rwy.Id));
        world.Advance(300);

        Assert.Contains(world.Events, e => e is { Kind: SimEventKind.Landed, Callsign: "KTR1" });
        Assert.DoesNotContain(world.Events, e => e.Kind == SimEventKind.GoAround);
    }

    [Fact]
    public void At_the_tightest_legal_spacing_the_player_still_has_ten_seconds_to_give_the_landing_clearance()
    {
        // 規則要玩得下去：兩架 B738 在五邊上一路保持 3 海浬以上（10 海浬處相隔 3.5，前機先減速會壓縮到約 3.0），
        // 前機滑出跑道後，玩家晚 10 秒（反應時間、頻率排隊）才許可落地，後機仍來得及在決斷點前複誦完。
        // 滑出跑道變慢、或「前面有到場機」把已落地的也算進去，這裡就會變成重飛。
        var world = new World(Airport, Pilot, seed: 1);
        OnFinal(world, "KTR1", 6.5);
        var second = OnFinal(world, "KTR2", 10);
        world.Issue(new ClearedToLand("KTR1", Rwy.Id));

        double? clearableAt = null;
        while (world.TimeSeconds < 400 && world.Aircraft.Contains(second))
        {
            clearableAt ??= CanClear(world, second) ? world.TimeSeconds : null;
            if (clearableAt is { } t && world.TimeSeconds - t >= 10 && second.Pilot.Landing is null)
            {
                output.WriteLine($"KTR2 cleared at {Ils.AlongTrackNm(Rwy, second.Position):F2}nm");
                world.Issue(new ClearedToLand("KTR2", Rwy.Id));
            }

            world.Advance(World.TickSeconds);
        }

        Assert.DoesNotContain(world.Events, e => e.Kind == SimEventKind.LossOfSeparation); // 間隔本身合法
        // 許可帶著風（多約 2 秒）也要來得及。
        Assert.Contains(world.Radio, m => m is { Callsign: "KTR2", Speaker: Speaker.Controller } && m.Text.Contains("cleared to land, wind"));
        Assert.Equal(2, world.Events.Count(e => e.Kind == SimEventKind.Landed));
        Assert.DoesNotContain(world.Events, e => e.Kind == SimEventKind.GoAround);
    }
}
