using AtcSim.Sim.Data;

namespace AtcSim.Sim.Tests;

public class RadioVoicePlanTests
{
    private static readonly DataCatalog Catalog = DataCatalog.LoadEmbedded();

    private static IEnumerable<string> Callsigns() =>
        Catalog.Airlines.Keys.SelectMany(code => Enumerable.Range(1, 400).Select(n => $"{code}{n}"));

    [Fact]
    public void Each_aircraft_keeps_its_own_voice_and_never_sounds_like_the_controller()
    {
        // 頻率上要聽得出是哪一架在講：同一架每次同一個聲音，不同飛機多半不同，飛行員不會用管制員的聲音。
        var callsigns = Callsigns().ToList();
        var speakers = callsigns.Select(RadioVoicePlan.PilotSpeaker).ToList();

        Assert.Equal(speakers, callsigns.Select(RadioVoicePlan.PilotSpeaker));
        Assert.DoesNotContain(RadioVoicePlan.ControllerSpeaker, speakers);
        Assert.All(speakers, s => Assert.InRange(s, 0, RadioVoicePlan.Speakers - 1));
        Assert.True(speakers.Distinct().Count() > RadioVoicePlan.Speakers * 0.9, "pilots should be spread over the speakers");
        var demo = new[] { "CAL101", "CPA205", "MDA306", "ANA104", "UIA303", "EVA202" }.Select(RadioVoicePlan.PilotSpeaker);
        Assert.Equal(6, demo.Distinct().Count());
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
