using AtcSim.Sim.Data;

namespace AtcSim.Sim.Tests;

/// <summary>
/// 條件式進跑道（蘇黎世：「United 135 behind Lufthansa line up runway 28 behind」，見 docs/transcript-research.md）：
/// 到場機還在五邊上就先講好，它落地從前面過去，離場機自己進跑道等待。單跑道混合運轉時省一次通話，
/// 而且不必等到場機落地那一刻才開口。它不能擋住那架到場機的落地許可；那架落地後，跑道又不能讓下一架到場機拿到落地許可。
/// </summary>
public class ConditionalLineUpTests
{
    private static readonly DataCatalog Catalog = DataCatalog.LoadEmbedded();
    private static readonly AirportData Airport = Catalog.Airports["ZKES"];
    private static readonly Runway Rwy = Airport.Runways[0];
    private static readonly AircraftType B738 = Catalog.AircraftTypes["B738"];
    private static readonly PilotModel Pilot = Catalog.Pilot.WithMistakes(0);

    private static Aircraft OnFinal(World world, string callsign, double alongNm)
    {
        var a = new Aircraft(callsign, B738, Rwy.Threshold.Move(Rwy.CourseDeg + 180, alongNm), Rwy.CourseDeg,
            Math.Min(3000, Ils.GlidepathFt(Rwy, alongNm) - 150), 160);
        world.Add(a);
        world.Issue(new ClearedApproach(callsign, Rwy.Id));
        return a;
    }

    private static Aircraft Departure(World world, string callsign)
    {
        var sid = Airport.Departures.First(s => s.Name == "NORTA1D");
        var d = Aircraft.Departure(callsign, B738, Rwy,
            sid.Fixes.Select(f => new RoutePoint(f.Fix, Airport.Fixes.First(x => x.Name == f.Fix).Pos, f.AltFt, f.SpeedKt)).ToList(), sid.Name);
        world.Add(d);
        return d;
    }

    private static bool Available(World world, Aircraft a, SpecialCommand c) => SpecialCommands.IsAvailable(world, a, c);

    /// <summary>一架在 6 海浬已對準的到場機、等待點上一架離場機，離場機已複誦條件式進跑道。</summary>
    private static (World World, Aircraft Arrival, Aircraft Departure) Waiting()
    {
        var world = new World(Airport, Pilot, seed: 1);
        var arrival = OnFinal(world, "KTR1", 6);
        var departure = Departure(world, "DEP1");
        world.Advance(20);
        Assert.Same(arrival, SpecialCommands.LandingTraffic(world, departure));
        Assert.True(Available(world, departure, SpecialCommand.LineUpBehind));

        world.Issue(new LineUpBehind("DEP1", "KTR1"));
        world.Advance(15);
        Assert.Equal(ClearancePhase.Executing, departure.Pilot.Ground?.Phase);
        return (world, arrival, departure);
    }

    [Fact]
    public void The_departure_waits_at_the_holding_point_and_lines_up_as_soon_as_the_arrival_touches_down()
    {
        var (world, arrival, departure) = Waiting();
        Assert.Contains(world.Radio, m => m is { Speaker: Speaker.Controller, Text: "DEP1, behind landing KTR1, line up and wait runway 05 behind" });
        Assert.Contains(world.Radio, m => m is { Speaker: Speaker.Pilot, Text: "Behind landing KTR1, line up and wait runway 05 behind, DEP1" });

        // 條件式進跑道不擋前面這架的落地許可。
        Assert.Null(SpecialCommands.LandingBlocker(world, arrival));
        world.Issue(new ClearedToLand("KTR1", Rwy.Id));

        while (arrival.Phase == FlightPhase.Airborne && world.TimeSeconds < 300)
        {
            Assert.Equal(FlightPhase.Holding, departure.Phase);
            Assert.Null(departure.OnRunway);
            world.Advance(World.TickSeconds);
        }

        Assert.Equal(FlightPhase.Rollout, arrival.Phase);
        world.Advance(World.TickSeconds);
        Assert.Equal(FlightPhase.LiningUp, departure.Phase); // 沒有人再開口

        world.Advance(120);
        Assert.Contains(world.Events, e => e is { Kind: SimEventKind.Landed, Callsign: "KTR1" });
        Assert.DoesNotContain(world.Events, e => e.Kind == SimEventKind.GoAround);
        Assert.Equal(FlightPhase.LinedUp, departure.Phase);
        Assert.Equal(1, world.Radio.Count(m => m is { Callsign: "DEP1", Speaker: Speaker.Controller }));
    }

