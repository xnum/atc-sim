using AtcSim.Sim.Data;

namespace AtcSim.Sim.Tests;

/// <summary>
/// 真實航空公司：雷達上寫 ICAO 三碼（CAL101），無線電上唸通話代號（Dynasty 101），
/// 而且每家只飛自己機隊裡真的有的機型，懂飛機的玩家才不會出戲。
/// </summary>
public class AirlineTests
{
    private static readonly DataCatalog Catalog = DataCatalog.LoadEmbedded();

    [Fact]
    public void The_radio_uses_the_telephony_designator_while_the_label_keeps_the_ICAO_callsign()
    {
        var aircraft = new Aircraft("CAL101", Catalog.AircraftTypes["B738"], new Vec2(0, 20), 180, 6000, 220,
            spokenCallsign: Catalog.SpokenCallsign("CAL101"));
        var world = new World();
        world.Add(aircraft);

        world.Issue(new Transmit(aircraft.Callsign, AltitudeFt: 4000));
        world.Advance(1);

        Assert.All(world.Radio, m => Assert.Equal("CAL101", m.Callsign)); // 對話框靠這個找飛機
        Assert.Equal(Speaker.Controller, world.Radio[0].Speaker);
        Assert.StartsWith("Dynasty 101, descend", world.Radio[0].Text);
        Assert.Equal(Speaker.Pilot, world.Radio[1].Speaker);
        Assert.EndsWith(", Dynasty 101", world.Radio[1].Text);
    }

    [Fact]
    public void A_medium_airport_sees_mostly_narrowbody_jets_regional_turboprops_and_only_a_few_heavies()
    {
        // ZKES 只有一條 3000 公尺跑道，規模像高雄、台中：737、A320 系列為主，ATR 飛國內線，廣體機是少數，
        // Heavy 一多尾流間隔就不像中型機場了。
        // 輕交通量固定不變（中、重照真實班表，晚上停飛）。沒人放行，離場機排滿就不再來，所以幾乎都是到場機。
        var world = World.WithTraffic(Catalog, "ZKES", TrafficLevel.Light, seed: 5);
        var seen = new HashSet<Aircraft>();
        for (int minute = 0; minute < 14 * 60; minute++)
        {
            world.Advance(60);
            seen.UnionWith(world.Aircraft);
        }

        double Share(Func<Aircraft, bool> which) => seen.Count(which) / (double)seen.Count;
        Assert.True(seen.Count > 200, $"only {seen.Count} aircraft");
        Assert.InRange(Share(a => a.Type.Wake == WakeCategory.Heavy), 0.05, 0.16);
        Assert.InRange(Share(a => a.Type.Icao == "AT76"), 0.22, 0.38);
        Assert.InRange(Share(a => a.Type.Wake == WakeCategory.Medium && a.Type.Icao != "AT76"), 0.5, 0.7);
    }

    [Fact]
    public void Nothing_on_the_radio_spells_out_the_ICAO_callsign()
    {
        // 飛行員自己決定重飛時的那句話也一樣唸通話代號。
        var rwy = Catalog.Airports["ZKES"].Runways[0];
        var aircraft = new Aircraft("CAL101", Catalog.AircraftTypes["B738"], rwy.Threshold.Move(rwy.CourseDeg + 180, 8), rwy.CourseDeg, 2600, 160,
            spokenCallsign: Catalog.SpokenCallsign("CAL101"));
        var world = new World(Catalog.Airports["ZKES"]);
        world.Add(aircraft);
        world.Issue(new ClearedApproach(aircraft.Callsign, "05"));

        world.Advance(300);

        Assert.Contains(world.Radio, m => m.Text == "Going around, no landing clearance, Dynasty 101");
        Assert.DoesNotContain(world.Radio, m => m.Text.Contains("CAL101"));
    }

    [Fact]
    public void An_unknown_prefix_is_spoken_as_written()
    {
        Assert.Equal("TST1", Catalog.SpokenCallsign("TST1"));
    }

    [Theory]
    [InlineData(TrafficLevel.Light, 1)]
    [InlineData(TrafficLevel.Heavy, 2)]
    public void Generated_traffic_only_flies_types_each_airline_really_operates(TrafficLevel level, int seed)
    {
        var world = World.WithTraffic(Catalog, "ZKES", level, seed);
        var seen = new List<Aircraft>();
        for (int minute = 0; minute < 120; minute++)
        {
            world.Advance(60);
            seen.AddRange(world.Aircraft.Where(a => !seen.Contains(a)));
        }

        Assert.True(seen.Count > 20, $"only {seen.Count} aircraft");
        var served = Catalog.Airports["ZKES"].Traffic!.Airlines;
        Assert.All(seen, a =>
        {
            Assert.Contains(a.Callsign[..3], served); // 日本空中通勤只飛日本國內，不會來
            var airline = Catalog.Airlines[a.Callsign[..3]];
            Assert.Contains(a.Type.Icao, airline.Fleet);
            Assert.Equal($"{airline.Telephony} {a.Callsign[3..]}", a.SpokenCallsign);
        });
        Assert.True(seen.Select(a => a.Callsign[..3]).Distinct().Count() >= 5, "traffic should mix several airlines");
    }
}
