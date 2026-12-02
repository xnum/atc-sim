using AtcSim.Sim.Data;

namespace AtcSim.Sim.Tests;

public class RadioVoicePlanTests
{
    private static readonly DataCatalog Catalog = DataCatalog.LoadEmbedded();

    private static IEnumerable<string> Callsigns() =>
        Catalog.Airlines.Keys.SelectMany(code => Enumerable.Range(1, 400).Select(n => $"{code}{n}"));

    private static readonly IReadOnlySet<int> None = new HashSet<int>();

    [Theory]
    [InlineData(RadioVoicePlan.DefaultControllerSpeaker)]
    [InlineData(0)]
    [InlineData(500)]
    public void Each_aircraft_keeps_its_own_voice_and_never_sounds_like_the_controller(int controller)
    {
        // 頻率上要聽得出是哪一架在講：同一架每次同一個聲音，不同飛機多半不同，飛行員不會用管制員的聲音（管制員的聲音玩家可以換）。
        var callsigns = Callsigns().ToList();
        var speakers = callsigns.Select(c => RadioVoicePlan.PilotSpeaker(c, controller, None)).ToList();

        Assert.Equal(speakers, callsigns.Select(c => RadioVoicePlan.PilotSpeaker(c, controller, None)));
        Assert.DoesNotContain(controller, speakers);
        Assert.All(speakers, s => Assert.InRange(s, 0, RadioVoicePlan.Speakers - 1));
        Assert.True(speakers.Distinct().Count() > RadioVoicePlan.Speakers * 0.9, "pilots should be spread over the speakers");
        var demo = new[] { "CAL101", "CPA205", "MDA306", "ANA104", "UIA303", "EVA202" }.Select(c => RadioVoicePlan.PilotSpeaker(c, controller, None));
        Assert.Equal(6, demo.Distinct().Count());
    }

    [Fact]
    public void A_voice_the_player_excluded_is_never_heard_again_and_other_aircraft_keep_theirs()
    {
        // 玩家在設定頁把難聽的聲音排除：用到它的飛機換一個聲音，其他飛機的聲音不變（不然排除一個，整個頻率的人都換聲音）。
        var callsigns = Callsigns().ToList();
        var before = callsigns.ToDictionary(c => c, c => RadioVoicePlan.PilotSpeaker(c, 3, None));
        var excluded = before.Values.Distinct().Take(100).ToHashSet();

        foreach (string c in callsigns)
        {
            int after = RadioVoicePlan.PilotSpeaker(c, 3, excluded);
            Assert.DoesNotContain(after, excluded);
            Assert.NotEqual(3, after);
            if (!excluded.Contains(before[c]))
            {
                Assert.Equal(before[c], after);
            }
        }
    }

    [Fact]
    public void Excluding_every_voice_still_gives_each_pilot_a_voice_other_than_the_controller()
    {
        // 排除清單是玩家點出來的，排到一個不剩也不能卡住遊戲。
        var all = Enumerable.Range(0, RadioVoicePlan.Speakers).ToHashSet();
        var speakers = Callsigns().Select(c => RadioVoicePlan.PilotSpeaker(c, 3, all)).ToList();

        Assert.DoesNotContain(3, speakers);
        Assert.True(speakers.Distinct().Count() > 100, "pilots should still sound different from each other");
    }

    [Fact]
    public void A_line_is_stretched_to_its_frequency_time_but_never_rushed_into_mumble()
    {
        // 平常：念的長度跟著占用時間（留 5%，扣掉合成延遲）。
        Assert.Equal((4.4 * RadioVoicePlan.Fill - RadioVoicePlan.LatencySec) / 4, RadioVoicePlan.LengthScale(4, 4.4)!.Value, 6);

        // 倍速高、占用時間短：最多壓到 0.6 倍；壓到底還超過太多就不念，不念含糊的半句。
        Assert.Equal(RadioVoicePlan.MinLengthScale, RadioVoicePlan.LengthScale(4, 2.4));
        Assert.Null(RadioVoicePlan.LengthScale(4, 1.5));

        // 短句、占用時間長：最多拉到 1.4 倍，不拖腔。
        Assert.Equal(RadioVoicePlan.MaxLengthScale, RadioVoicePlan.LengthScale(2, 6));
    }
}
