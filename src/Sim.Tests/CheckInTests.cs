using AtcSim.Sim.Data;

namespace AtcSim.Sim.Tests;

/// <summary>
/// 到場機從區管交過來，進頻率先報到，管制員要回（radar contact）。真實的逐字稿每一份都有這一來一回
/// （見 docs/transcript-research.md）。回應就是對它講的第一句：單獨的 radar contact，或直接給指令；
/// 沒人回，飛行員過一陣子再叫，頻率就多被占一次。
/// </summary>
public class CheckInTests
{
    private static readonly DataCatalog Catalog = DataCatalog.LoadEmbedded();

    private static World Demo(PilotModel? pilot = null) => World.FromScenario(Catalog, "demo", pilot: pilot ?? PilotModel.Instant);

    private static List<RadioMessage> Calls(World world, string callsign, Speaker speaker) =>
        world.Radio.Where(m => m.Callsign == callsign && m.Speaker == speaker).ToList();

    private static Weather.Report Atis(World world) => world.Weather!.Atis(world.TimeSeconds);

    private static Aircraft Cal101(World world) => world.Aircraft.First(a => a.Callsign == "CAL101");

    [Fact]
    public void An_arrival_checks_in_and_calls_again_until_the_controller_answers()
    {
        var world = Demo();
        world.Advance(20);

        var call = Assert.Single(Calls(world, "CAL101", Speaker.Pilot));
        // 在程序入口 PELAN 平飛 11000，到 LUMEN 前才開始下降。
        // ATIS 代號是報到當時生效的那份。
        Assert.Equal($"Kestrel Approach, Dynasty 101, maintaining 11000 feet, SENDA 1 Alpha arrival, information {Weather.LetterName(Atis(world).Letter)}", call.Text);
        Assert.True(Cal101(world).Pilot.CheckInUnanswered);

        // 沒人回：一分鐘後再叫一次。
        world.Advance(Pilot.CheckInRecallSec);
        var calls = Calls(world, "CAL101", Speaker.Pilot);
        Assert.Equal(2, calls.Count);
        Assert.InRange((calls[1].Tick - calls[0].Tick) * World.TickSeconds, Pilot.CheckInRecallSec, Pilot.CheckInRecallSec + 10);

        world.Issue(new AcknowledgeCheckIn("CAL101"));
        world.Advance(15);
        // 回 radar contact 時給 QNH，飛行員一定要複誦 QNH。
        int qnh = Atis(world).Qnh;
        Assert.Equal($"Dynasty 101, Kestrel Approach, radar contact, QNH {qnh}", Assert.Single(Calls(world, "CAL101", Speaker.Controller)).Text);
        Assert.Equal($"QNH {qnh}, Dynasty 101", Calls(world, "CAL101", Speaker.Pilot).Last().Text);
        Assert.False(Cal101(world).Pilot.CheckInUnanswered);

        // 聯絡上了就不再叫。
        int said = Calls(world, "CAL101", Speaker.Pilot).Count;
        world.Advance(3 * Pilot.CheckInRecallSec);
        Assert.DoesNotContain(Calls(world, "CAL101", Speaker.Pilot).Skip(said), m => m.Text.StartsWith("Kestrel Approach"));
    }

    [Fact]
    public void A_descending_arrival_reports_passing_and_where_it_is_going()
    {
        // 入口有飛機、晚進來的，或報了沒人回、在下降中再叫的：報「passing 9800, descending 6000」。
        var world = Demo();
        world.Advance(20);
        var a = Cal101(world);
        while (a.VerticalSpeedFpm > -300 && world.TimeSeconds < 900)
        {
            world.Advance(1);
        }

        int before = Calls(world, "CAL101", Speaker.Pilot).Count;
        while (Calls(world, "CAL101", Speaker.Pilot).Count == before && world.TimeSeconds < 900)
        {
            world.Advance(World.TickSeconds);
        }

        Assert.True(a.VerticalSpeedFpm < -300, $"not descending at {world.TimeSeconds}s");
        Assert.Matches(@"^Kestrel Approach, Dynasty 101, passing \d{4,5} feet, descending to 6000 feet, SENDA 1 Alpha arrival, information [A-Z][a-z-]+$",
            Calls(world, "CAL101", Speaker.Pilot).Last().Text);
    }

    [Fact]
    public void The_first_instruction_answers_the_check_in_and_only_that_one_says_radar_contact()
    {
        var world = Demo();
        world.Advance(20);

        world.Issue(new Transmit("CAL101", AltitudeFt: 7000));
        world.Advance(15);
        world.Issue(new Transmit("CAL101", SpeedKt: 220));
        world.Advance(15);

        var said = Calls(world, "CAL101", Speaker.Controller).Select(m => m.Text).ToList();
        Assert.Equal(new[] { $"Dynasty 101, Kestrel Approach, radar contact, descend to 7000 feet, QNH {Atis(world).Qnh}", "Dynasty 101, reduce speed to 220 knots" }, said);
        Assert.Contains(Calls(world, "CAL101", Speaker.Pilot), m => m.Text == $"Descend to 7000 feet, QNH {Atis(world).Qnh}, Dynasty 101");
        Assert.False(Cal101(world).Pilot.CheckInUnanswered);
        world.Advance(2 * Pilot.CheckInRecallSec);
        Assert.Single(Calls(world, "CAL101", Speaker.Pilot), m => m.Text.StartsWith("Kestrel Approach"));
    }

    [Fact]
    public void An_answer_the_pilot_did_not_hear_does_not_count()
    {
        // 管制員回了，飛行員沒聽到：在飛行員那邊還是沒人回，過一陣子照樣再叫。
        var world = Demo(PilotModel.Instant with { NoResponseChance = 1 });
        world.Advance(20);
        world.Issue(new AcknowledgeCheckIn("CAL101"));
        world.Advance(10);

        Assert.Single(Calls(world, "CAL101", Speaker.Controller));
        Assert.True(Cal101(world).Pilot.CheckInUnanswered);
        world.Advance(Pilot.CheckInRecallSec);
        Assert.Equal(2, Calls(world, "CAL101", Speaker.Pilot).Count(m => m.Text.StartsWith("Kestrel Approach")));
    }
}