    [Fact]
    public void Once_the_arrival_has_landed_the_next_arrival_cannot_be_cleared_until_the_departure_is_off_the_runway()
    {
        var world = new World(Airport, Pilot, seed: 1);
        var first = OnFinal(world, "KTR1", 6);
        var second = OnFinal(world, "KTR2", 11);
        var departure = Departure(world, "DEP1");
        world.Advance(20);
        world.Issue(new LineUpBehind("DEP1", "KTR1"));
        world.Issue(new ClearedToLand("KTR1", Rwy.Id));
        while (first.Phase == FlightPhase.Airborne && world.TimeSeconds < 300)
        {
            world.Advance(World.TickSeconds);
        }

        while (departure.Phase != FlightPhase.Airborne || departure.OnRunway is not null)
        {
            Assert.NotNull(SpecialCommands.LandingBlocker(world, second));
            if (departure.Phase == FlightPhase.LinedUp && departure.Pilot.Ground?.Commanded != GroundClearance.Takeoff)
            {
                world.Issue(new ClearedForTakeoff("DEP1"));
            }

            world.Advance(World.TickSeconds);
            Assert.True(world.TimeSeconds < 400, "departure never got off the runway");
        }

        Assert.Null(SpecialCommands.LandingBlocker(world, second));
    }

    public static TheoryData<string> WaysTheArrivalStopsLanding => new() { "go around", "heading off the localizer", "no landing clearance" };

    [Theory]
    [MemberData(nameof(WaysTheArrivalStopsLanding))]
    public void If_the_arrival_does_not_land_the_departure_stays_put_says_so_and_can_be_lined_up_again(string how)
    {
        var (world, arrival, departure) = Waiting();
        switch (how)
        {
            case "go around":
                world.Issue(new GoAround("KTR1"));
                break;
            case "heading off the localizer":
                world.Issue(new Transmit("KTR1", HeadingDeg: Heading.Normalize(Rwy.CourseDeg + 90)));
                break;
            // "no landing clearance"：什麼都不給，飛行員到決斷點自己重飛。
        }

        world.Advance(200);
        Assert.Single(world.Radio, m => m is { Callsign: "DEP1", Speaker: Speaker.Pilot, Text: "Holding position, KTR1 is not landing, DEP1" });
        Assert.Null(departure.Pilot.Ground); // 條件取消了：不再等、會再喊還在等
        Assert.Equal(FlightPhase.Holding, departure.Phase);
        Assert.Null(departure.OnRunway);
        Assert.True(Available(world, departure, SpecialCommand.LineUpAndWait));
        Assert.Equal(FlightPhase.Airborne, arrival.Phase);
    }

    [Fact]
    public void While_it_waits_no_other_departure_can_be_sent_onto_the_runway()
    {
        // 它一等到就要進跑道，別架不能先進去站在跑道頭。
        var (world, _, departure) = Waiting();
        var other = Departure(world, "DEP2");
        world.Advance(World.TickSeconds);
        Assert.False(Available(world, other, SpecialCommand.LineUpAndWait));
        Assert.False(Available(world, other, SpecialCommand.ClearedForTakeoff));
        Assert.False(Available(world, other, SpecialCommand.LineUpBehind));

        // 自己可以改成馬上進跑道（不等了）。
        Assert.True(Available(world, departure, SpecialCommand.LineUpAndWait));
    }

    [Fact]
    public void If_the_arrival_has_already_touched_down_when_the_pilot_acts_it_lines_up_at_once()
    {
        var world = new World(Airport, Pilot, seed: 1);
        var arrival = OnFinal(world, "KTR1", 4);
        var departure = Departure(world, "DEP1");
        world.Issue(new ClearedToLand("KTR1", Rwy.Id));
        while (Ils.AlongTrackNm(Rwy, arrival.Position) > 0.1)
        {
            world.Advance(World.TickSeconds);
        }

        world.Issue(new LineUpBehind("DEP1", "KTR1"));
        while (departure.Pilot.Ground?.Phase != ClearancePhase.Executing && departure.Phase == FlightPhase.Holding && world.TimeSeconds < 300)
        {
            world.Advance(World.TickSeconds);
        }

        Assert.Equal(FlightPhase.Rollout, arrival.Phase);
        world.Advance(World.TickSeconds);
        Assert.Equal(FlightPhase.LiningUp, departure.Phase);
    }

    [Fact]
    public void Not_offered_without_an_established_arrival_to_wait_behind()
    {
        var world = new World(Airport, Pilot, seed: 1);
        var departure = Departure(world, "DEP1");
        Assert.False(Available(world, departure, SpecialCommand.LineUpBehind));

        // 已許可進場、但還在四邊上沒對準的不算：等待點上的飛行員認不出它，也還不一定會落地。
        var a = new Aircraft("KTR1", B738, Rwy.Threshold.Move(Rwy.CourseDeg + 180, 8).Move(Rwy.CourseDeg + 90, 4),
            Heading.Normalize(Rwy.CourseDeg - 90), 3000, 180);
        world.Add(a);
        world.Issue(new ClearedApproach("KTR1", Rwy.Id));
        world.Advance(10);
        Assert.False(a.LocalizerCaptured);
        Assert.False(Available(world, departure, SpecialCommand.LineUpBehind));
    }
}
