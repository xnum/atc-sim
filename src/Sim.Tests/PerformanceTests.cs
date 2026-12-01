using static AtcSim.Sim.Tests.TestAircraft;

namespace AtcSim.Sim.Tests;

public class PerformanceTests
{
    private const double Tolerance = 1e-6;

    [Fact]
    public void Descends_at_its_type_rate_and_levels_off_at_the_cleared_altitude()
    {
        // 測試機型下降率 2000 fpm：降 5000 呎要 2.5 分鐘，管制員要算進去。
        var aircraft = At(altitudeFt: 11000, iasKt: 250);
        var world = WorldWith(aircraft);
        world.Issue(new AssignAltitude(aircraft.Callsign, 6000));

        world.Advance(75);
        Assert.Equal(8500, aircraft.AltitudeFt, Tolerance);

        world.Advance(75);
        Assert.Equal(6000, aircraft.AltitudeFt, Tolerance);

        world.Advance(60);
        Assert.Equal(6000, aircraft.AltitudeFt, Tolerance);
    }

    [Fact]
    public void Slows_down_at_its_type_deceleration_rate()
    {
        // 減速不是瞬間的：從 250 減到 210 要 40 秒，這段時間還在用高速縮短間隔。
        var aircraft = At(altitudeFt: 8000, iasKt: 250);
        var world = WorldWith(aircraft);
        world.Issue(new AssignSpeed(aircraft.Callsign, 210));

        world.Advance(20);
        Assert.Equal(230, aircraft.IasKt, Tolerance);

        world.Advance(20);
        Assert.Equal(210, aircraft.IasKt, Tolerance);
    }

    [Fact]
    public void Never_exceeds_250_knots_below_10000_feet()
    {
        var aircraft = At(altitudeFt: 8000, iasKt: 240);
        var world = WorldWith(aircraft);
        world.Issue(new AssignSpeed(aircraft.Callsign, 280));

        world.Advance(60);

        Assert.Equal(Aircraft.SpeedLimitBelow10000Kt, aircraft.IasKt, Tolerance);
    }
}
