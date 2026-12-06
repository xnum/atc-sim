using AtcSim.Sim.Data;

namespace AtcSim.Sim.Tests;

/// <summary>
/// 中、重交通照真實機場的每小時班表加快播放（2026-12-06 使用者：輕太作業感、中太難、重單跑道根本跑不動，要更符合現實的班表）。
/// </summary>
public class TrafficScheduleTests
{
    private static readonly DataCatalog Catalog = DataCatalog.LoadEmbedded();

    /// <summary>每一架排定的到場、離場時間（不靠玩家：等待點一有飛機就放行，隊伍不會滿）。</summary>
    private static (List<double> Arrivals, List<double> Departures) Schedule(TrafficLevel level, int seed, double untilSec)
    {
        var world = World.WithTraffic(Catalog, "ZKES", level, seed, Catalog.Pilot.WithMistakes(0));
        var arrivals = new Dictionary<string, double>();
        var departures = new Dictionary<string, double>();
        while (world.TimeSeconds < untilSec)
        {
            foreach (var e in world.ExpectedArrivals)
            {
                arrivals.TryAdd(e.Callsign, e.DueSec);
            }

            foreach (var d in world.TaxiingDepartures)
            {
                departures.TryAdd(d.Callsign, d.DueSec);
            }

            foreach (var h in world.Aircraft.Where(a => a.Phase == FlightPhase.Holding
                && SpecialCommands.IsAvailable(world, a, SpecialCommand.ClearedForTakeoff)).ToList())
            {
                world.Issue(new ClearedForTakeoff(h.Callsign));
            }

            world.Advance(20); // 預告條提早三分鐘、滑行中的提早 DepartureTaxiSec 出現，20 秒一步不會漏
        }

        return (arrivals.Values.Where(t => t < untilSec).ToList(), departures.Values.Where(t => t < untilSec).ToList());
    }

    /// <summary>
    /// 真實班表到場和離場的高峰錯開（高雄 13 點到場 11、離場 7，14 點到場 8、離場 10）。
    /// 中交通從 13 點開始、加快 1.8 倍：開局 33 分鐘到場多，接下來 33 分鐘離場多，玩家要換一種做法。
    /// </summary>
    [Fact]
    public void Medium_traffic_follows_the_real_schedule_where_the_arrival_peak_comes_before_the_departure_peak()
    {
        double hourSec = 3600 / TrafficSettings.For(TrafficLevel.Medium).ScheduleSpeedup;
        int arrivalsFirst = 0, departuresFirst = 0, arrivalsSecond = 0, departuresSecond = 0;
        foreach (int seed in Enumerable.Range(1, 4))
        {
            var (arrivals, departures) = Schedule(TrafficLevel.Medium, seed, 2 * hourSec);
            arrivalsFirst += arrivals.Count(t => t < hourSec);
            departuresFirst += departures.Count(t => t < hourSec);
            arrivalsSecond += arrivals.Count(t => t >= hourSec);
            departuresSecond += departures.Count(t => t >= hourSec);
        }

        Assert.True(arrivalsFirst > departuresFirst * 1.2, $"13:00 hour: {arrivalsFirst} arrivals vs {departuresFirst} departures");
        Assert.True(departuresSecond > arrivalsSecond * 1.1, $"14:00 hour: {arrivalsSecond} arrivals vs {departuresSecond} departures");
    }

    /// <summary>
    /// 單跑道混合運轉一小時約 40 架次就是上限（2026-12-06 以前的重交通排到 54，使用者：「單跑道你理論算都運作不來」）。
    /// 每一級排出來最忙的一小時都不能超過。
    /// </summary>
    [Theory]
    [InlineData(TrafficLevel.Light)]
    [InlineData(TrafficLevel.Medium)]
    [InlineData(TrafficLevel.Heavy)]
    public void No_level_schedules_more_in_an_hour_than_a_single_runway_can_take(TrafficLevel level)
    {
        foreach (int seed in Enumerable.Range(1, 2))
        {
            var (arrivals, departures) = Schedule(level, seed, 2 * 3600);
            var all = arrivals.Concat(departures).ToList();
            int busiest = all.Max(t => all.Count(u => u >= t && u < t + 3600));
            Assert.True(busiest <= 42, $"{level} seed {seed}: {busiest} movements in one hour");
        }
    }

    /// <summary>重交通是同一份班表放得更快，所以一定比中交通忙；中交通開局一小時要比輕交通忙，不然沒有分級。</summary>
    [Fact]
    public void Each_level_is_busier_than_the_one_below_in_the_first_hour()
    {
        int Count(TrafficLevel level) => Enumerable.Range(1, 3).Sum(seed =>
        {
            var (arrivals, departures) = Schedule(level, seed, 3600);
            return arrivals.Count + departures.Count;
        });

        int light = Count(TrafficLevel.Light), medium = Count(TrafficLevel.Medium), heavy = Count(TrafficLevel.Heavy);
        Assert.True(light < medium && medium < heavy, $"light {light}, medium {medium}, heavy {heavy}");
    }
}
