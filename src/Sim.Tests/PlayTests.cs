using AtcSim.Play;
using AtcSim.Sim.Data;

namespace AtcSim.Sim.Tests;

/// <summary>
/// 文字試玩（src/Play）：給模型試玩用的介面。它說的心得只有在介面和遊戲一樣時才算數——
/// 能下的指令和畫面上點得出來的一樣、分好幾次執行玩出來的局面和一口氣玩的一樣。
/// </summary>
public class PlayTests
{
    private static readonly DataCatalog Catalog = DataCatalog.LoadEmbedded();
    private static readonly AirportData Airport = Catalog.Airports["ZKES"];
    private static readonly Runway Rwy = Airport.Runways[0];

    /// <summary>
    /// 每次執行都是新程序，從存檔重播回來接著玩。重播少了什麼（指令、排序、提示），之後的局面就和真的玩下去不一樣，
    /// 試玩者看到的就不是遊戲會發生的事。
    /// </summary>
    [Fact]
    public void Playing_across_separate_runs_ends_where_one_continuous_run_does()
    {
        string path = Path.Combine(Path.GetTempPath(), $"atc-play-{Guid.NewGuid():N}.json");
        try
        {
            var continuous = Session.New(Catalog, TrafficLevel.Medium, 4);
            var split = Session.New(Catalog, TrafficLevel.Medium, 4);
            split.SaveTo(path);
            for (int turn = 0; turn < 300 && continuous.World.TimeSeconds < 25 * 60; turn++)
            {
                Turn(continuous);

                split = Session.Open(Catalog, path);
                Turn(split);
                split.SaveTo(path);
            }

            Assert.True(continuous.World.TimeSeconds >= 25 * 60, $"only reached {continuous.World.TimeSeconds}s");
            Assert.Contains(continuous.World.Events, e => e.Kind == SimEventKind.Landed);
            Assert.Equal(continuous.World.Fingerprint(), split.World.Fingerprint());
            Assert.Equal(continuous.World.Radio.Select(m => m.Text), split.World.Radio.Select(m => m.Text));
            Assert.Equal(continuous.State.SeenTips, split.State.SeenTips);
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".meta.json");
        }
    }

    /// <summary>一個很笨的玩家：每架到場機一來就下降、減速、許可進場，跑道上方的給落地許可，離場機一到就放行；也排一次順序。</summary>
    private static void Turn(Session s)
    {
        var w = s.World;
        foreach (var a in w.Aircraft.ToList())
        {
            foreach (string line in new[] { $"{a.Callsign} A030 S180 ILS", $"{a.Callsign} LAND", $"{a.Callsign} TKOF", $"{a.Callsign} ANS" })
            {
                if (Orders.Parse(w, line) is { Error: null } ok)
                {
                    foreach (var c in ok.Commands)
                    {
                        w.Issue(c);
                    }
                }
            }
        }

        if (w.TimeSeconds is > 300 and < 330 && w.ArrivalOrder().Count >= 2)
        {
            Assert.Null(Orders.Sequence(w, new[] { w.ArrivalOrder()[^1].Callsign }));
        }

        s.Wait(30);
    }

    private static Aircraft Arrival(string callsign, string type = "B738") =>
        new(callsign, Catalog.AircraftTypes[type], Rwy.Threshold.Move(230, 15), 50, 6000, 210);

    private static Aircraft Departure(string callsign) =>
        Aircraft.Departure(callsign, Catalog.AircraftTypes["B738"], Rwy,
            new[] { new RoutePoint("KEWIN", Airport.Fixes.First(f => f.Name == "KEWIN").Pos, 7000, null) }, "NORTA1D");

    private static World Setup(params Aircraft[] aircraft)
    {
        var world = new World(Airport);
        foreach (var a in aircraft)
        {
            world.Add(a);
        }

        return world;
    }

    /// <summary>面板和選單上點得出來的，寫成文字就是遊戲會送的那幾個指令（同一句講出去）。</summary>
    [Fact]
    public void A_line_becomes_the_commands_the_panel_and_menu_would_send()
    {
        var world = Setup(Arrival("CAL1"), Departure("KTR1"));

        Assert.Equal(new Command[] { new Transmit("CAL1", 270, TurnDirection.Left, 3000, 180, 4), new ClearedApproach("CAL1", "05") },
            Orders.Parse(world, "cal1 h270l a030 s180/4 ils").Commands);
        Assert.Equal(new Command[] { new Transmit("CAL1", AltitudeFt: 4000) }, Orders.Parse(world, "CAL1 A4000").Commands);
        Assert.Equal(new Command[] { new HoldAt("CAL1", "SENDA") }, Orders.Parse(world, "CAL1 HOLD SENDA").Commands);
        Assert.Equal(new Command[] { new Orbit("CAL1", TurnDirection.Right) }, Orders.Parse(world, "CAL1 ORBIT R").Commands);
        Assert.Equal(new Command[] { new ClearedForTakeoff("KTR1") }, Orders.Parse(world, "KTR1 TKOF").Commands);
    }

    /// <summary>
    /// 畫面上點不出來的，文字也不能下：不然試玩者會用遊戲沒有的操作，心得就不算數。每一條都對到畫面上的一個限制。
    /// </summary>
    [Theory]
    [InlineData("KTR1 H270", "不在空中")] // 等待點的離場機只在進度條上，面板打不開
    [InlineData("CAL1 H273", "5 度一格")]
    [InlineData("CAL1 A025", "1000 呎一格")]
    [InlineData("CAL1 A170", "A020 到 A160")]
    [InlineData("ATR1 S260", "只能指定 120 到 250 節")] // 機型飛不了的速度格子是灰的
    [InlineData("CAL1 S125", "10 節一格")]
    [InlineData("CAL1 DCT NOWHERE", "航點名稱")]
    [InlineData("CAL1 ORBIT", "L 或 R")]
    [InlineData("CAL1 ANS", "沒有在等你回應")]
    [InlineData("CAL1 LAND", "現在不能 LAND")] // 還沒許可進場，選單上的許可落地是灰的
    [InlineData("CAL1 TKOF", "現在不能 TKOF")]
    [InlineData("KTR1 BEHIND", "現在不能 BEHIND")] // 五邊上沒有對準的落地機
    [InlineData("CAL1 FOO", "看不懂")]
    [InlineData("ZZZ9 A030", "不在你的頻率上")]
    [InlineData("CAL1", "要寫呼號再加指令")]
    public void What_the_screen_does_not_offer_is_refused(string line, string reason)
    {
        var world = Setup(Arrival("CAL1"), Arrival("ATR1", "AT76"), Departure("KTR1"));
        var parsed = Orders.Parse(world, line);
        Assert.Empty(parsed.Commands);
        Assert.Contains(reason, parsed.Error);
    }

    /// <summary>跑道上有人時選單上的許可落地是灰的，並寫出原因；文字也要給同樣的原因，玩家才知道該等什麼。</summary>
    [Fact]
    public void A_landing_clearance_on_an_occupied_runway_is_refused_with_the_reason()
    {
        var arrival = Arrival("CAL1");
        var world = Setup(arrival, Departure("KTR1"));
        world.Issue(new ClearedApproach("CAL1", "05"));
        world.Issue(new LineUpAndWait("KTR1"));
        world.Advance(40);
        Assert.Equal(FlightPhase.LinedUp, world.Aircraft.First(a => a.Callsign == "KTR1").Phase);

        Assert.Contains("KTR1 在跑道上等待", Orders.Parse(world, "CAL1 LAND").Error);
        Assert.Contains("已經許可過進場", Orders.Parse(world, "CAL1 ILS").Error);
        Assert.Equal(new Command[] { new ContinueApproach("CAL1", "05") }, Orders.Parse(world, "CAL1 CONT").Commands);
    }

    /// <summary>右鍵選單每一項都要有文字指令：選單加了新的一項卻忘了這裡，試玩者就少一種遊戲裡有的操作。</summary>
    [Fact]
    public void Every_menu_item_has_a_text_verb()
    {
        Assert.Equal(Enum.GetValues<SpecialCommand>().ToHashSet(), Orders.Verbs.Keys.ToHashSet());
        Assert.Equal(Orders.Verbs.Count, Orders.Verbs.Values.Distinct().Count());
    }
}
