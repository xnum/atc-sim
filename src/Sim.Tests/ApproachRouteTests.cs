using AtcSim.Sim.Data;
using Xunit.Abstractions;

namespace AtcSim.Sim.Tests;

/// <summary>
/// 公告的進場路線與進場圖下降（docs/design.md「到場程序」）：交通不擠時，照程序飛的飛機給一句「許可 ILS 進場」
/// 就會自己沿三邊、四邊飛進五邊、自己下降、落地，不用一路雷達引導；要它早點進來就直飛路線上後面的點（捷徑）。
/// 對準 localizer 時還在下滑道上方的飛機，照進場圖自己下降，不必再等管制員叫。
/// </summary>
public class ApproachRouteTests(ITestOutputHelper output)
{
    private static readonly DataCatalog Catalog = DataCatalog.LoadEmbedded();
    private static readonly AirportData Airport = Catalog.Airports["ZKES"];
    private static readonly Runway Rwy = Airport.Runways[0];

    private static Vec2 FixPos(string name) => Airport.Fixes.First(f => f.Name == name).Pos;

    /// <summary>照到場程序飛的到場機，放在程序上 <paramref name="fix"/> 前 <paramref name="nmBefore"/> 海浬（第一個點就放在入口）。</summary>
    private static Aircraft OnStar(string starName, string fix, double nmBefore, string type, double altitudeFt, double iasKt, string callsign = "KTR1")
    {
        var star = Airport.Stars.Single(s => s.Name == starName);
        var route = star.Fixes.Select(f => new RoutePoint(f.Fix, FixPos(f.Fix), f.AltFt, f.SpeedKt)).SkipWhile(p => p.Name != fix).ToList();
        int i = star.Fixes.ToList().FindIndex(f => f.Fix == fix);
        var start = i == 0 ? route[0].Pos : route[0].Pos.Move(route[0].Pos.BearingTo(FixPos(star.Fixes[i - 1].Fix)), nmBefore);
        var heading = i == 0 ? route[0].Pos.BearingTo(route[1].Pos) : start.BearingTo(route[0].Pos);
        return new Aircraft(callsign, Catalog.AircraftTypes[type], start, heading, altitudeFt, iasKt, route) { Procedure = star.Name };
    }

    private static World NewWorld(Aircraft aircraft)
    {
        var world = new World(Airport, Catalog.Pilot.WithMistakes(0), seed: 1);
        world.Add(aircraft);
        return world;
    }

    private static bool Landed(World world, string callsign = "KTR1") => world.Events.Any(e => e is { Kind: SimEventKind.Landed } && e.Callsign == callsign);

    private static double FlyUntilLanded(World world, double maxSec = 2400)
    {
        while (!Landed(world) && world.TimeSeconds < maxSec && !world.Events.Any(e => e.Kind == SimEventKind.GoAround))
        {
            world.Advance(World.TickSeconds);
        }

        return world.TimeSeconds;
    }

