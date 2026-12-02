using AtcSim.Sim.Data;

namespace AtcSim.Sim.Tests;

/// <summary>
/// 語音念的是字幕同一句話，只是改成 ICAO 念法。念的字數必須等於模擬算頻率占用的字數：
/// 不然語音的語速對不上頻率占用，念到一半就被下一句打斷，或念完了頻率還被占著。
/// </summary>
public class RadioSpeechTests
{
    private static readonly DataCatalog Catalog = DataCatalog.LoadEmbedded();

    [Fact]
    public void Numbers_are_read_digit_by_digit_and_whole_thousands_as_thousand()
    {
        Assert.Equal("Dynasty one zero one, turn left heading two three zero, descend and maintain three thousand",
            RadioSpeech.Spoken("Dynasty 101, turn left heading 230, descend and maintain 3000"));
        Assert.Equal("climb and maintain one one thousand, reduce speed one niner zero knots",
            RadioSpeech.Spoken("climb and maintain 11000, reduce speed 190 knots"));
        Assert.Equal("maintain three five zero zero", RadioSpeech.Spoken("maintain 3500"));
    }

    [Fact]
    public void All_caps_names_are_said_as_words_not_spelled_but_ILS_is_spelled()
    {
        Assert.Equal("Eva two one, proceed direct Pelan, cleared ILS approach runway zero five",
            RadioSpeech.Spoken("EVA 21, proceed direct PELAN, cleared ILS approach runway 05"));
    }

    /// <summary>
    /// 一小時的重量級交通，各種指令、複誦、飛行員主動發話都會出現。
    /// 每秒 4 個字時，一句話占頻率的步數（0.25 秒一步）正好是字數。
    /// </summary>
    [Fact]
    public void Every_radio_line_is_spoken_with_as_many_words_as_its_frequency_time_assumes()
    {
        var pilot = Catalog.Pilot with { SpeechWordsPerSec = 4 };
        var world = World.WithTraffic(Catalog, "ZKES", TrafficLevel.Heavy, seed: 5, pilot);
        var fixes = Catalog.Airports["ZKES"].Fixes;
        int n = 0;
        while (world.TimeSeconds < 3600)
        {
            world.Advance(10);
            foreach (var a in world.Aircraft.Where(a => a is { Phase: FlightPhase.Airborne, IsDeparture: false }).ToList())
            {
                world.Issue((n++ % 4) switch
                {
                    0 => new Transmit(a.Callsign, HeadingDeg: 90 + n % 27 * 10, AltitudeFt: 3000 + n % 9 * 1000, SpeedKt: 190 + n % 5 * 10),
                    1 => new ProceedDirect(a.Callsign, fixes[n % fixes.Count].Name),
                    2 => new HoldAt(a.Callsign, fixes[n % fixes.Count].Name),
                    _ => new ClearedApproach(a.Callsign, world.ActiveRunway!.Id),
                });
            }

            if (world.Aircraft.FirstOrDefault(a => a.Phase == FlightPhase.Holding) is { } next)
            {
                world.Issue(new ClearedForTakeoff(next.Callsign));
            }
        }

        Assert.True(world.Radio.Count > 300, $"only {world.Radio.Count} lines");
        Assert.All(world.Radio, m =>
        {
            string spoken = RadioSpeech.Spoken(m.Text);
            int words = spoken.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries).Length;
            Assert.True(words == m.DurationTicks, $"'{m.Text}' → '{spoken}': {words} words, {m.DurationTicks} ticks");
            Assert.DoesNotMatch("[0-9]", spoken);
        });
    }
}
