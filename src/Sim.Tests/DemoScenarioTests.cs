using AtcSim.Sim.Data;

namespace AtcSim.Sim.Tests;

/// <summary>第一階段的驗收：沒有管制員介入時，每架到場飛機都照程序飛，並在限制高度與速度通過航點。</summary>
public class DemoScenarioTests
{
    private const double AltitudeToleranceFt = 150;
    private const double SpeedToleranceKt = 5;
    private const double LateralToleranceNm = 1.5;

    [Fact]
    public void A_turboprop_enters_below_its_maximum_speed_while_jets_fly_the_published_250()
    {
        // 入口的 250 節是上限。ATR72 的最大速度（VMO）就是 250 節，平常不會貼著它飛。
        var catalog = DataCatalog.LoadEmbedded();
        var world = World.FromScenario(catalog, "demo");
        var entry = new Dictionary<string, (string Type, double Speed)>();
        while (world.TimeSeconds < 25 * 60)
        {
            world.Advance(World.TickSeconds);
            foreach (var aircraft in world.Aircraft)
            {
                entry.TryAdd(aircraft.Callsign, (aircraft.Type.Icao, aircraft.IasKt));
            }
        }

        Assert.All(entry.Values.Where(e => e.Type == "AT76"), e => Assert.Equal(230, e.Speed, 1));
        Assert.All(entry.Values.Where(e => e.Type == "B738"), e => Assert.Equal(250, e.Speed, 1));
        Assert.Contains(entry.Values, e => e.Type == "AT76");
    }

    [Fact]
    public void Every_arrival_crosses_each_fix_at_its_published_altitude_and_speed()
    {
        var catalog = DataCatalog.LoadEmbedded();
        var world = World.FromScenario(catalog, "demo");
        var closest = new Dictionary<(string Callsign, int Index), (double Distance, double Alt, double Speed)>();
        var seen = new Dictionary<string, Aircraft>();

        while (world.TimeSeconds < 25 * 60)
        {
            world.Advance(World.TickSeconds);
            foreach (var aircraft in world.Aircraft)
            {
                seen[aircraft.Callsign] = aircraft;
                for (int i = 0; i < aircraft.Route.Count; i++)
                {
                    double d = Vec2.Distance(aircraft.Position, aircraft.Route[i].Pos);
                    var key = (aircraft.Callsign, i);
                    if (!closest.TryGetValue(key, out var best) || d < best.Distance)
                    {
                        closest[key] = (d, aircraft.AltitudeFt, aircraft.IasKt);
                    }
                }
            }
        }

        Assert.Equal(catalog.Scenarios["demo"].Spawns.Count, seen.Count);

        var failures = new List<string>();
        foreach (var aircraft in seen.Values)
        {
            Assert.Null(aircraft.NextFix); // 25 分鐘內每架都飛完程序

            for (int i = 1; i < aircraft.Route.Count; i++)
            {
                var fix = aircraft.Route[i];
                var (distance, alt, speed) = closest[(aircraft.Callsign, i)];
                string at = $"{aircraft.Callsign} ({aircraft.Type.Icao}) at {fix.Name}";

                if (distance > LateralToleranceNm)
                {
                    failures.Add($"{at}: passed {distance:F2}nm away");
                }

                if (fix.AltFt is { } a && Math.Abs(alt - a) > AltitudeToleranceFt)
                {
                    failures.Add($"{at}: altitude {alt:F0}ft, published {a}");
                }

                if (fix.SpeedKt is { } s && speed > s + SpeedToleranceKt)
                {
                    failures.Add($"{at}: speed {speed:F0}kt, published {s}");
                }
            }
        }

        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }
}
