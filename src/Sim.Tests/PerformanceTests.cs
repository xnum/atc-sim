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
    public void Descending_and_slowing_at_once_saves_the_slowing_for_after_the_descent()
    {
        // 「下降 3000、減速 180」一起給：慢車的阻力幾乎都拿去下降，降完才減得下來。
        // 平飛 70 秒就能減 70 節，邊降邊減要拖到降完之後，管制員得提早給速度。
        var aircraft = At(altitudeFt: 8000, iasKt: 250);
        var world = WorldWith(aircraft);
        world.Issue(new Transmit(aircraft.Callsign, AltitudeFt: 3000, SpeedKt: 180));

        while (aircraft.AltitudeFt > 3000 + Tolerance)
        {
            world.Advance(World.TickSeconds);
        }

        Assert.True(world.TimeSeconds < 160, $"descent itself slowed to {world.TimeSeconds:F0}s"); // 下降率不因要減速而變慢
        double afterDescent = aircraft.IasKt;
        Assert.True(afterDescent > 220, $"already at {afterDescent:F0}kt after the descent");

        world.Advance(20);
        Assert.Equal(afterDescent - 20, aircraft.IasKt, Tolerance); // 平飛後照機型減速率
    }

    [Fact]
    public void A_slow_clean_jet_cannot_descend_at_its_full_rate_without_speeding_up()
    {
        // 慢的時候同樣的下降率是更陡的角度，要的阻力超過乾淨外形加減速板給得出來的，只好降慢一點。
        var aircraft = At(altitudeFt: 6000, iasKt: 160);
        var world = WorldWith(aircraft);
        world.Issue(new AssignAltitude(aircraft.Callsign, 2000));

        world.Advance(10);

        Assert.InRange(-aircraft.VerticalSpeedFpm, 1000, 1600);
        Assert.Equal(160, aircraft.IasKt, Tolerance);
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
