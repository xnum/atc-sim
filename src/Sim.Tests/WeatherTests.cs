using System.Text.RegularExpressions;
using AtcSim.Sim.Data;

namespace AtcSim.Sim.Tests;

/// <summary>
/// 風、QNH、ATIS：真實的落地、起飛許可幾乎都帶風，報到帶 ATIS 代號，回 radar contact 給 QNH（見 docs/transcript-research.md）。
/// 遊戲只有一條跑道、不換跑道，所以風一定要在逆風那一側，不能叫飛機順風落地。
/// </summary>
public class WeatherTests
{
    /// <summary>塔台報風的說法：「wind 040 degrees 8 knots」「… gusting 22」「wind calm」。</summary>
    public const string WindPattern = @"(wind \d{3} degrees \d+ knots( gusting \d+)?|wind calm)";

    private static readonly DataCatalog Catalog = DataCatalog.LoadEmbedded();
    private static readonly AirportData Airport = Catalog.Airports["ZKES"];
    private static readonly Runway Rwy = Airport.Runways[0];
    private static readonly AircraftType B738 = Catalog.AircraftTypes["B738"];

    [Fact]
    public void The_wind_always_favours_the_only_runway()
    {
        for (int seed = 0; seed < 50; seed++)
        {
            var weather = new Weather(seed, Rwy.CourseDeg);
            for (double t = 0; t < 24 * 3600; t += 30)
            {
                var wind = weather.WindNow(t);
                if (!wind.Calm)
                {
                    double off = Math.Abs(Heading.ShortestDelta(Rwy.CourseDeg, wind.DirDeg));
                    Assert.True(off <= 70, $"seed {seed} at {t}s: wind {wind.DirDeg}° is {off:0}° off runway {Rwy.Id}");
                }
            }
        }
    }

    [Fact]
    public void A_new_ATIS_comes_out_every_half_hour_with_the_next_letter_and_a_QNH_that_drifts_slowly()
    {
        var weather = new Weather(seed: 4, Rwy.CourseDeg);
        var previous = weather.Atis(0);
        Assert.Same(previous, weather.Atis(Weather.AtisPeriodSec - 1));
        for (int period = 1; period < 60; period++)
        {
            var atis = weather.Atis(period * Weather.AtisPeriodSec);
            Assert.Equal(previous.Letter == 'Z' ? 'A' : (char)(previous.Letter + 1), atis.Letter);
            Assert.InRange(atis.Qnh - previous.Qnh, -1, 1);
            previous = atis;
        }
    }

    [Fact]
    public void Takeoff_clearances_carry_the_wind_and_readbacks_leave_it_out()
    {
        var world = new World(Airport);
        var departure = Aircraft.Departure("KTR1", B738, Rwy, Array.Empty<RoutePoint>(), "NORTA1D");
        world.Add(departure);
        world.Issue(new ClearedForTakeoff("KTR1"));
        world.Advance(10);

        Assert.Matches($"^KTR1, runway 05, cleared for take-off, {WindPattern}$", world.Radio[0].Text);
        Assert.Equal("Cleared for take-off runway 05, KTR1", world.Radio[1].Text);
    }

    [Fact]
    public void Continue_approach_tells_a_following_arrival_its_number_in_the_landing_order()
    {
        // 羽田塔台：「JAL166 Tokyo TOWER, No.2, RUNWAY 34R continue approach wind 320/8」。
        var world = new World(Airport);
        foreach (var (cs, nm) in new[] { ("KTR1", 6.0), ("KTR2", 10.0) })
        {
            world.Add(new Aircraft(cs, B738, Rwy.Threshold.Move(Rwy.CourseDeg + 180, nm), Rwy.CourseDeg,
                Math.Min(3000, Ils.GlidepathFt(Rwy, nm) - 150), 160));
            world.Issue(new ClearedApproach(cs, Rwy.Id));
        }

        world.Advance(20);
        world.Issue(new ContinueApproach("KTR1", Rwy.Id));
        world.Issue(new ContinueApproach("KTR2", Rwy.Id));
        world.Advance(20);

        var said = world.Radio.Where(m => m.Speaker == Speaker.Controller && m.Text.Contains("continue approach")).ToList();
        Assert.Matches($"^KTR1, runway 05, continue approach, {WindPattern}$", said.Single(m => m.Callsign == "KTR1").Text);
        Assert.Matches($"^KTR2, number 2, runway 05, continue approach, {WindPattern}$", said.Single(m => m.Callsign == "KTR2").Text);
    }

    [Fact]
    public void QNH_and_the_wind_are_spoken_the_ICAO_way()
    {
        Assert.Equal("Dynasty one zero one, Kestrel Approach, radar contact, QNH one zero one six",
            RadioSpeech.Spoken("Dynasty 101, Kestrel Approach, radar contact, QNH 1016"));
        Assert.Equal("runway zero five, cleared to land, wind zero four zero degrees one two knots gusting two two",
            RadioSpeech.Spoken("runway 05, cleared to land, wind 040 degrees 12 knots gusting 22"));
    }
}
