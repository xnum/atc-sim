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
        Assert.All(seen, a =>
        {
            var airline = Catalog.Airlines[a.Callsign[..3]];
            Assert.Contains(a.Type.Icao, airline.Fleet);
            Assert.Equal($"{airline.Telephony} {a.Callsign[3..]}", a.SpokenCallsign);
        });
        Assert.True(seen.Select(a => a.Callsign[..3]).Distinct().Count() >= 5, "traffic should mix several airlines");
    }
}
