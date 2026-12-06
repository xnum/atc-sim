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
    public void A_line_is_sped_up_to_fit_its_frequency_time_but_never_slowed_down()
    {
        // 平常：比占用時間長的句子念快一點，在占用時間內念完（留 5%，扣掉加速的時間），下一句才不用等。
        Assert.Equal(4.4 / (4.4 * RadioVoicePlan.Fill - RadioVoicePlan.LatencySec), RadioVoicePlan.Tempo(4.4, 4.4)!.Value, 6);

        // 短句照自然語速念，不拉長拖腔；念完頻率還占著沒關係。
        Assert.Equal(1, RadioVoicePlan.Tempo(2, 6));
    }

    [Fact]
    public void At_double_speed_an_ordinary_line_is_still_spoken()
    {
        // 2× 時占用時間減半，Piper 自然語速平均是占用時間的 1.1 倍（規則機器人一小時 719 句）：要念快約 2.3 倍。
        // 使用者試聽選的上限（長度剩 0.45）念這種句子只晚一點點，不會被跳過；Piper 自己最多壓到 0.58，原本這裡跳掉約三成。
        double occupancy = 6, natural = 1.1 * occupancy, target = occupancy / 2;
        Assert.Equal(RadioVoicePlan.MaxTempo, RadioVoicePlan.Tempo(natural, target));
        Assert.True(natural / RadioVoicePlan.MaxTempo - target < 0.5, "an ordinary line at 2x should end within half a second of its frequency time");
    }

    [Fact]
    public void A_line_waiting_for_the_previous_one_to_finish_is_spoken_faster_to_catch_up()
    {
        // 2026-12-06 使用者回報：到場機報到念到一半，就變成管制員對另一架講話。聲音念得比占用時間長時，
        // 下一句不再打斷它，而是等它念完：等了多久，這句就念快多少，盡量還是在自己的占用時間內念完。
        double onTime = RadioVoicePlan.Tempo(6, 6)!.Value;
        double afterWaiting = RadioVoicePlan.Tempo(6, 6, elapsedSec: 1.5)!.Value;
        Assert.Equal(6 / (6 * RadioVoicePlan.Fill - 1.5 - RadioVoicePlan.LatencySec), afterWaiting, 6);
        Assert.True(afterWaiting > onTime);

        // 量到最慢的一句（自然語速是占用時間的 1.66 倍），1× 時在占用時間內念完。
        Assert.True(6 * 1.66 / RadioVoicePlan.Tempo(6 * 1.66, 6)!.Value <= 6);
    }

    [Fact]
    public void A_line_is_dropped_only_when_the_voice_has_fallen_too_far_behind()
    {
        // 念不過來時聲音越拖越落後字幕：最快也要晚超過 MaxLagSec 才念完的就不念。
        double natural = 4, target = 1;
        double limit = target + RadioVoicePlan.MaxLagSec - RadioVoicePlan.LatencySec - natural / RadioVoicePlan.MaxTempo;
        Assert.NotNull(RadioVoicePlan.Tempo(natural, target, limit - 0.01));
        Assert.Null(RadioVoicePlan.Tempo(natural, target, limit + 0.01));
    }
}