    public static TheoryData<string, string> StarsAndTypes()
    {
        var data = new TheoryData<string, string>();
        foreach (var star in Airport.Stars)
        {
            foreach (string type in Catalog.AircraftTypes.Keys)
            {
                data.Add(star.Name, type);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(StarsAndTypes))]
    public void Cleared_for_the_approach_while_on_its_STAR_it_flies_the_published_route_down_to_the_runway_with_nothing_else_said(string starName, string type)
    {
        var star = Airport.Stars.Single(s => s.Name == starName);
        var t = Catalog.AircraftTypes[type];
        var aircraft = OnStar(starName, star.Fixes[0].Fix, 0, type, star.Fixes[0].AltFt!.Value, Math.Min(250, t.MaxSpeedKt - Aircraft.VmoMarginKt));
        var world = NewWorld(aircraft);
        world.Issue(new ClearedApproach("KTR1", Rwy.Id));
        world.Issue(new ClearedToLand("KTR1", Rwy.Id));
        var approach = (star.Approach ?? Array.Empty<StarFix>()).ToList();
        var closest = approach.ToDictionary(f => f.Fix, _ => (Nm: double.MaxValue, Alt: 0.0));
        while (!Landed(world) && world.TimeSeconds < 2400 && !world.Events.Any(e => e.Kind == SimEventKind.GoAround))
        {
            world.Advance(World.TickSeconds);
            foreach (var f in approach)
            {
                double d = Vec2.Distance(aircraft.Position, FixPos(f.Fix));
                if (d < closest[f.Fix].Nm)
                {
                    closest[f.Fix] = (d, aircraft.AltitudeFt);
                }
            }
        }

        output.WriteLine($"{starName} {type}: {world.TimeSeconds / 60:F1} min; " + string.Join(", ", closest.Select(c => $"{c.Key} {c.Value.Nm:F2}nm {c.Value.Alt:F0}ft")));
        Assert.DoesNotContain(world.Events, e => e.Kind == SimEventKind.GoAround);
        Assert.True(Landed(world), "did not land");
        Assert.DoesNotContain(world.Radio, m => m.Speaker == Speaker.Pilot && (m.Text.Contains("request") || m.Text.Contains("unable", StringComparison.OrdinalIgnoreCase)));
        foreach (var f in approach)
        {
            Assert.True(closest[f.Fix].Nm < 1.5, $"{f.Fix}: passed {closest[f.Fix].Nm:F2} nm away");
            if (f.AltFt is { } published)
            {
                Assert.True(Math.Abs(closest[f.Fix].Alt - published) <= 200, $"{f.Fix}: crossed at {closest[f.Fix].Alt:F0} ft, published {published}");
            }
        }
    }

    public static TheoryData<string, double> TypesAndDistances()
    {
        var data = new TheoryData<string, double>();
        foreach (string type in Catalog.AircraftTypes.Keys)
        {
            data.Add(type, 6);
            data.Add(type, 0.5);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(TypesAndDistances))]
    public void Straight_in_from_SENDA_well_above_the_glideslope_it_descends_on_the_chart_and_lands(string type, double nmBeforeSenda)
    {
        // SENDA 在延長線 15 海浬、6000 呎，比下滑道高約 1200 呎。以前要管制員記得叫它下降，晚了就重飛；
        // 現在對準後照進場圖自己降到 3000、從上方接下滑道。到了 SENDA 才許可也來得及。
        var aircraft = OnStar("SENDA1A", "SENDA", nmBeforeSenda, type, 6000, 210);
        var world = NewWorld(aircraft);
        world.Issue(new Transmit("KTR1", AltitudeFt: 6000)); // 先前叫它維持 6000：對準後照圖下降，這個高度就不再適用
        world.Advance(3);
        world.Issue(new ClearedApproach("KTR1", Rwy.Id));
        world.Issue(new ClearedToLand("KTR1", Rwy.Id));
        while (!aircraft.LocalizerCaptured && world.TimeSeconds < 300)
        {
            world.Advance(World.TickSeconds);
        }

        bool above = aircraft.AltitudeFt > Ils.GlidepathFt(Rwy, aircraft.DistanceToThresholdNm!.Value);
        world.Advance(5);
        Assert.Equal(above, aircraft.DescendingOnChart);
        if (above)
        {
            Assert.Equal(Rwy.InterceptAltFt, aircraft.ClearedAltitudeFt); // 標籤上的許可高度跟著變成圖上的高度
            Assert.Null(aircraft.Pilot.Altitude); // 標籤不再顯示你先前給的 060
        }
        else
        {
            Assert.Equal(6000, aircraft.Pilot.Altitude?.ReadBack);
        }

        FlyUntilLanded(world);
        Assert.DoesNotContain(world.Events, e => e.Kind == SimEventKind.GoAround);
        Assert.True(Landed(world));
        Assert.DoesNotContain(world.Radio, m => m.Text.Contains("request lower"));
    }

    [Fact]
    public void Below_the_glideslope_when_established_it_keeps_its_altitude_and_waits_for_the_glideslope()
    {
        // 進場圖下降只給在下滑道上方的：已經在下方的不會再往下降，免得在遠處就降得很低。
        var pos = Rwy.Threshold.Move(Rwy.CourseDeg + 180, 18);
        var aircraft = new Aircraft("KTR1", Catalog.AircraftTypes["B738"], pos, Rwy.CourseDeg, 5000, 180);
        var world = NewWorld(aircraft);
        world.Issue(new ClearedApproach("KTR1", Rwy.Id));
        world.Advance(10);
        Assert.True(aircraft.LocalizerCaptured);
        Assert.False(aircraft.DescendingOnChart);
        while (!aircraft.GlideslopeCaptured && world.TimeSeconds < 300)
        {
            Assert.InRange(aircraft.AltitudeFt, 4990, 5010);
            world.Advance(World.TickSeconds);
        }

        Assert.True(aircraft.GlideslopeCaptured);
    }

    [Fact]
    public void A_direct_to_a_later_point_of_the_published_route_is_a_shortcut_that_still_descends_on_the_route()
    {
        // 桃園的 MARCH 接 ANKLE：不擠的時候讓它少飛一段。HOLMA1A 在三邊上：直飛四邊的 BALDA、許可進場，
        // 少飛三邊最外面那段，之後照路線上的高度、速度下降，一樣落地。
        double Fly(bool shortcut)
        {
            var aircraft = OnStar("HOLMA1A", "HOLMA", 4, "B738", 4000, 210);
            var world = NewWorld(aircraft);
            if (shortcut)
            {
                // 先叫直飛、之後才許可進場：許可時它正飛向 BALDA，從那一點接上路線。
                world.Issue(new ProceedDirect("KTR1", "BALDA"));
                world.Advance(15);
            }

            world.Issue(new ClearedApproach("KTR1", Rwy.Id));
            world.Issue(new ClearedToLand("KTR1", Rwy.Id));
            world.Advance(20);
            Assert.True(aircraft.OnApproachRoute);
            Assert.Equal(3000, aircraft.ClearedAltitudeFt);
            Assert.Equal(shortcut ? new[] { "BALDA", "FINOR" } : new[] { "HOLMA", "LIRKO", "BALDA", "FINOR" },
                aircraft.Route.Skip(aircraft.Route.ToList().FindIndex(p => p.Name == aircraft.NextFix!.Name)).Select(p => p.Name));
            double t = FlyUntilLanded(world);
            Assert.DoesNotContain(world.Events, e => e.Kind == SimEventKind.GoAround);
            Assert.True(Landed(world), $"shortcut {shortcut}: did not land");
            return t;
        }

        double full = Fly(false), cut = Fly(true);
        output.WriteLine($"full route {full / 60:F1} min, direct BALDA {cut / 60:F1} min");
        Assert.True(full - cut > 40, $"the shortcut saved only {full - cut:F0} s");
    }

    [Fact]
    public void A_vectored_aircraft_cleared_for_the_approach_stays_on_its_heading_and_altitude()
    {
        // 已經在雷達引導（給了航向）：許可進場只是讓 LOC 預位，不會自己飛回公告路線，也不會自己下降。
        var aircraft = OnStar("MIRRA1A", "MIRRA", 2, "B738", 6000, 210);
        var world = NewWorld(aircraft);
        world.Issue(new Transmit("KTR1", HeadingDeg: 200, AltitudeFt: 5000));
        world.Advance(15);
        int routeLength = aircraft.Route.Count;
        world.Issue(new ClearedApproach("KTR1", Rwy.Id));
        world.Advance(60);

        Assert.False(aircraft.OnApproachRoute);
        Assert.Equal(routeLength, aircraft.Route.Count);
        Assert.Equal(200, aircraft.HeadingDeg, 1);
        Assert.Equal(5000, aircraft.ClearedAltitudeFt);
        Assert.Equal(5000, aircraft.Pilot.Altitude?.ReadBack);
    }

    [Fact]
    public void Joining_the_published_route_replaces_an_earlier_altitude_but_one_said_with_the_clearance_still_holds()
    {
        // 先前叫它維持 5000：許可進場、接上路線後照路線高度下降，標籤上的 050 不見。
        var early = OnStar("TALON1A", "TALON", 6, "B738", 6000, 210);
        var world = NewWorld(early);
        world.Issue(new Transmit("KTR1", AltitudeFt: 5000));
        world.Advance(20);
        world.Issue(new ClearedApproach("KTR1", Rwy.Id));
        world.Advance(20);
        Assert.True(early.OnApproachRoute);
        Assert.Null(early.Pilot.Altitude);
        Assert.Equal(3000, early.ClearedAltitudeFt);

        // 同一句裡的高度（「descend to 5000 feet, cleared ILS approach」）是這次許可的一部分，照做。
        var same = OnStar("TALON1A", "TALON", 6, "B738", 6000, 210);
        var world2 = NewWorld(same);
        world2.Issue(new Transmit("KTR1", AltitudeFt: 5000));
        world2.Issue(new ClearedApproach("KTR1", Rwy.Id));
        world2.Advance(20);
        Assert.True(same.OnApproachRoute);
        Assert.Equal(5000, same.ClearedAltitudeFt);
    }
}
