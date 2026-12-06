using AtcSim.Sim.Data;

namespace AtcSim.Sim.Tests;

/// <summary>
/// 到場進度條架：飛機進來前先出現預告條（像真實系統提早印出進度條），讓玩家能先想順序。
/// 預告的內容一定要和真的進來的飛機一樣，不然預告條就是在騙人。
/// </summary>
public class ArrivalNoticeTests
{
    private static readonly DataCatalog Catalog = DataCatalog.LoadEmbedded();
    private static readonly AirportData Airport = Catalog.Airports["ZKES"];
    private static readonly Runway Rwy = Airport.Runways[0];

    [Fact]
    public void Every_arrival_is_announced_three_minutes_ahead_as_exactly_what_shows_up()
    {
        // 沒人管制：到場飛機照程序飛，同一條程序的下一架常會碰到入口有人，要等。
        // 種子 9：三小時裡有兩架碰到入口有人（照班表後很少見，多數種子一次都沒有）。
        var world = World.WithTraffic(Catalog, "ZKES", TrafficLevel.Heavy, seed: 9);
        var announced = new Dictionary<string, (ExpectedArrival Info, double FirstSeen)>();
        var arrived = new HashSet<string>();
        int held = 0;

        while (world.TimeSeconds < 3 * 3600)
        {
            world.Advance(1);
            foreach (var e in world.ExpectedArrivals)
            {
                announced.TryAdd(e.Callsign, (e, world.TimeSeconds));
            }

            foreach (var a in world.Aircraft.Where(a => !a.IsDeparture && arrived.Add(a.Callsign)))
            {
                Assert.True(announced.TryGetValue(a.Callsign, out var notice), $"{a.Callsign} showed up unannounced");
                var (info, firstSeen) = notice;
                Assert.Equal(info.Type, a.Type);
                Assert.Equal(info.Star, a.Procedure);
                var entry = Airport.Fixes.First(f => f.Name == info.EntryFix).Pos;
                Assert.True(Vec2.Distance(entry, a.Position) < 0.2, $"{a.Callsign} entered away from {info.EntryFix}");
                Assert.True(world.TimeSeconds >= info.DueSec, $"{a.Callsign} came early");
                // 開局時排定的頭幾架來不及提早 3 分鐘。
                if (info.DueSec >= World.ArrivalNoticeSec)
                {
                    Assert.True(world.TimeSeconds - firstSeen >= World.ArrivalNoticeSec - 1,
                        $"{a.Callsign} announced only {world.TimeSeconds - firstSeen:F0}s ahead");
                }

                if (world.TimeSeconds > info.DueSec + 5)
                {
                    held++; // 入口有人等了一下，仍然從預告的入口進來（上面已檢查）
                }
            }
        }

        Assert.True(arrived.Count > 40, $"only {arrived.Count} arrivals"); // 重交通照班表三小時：尖峰之後緩下來
        Assert.True(held > 0, "no arrival was ever held at a busy entry, so holding went untested");
    }

    [Fact]
    public void What_the_player_does_never_changes_which_arrivals_come_next()
    {
        // 一邊完全不管，離場隊伍滿了卡住；另一邊一直放離場，產生更多離場飛機。
        var idle = World.WithTraffic(Catalog, "ZKES", TrafficLevel.Heavy, seed: 11);
        var busy = World.WithTraffic(Catalog, "ZKES", TrafficLevel.Heavy, seed: 11);
        var idleSeen = new List<ExpectedArrival>();
        var busySeen = new List<ExpectedArrival>();
        int released = 0;

        while (idle.TimeSeconds < 2 * 3600)
        {
            idle.Advance(5);
            busy.Advance(5);
            if (busy.Aircraft.FirstOrDefault(a => a.Phase == FlightPhase.Holding) is { } next
                && !busy.IsRunwayOccupied(Rwy) && (long)busy.TimeSeconds % 60 == 0)
            {
                busy.Issue(new ClearedForTakeoff(next.Callsign));
                released++;
            }

            idleSeen.AddRange(idle.ExpectedArrivals.Where(e => idleSeen.All(s => s.Callsign != e.Callsign)));
            busySeen.AddRange(busy.ExpectedArrivals.Where(e => busySeen.All(s => s.Callsign != e.Callsign)));
        }

        Assert.True(released > 10, $"only {released} departures released");
        Assert.Equal(idleSeen, busySeen);
    }

    [Fact]
    public void Scenario_arrivals_are_announced_too()
    {
        var world = World.FromScenario(Catalog, "demo");
        world.Advance(30);

        // demo：CPA205 在 210 秒、MDA306 在 270 秒出現。SENDA1A 從 PELAN 進來。
        var expected = world.ExpectedArrivals.Select(e => e.Callsign).ToList();
        Assert.Contains("CPA205", expected);
        Assert.DoesNotContain("MDA306", expected);
        Assert.Equal("PELAN", world.ExpectedArrivals.Single(e => e.Callsign == "CPA205").EntryFix);
    }

    [Fact]
    public void An_established_aircraft_on_a_long_final_ranks_ahead_of_one_close_in_on_downwind()
    {
        var world = new World(Airport);
        var type = Catalog.AircraftTypes["B738"];
        var final = new Aircraft("FIN1", type, Rwy.Threshold.Move(Rwy.CourseDeg + 180, 12), Rwy.CourseDeg, 4000, 180);
        // 三邊：跑道旁 3 海浬，往反方向飛，直線距離近，卻還要飛很久。
        var downwind = new Aircraft("DWN1", type, Rwy.Threshold.Move(Rwy.CourseDeg + 90, 3), Rwy.CourseDeg + 180, 3000, 200);
        var far = new Aircraft("FAR1", type, Rwy.Threshold.Move(Rwy.CourseDeg + 210, 25), Rwy.CourseDeg, 8000, 250);
        world.Add(far);
        world.Add(downwind);
        world.Add(final);
        world.Issue(new ClearedApproach("FIN1", Rwy.Id));
        for (int i = 0; i < 40 && !final.LocalizerCaptured; i++)
        {
            world.Advance(World.TickSeconds);
        }

        Assert.True(final.LocalizerCaptured);
        Assert.Equal(new[] { "FIN1", "DWN1", "FAR1" }, world.ArrivalOrder().Select(a => a.Callsign));
    }
}
