using AtcSim.Sim.Data;

namespace AtcSim.Sim.Tests;

internal static class TestAircraft
{
    public static readonly AircraftType Jet = new("TEST", WakeCategory.Medium,
        ClimbFpm: 2000, DescentFpm: 2000, AccelKtPerSec: 1.5, DecelKtPerSec: 1.0, MinSpeedKt: 140, MaxSpeedKt: 340,
        ApproachSpeedKt: 140, RotateSpeedKt: 150);

    public static Aircraft At(double altitudeFt, double iasKt, double headingDeg = 0, IReadOnlyList<RoutePoint>? route = null) =>
        new("TST1", Jet, new Vec2(0, 0), headingDeg, altitudeFt, iasKt, route);

    public static World WorldWith(Aircraft aircraft)
    {
        var world = new World();
        world.Add(aircraft);
        return world;
    }
}
