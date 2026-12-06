using AtcSim.Sim.Data;
using Xunit.Abstractions;

namespace AtcSim.Sim.Tests;

/// <summary>
/// 生活感的非例行通話（docs/design.md「生活感的通話」，data/chatter.json）：
/// 每一種都要在它那一段講得出來、念得出來；要等回應的，回應或批准就結束，不回也會自己結束；
/// 不能搶急的話、不能一句接一句全是閒話，也不能改變交通。
/// </summary>
public class ChatterTests(ITestOutputHelper output)
{
    private static readonly DataCatalog Catalog = DataCatalog.LoadEmbedded();
    private static readonly AirportData Airport = Catalog.Airports["ZKES"];
    private static readonly Runway Rwy = Airport.Runways[0];
    private static readonly AircraftType B738 = Catalog.AircraftTypes["B738"];
    private static readonly PilotModel Pilot = Catalog.Pilot.WithMistakes(0);
    private static readonly Sid Sid = Airport.Departures[0];

    private static ChatterEvent Event(string id) => Catalog.Chatter.Single(c => c.Id == id);

    private static void RunUntil(World world, Func<bool> done, double maxSec)
    {
        double end = world.TimeSeconds + maxSec;
        while (!done() && world.TimeSeconds < end)
        {
            world.Advance(World.TickSeconds);
        }
    }

    private static List<RadioMessage> From(World world, string callsign, Speaker speaker) =>
        world.Radio.Where(m => m.Callsign == callsign && m.Speaker == speaker).ToList();

    /// <summary>
    /// 一架飛機，送到這種通話講的那一段，排好這句；回傳時它剛講完。
    /// 到場機在 20 海浬外照航向飛；五邊與落地滑跑的從 12 海浬五邊對準、拿到落地許可；離場機在等待點喊過 ready，或起飛爬升中。
    /// </summary>
    private static (World World, Aircraft Aircraft) Said(ChatterEvent chatter)
    {
        var world = new World(Airport, Pilot, seed: 1);
        Aircraft a;
        switch (chatter.Phase)
        {
            case ChatterPhase.Descent:
                a = new Aircraft("CHA1", B738, new Vec2(-20, 20), 90, 9000, 250);
                world.Add(a);
                break;
            case ChatterPhase.Final:
            case ChatterPhase.Rollout:
            {
                a = new Aircraft("CHA1", B738, Rwy.Threshold.Move(Rwy.CourseDeg + 180, 12), Rwy.CourseDeg, Ils.GlidepathFt(Rwy, 12) - 100, 180);
                world.Add(a);
                world.Issue(new ClearedApproach("CHA1", Rwy.Id));
                RunUntil(world, () => world.FrequencyIdle && a.LocalizerCaptured, 60);
                world.Issue(new ClearedToLand("CHA1", Rwy.Id));
                RunUntil(world, () => a.LandingCleared && world.FrequencyIdle, 60);
                break;
            }

            default:
                a = Aircraft.Departure("CHA1", B738, Rwy,
                    Sid.Fixes.Select(f => new RoutePoint(f.Fix, Airport.Fixes.First(x => x.Name == f.Fix).Pos, f.AltFt, f.SpeedKt)).ToList(), Sid.Name);
                world.Add(a);
                RunUntil(world, () => world.Radio.Any(m => m.Text.Contains("ready for departure")) && world.FrequencyIdle, 60);
                if (chatter.Phase == ChatterPhase.Climb)
                {
                    world.Issue(new ClearedForTakeoff("CHA1"));
                }

                break;
        }

        int before = world.Radio.Count;
        world.PlanChatter("CHA1", chatter);
        RunUntil(world, () => world.Chatter.Count > 0 && world.FrequencyIdle, 600);
        var said = Assert.Single(world.Chatter);
        Assert.Equal(chatter.Id, said.Id);
        Assert.True(Chatter.InPhase(chatter.Phase, a, Rwy), $"{chatter.Id} should be said in {chatter.Phase}");
        Assert.True(world.Radio.Count > before);
        return (world, a);
    }

    public static TheoryData<string> AllChatter => new(Catalog.Chatter.Select(c => c.Id));

    [Theory]
    [MemberData(nameof(AllChatter))]
    public void Each_line_is_said_in_its_phase_and_reads_cleanly_on_the_radio(string id)
    {
        var chatter = Event(id);
        var (world, _) = Said(chatter);
        var line = From(world, "CHA1", Speaker.Pilot).Last(m => m.Tick == world.Chatter[0].Tick);
        output.WriteLine(line.Text);

        // 每個 {…} 都填好了，念法照 ICAO（數字一位一位念），念出來沒有剩下的阿拉伯數字。
        Assert.DoesNotContain("{", line.Text);
        Assert.Contains(world.Aircraft[0].SpokenCallsign, line.Text);
        Assert.DoesNotMatch(@"\d", RadioSpeech.Spoken(line.Text.Replace(world.Aircraft[0].SpokenCallsign, "")));
        Assert.DoesNotMatch(@"\b[A-HJ-Z]\b", line.Text); // 單一字母（ATIS 代號）要念成 Lima，不是 L
        Assert.True(line.DurationTicks > 0);
    }

    [Theory]
    [MemberData(nameof(AllChatter))]
    public void Answering_ends_the_wait_with_the_right_words_and_the_pilot_replies(string id)
    {
        var chatter = Event(id);
        var (world, a) = Said(chatter);
        if (chatter.Answer is null)
        {
            // 道謝、按錯鍵這種不用回：不掛著等，選單上也沒有回應可以按。
            Assert.Null(a.Pilot.UnansweredCall);
            Assert.False(SpecialCommands.IsAvailable(world, a, SpecialCommand.Answer));
            return;
        }

        Assert.Equal(chatter, a.Pilot.UnansweredCall);
        Assert.True(SpecialCommands.IsAvailable(world, a, SpecialCommand.Answer));
        int before = world.Radio.Count;
        world.Issue(new AcknowledgeCheckIn("CHA1"));
        RunUntil(world, () => world.Radio.Count >= before + 2 && world.FrequencyIdle, 30);

        var answer = world.Radio[before];
        output.WriteLine(answer.Text);
        Assert.Equal(Speaker.Controller, answer.Speaker);
        Assert.StartsWith(a.SpokenCallsign + ", ", answer.Text);
        Assert.DoesNotContain("{", answer.Text);
        Assert.DoesNotMatch(@"\d", RadioSpeech.Spoken(answer.Text.Replace(a.SpokenCallsign, "")));
        Assert.DoesNotMatch(@"\b[A-HJ-Z]\b", answer.Text);
        string fixedPart = chatter.Answer.Split('{')[0];
        Assert.Contains(fixedPart, answer.Text);

        var reply = world.Radio[before + 1];
        output.WriteLine(reply.Text);
        Assert.Equal(Speaker.Pilot, reply.Speaker);
        Assert.EndsWith(a.SpokenCallsign, reply.Text);
        Assert.Null(a.Pilot.UnansweredCall);
    }

    [Fact]
    public void Asking_for_the_qnh_gets_the_current_one_and_the_pilot_reads_it_back()
    {
        var (world, a) = Said(Event("confirm-qnh"));
        int qnh = world.Weather!.Atis(world.TimeSeconds).Qnh;
        Assert.EndsWith($"confirm QNH {qnh - 1}", world.Radio.Last(m => m.Speaker == Speaker.Pilot).Text);
        world.Issue(new AcknowledgeCheckIn("CHA1"));
        RunUntil(world, () => a.Pilot.UnansweredCall is null && world.FrequencyIdle, 30);
        Assert.EndsWith($"negative, QNH {qnh}", world.Radio[^2].Text);
        Assert.Equal($"QNH {qnh}, {a.SpokenCallsign}", world.Radio[^1].Text);
    }

    public static TheoryData<string> Requests => new(Catalog.Chatter.Where(c => c.ApprovedBy is not null).Select(c => c.Id));

    /// <summary>批准這種要求的指令，和一句不相干、不算回答的指令。</summary>
    private static (Command Approve, Command Other, string Said) Approval(ChatterApproval approval) => approval switch
    {
        ChatterApproval.Heading => (new Transmit("CHA1", HeadingDeg: 120), new Orbit("CHA1", TurnDirection.Left), "heading 120"),
        ChatterApproval.Altitude => (new Transmit("CHA1", AltitudeFt: 7000), new Transmit("CHA1", HeadingDeg: 120), "7000 feet"),
        ChatterApproval.Orbit => (new Orbit("CHA1", TurnDirection.Left), new Transmit("CHA1", HeadingDeg: 120), "orbit"),
        _ => throw new ArgumentOutOfRangeException(nameof(approval), approval, "add the approving instruction for this request"),
    };

    [Theory]
    [MemberData(nameof(Requests))]
    public void Giving_what_was_requested_approves_it_without_a_separate_answer(string id)
    {
        // 要求下降：給高度就是批准，不另外回「unable」；給別的（同一類但不是它要的，例如要盤旋給航向）不算回答，還在等。
        var chatter = Event(id);
        var (approve, other, said) = Approval(chatter.ApprovedBy!.Value);
        var (world, a) = Said(chatter);
        world.Issue(other);
        RunUntil(world, () => a.Pilot.HasQueued == false && world.FrequencyIdle && world.Radio[^1].Speaker == Speaker.Pilot, 30);
        world.Advance(5);
        Assert.NotNull(a.Pilot.UnansweredCall);

        int before = world.Radio.Count;
        world.Issue(approve);
        RunUntil(world, () => a.Pilot.UnansweredCall is null && world.FrequencyIdle, 30);
        Assert.Null(a.Pilot.UnansweredCall);
        Assert.DoesNotContain(world.Radio.Skip(before), m => m.Text.Contains(chatter.Answer!.Split(',')[0]));
        Assert.Contains(said, world.Radio[before].Text);
    }

    [Fact]
    public void An_unanswered_call_is_dropped_after_a_while()
    {
        var (world, a) = Said(Event("ride-light-chop"));
        world.Advance(Chatter.AnswerWaitSec - 5);
        Assert.NotNull(a.Pilot.UnansweredCall);
        world.Advance(10);
        Assert.Null(a.Pilot.UnansweredCall);
        Assert.False(SpecialCommands.IsAvailable(world, a, SpecialCommand.Answer));
    }

    [Fact]
    public void An_answer_that_waits_for_the_frequency_is_still_said_after_the_wait_runs_out()
    {
        // 玩家在第 119 秒按了回應，頻率正被別架占著：講出去時已經過了兩分鐘，還是要講完整的回應，不是只叫一聲呼號。
        var (world, a) = Said(Event("ride-light-chop"));
        world.Add(new Aircraft("OTH1", B738, new Vec2(20, 20), 270, 9000, 250));
        world.Advance(Chatter.AnswerWaitSec - 1 - (world.TimeSeconds - world.Chatter[0].Tick * World.TickSeconds));
        world.Issue(new Transmit("OTH1", HeadingDeg: 200, AltitudeFt: 5000, SpeedKt: 210));
        world.Issue(new AcknowledgeCheckIn("CHA1"));
        RunUntil(world, () => world.Radio.Any(m => m.Speaker == Speaker.Controller && m.Callsign == "CHA1") && world.FrequencyIdle, 60);
        var answer = Assert.Single(world.Radio, m => m.Speaker == Speaker.Controller && m.Callsign == "CHA1");
        Assert.True(answer.Tick * World.TickSeconds - world.Chatter[0].Tick * World.TickSeconds > Chatter.AnswerWaitSec, "the answer should go out after the wait ran out");
        Assert.EndsWith("roger, thanks for the report", answer.Text);
    }

    [Fact]
    public void A_question_about_a_moment_that_has_passed_is_dropped()
    {
        // 五邊上問「確認可以落地？」，還沒回就重飛了：不再等，也不能再回「affirm, cleared to land」。
        var (world, a) = Said(Event("confirm-cleared-to-land"));
        world.Issue(new GoAround("CHA1"));
        RunUntil(world, () => a.Pilot.UnansweredCall is null, 30);
        Assert.Null(a.Pilot.UnansweredCall);
        Assert.False(SpecialCommands.IsAvailable(world, a, SpecialCommand.Answer));
    }

    [Fact]
    public void It_waits_for_its_check_in_to_be_answered()
    {
        // 報到還沒人回，不講別的。
        var world = new World(Airport, Pilot, seed: 1);
        var a = new Aircraft("CHA1", B738, new Vec2(-20, 20), 90, 9000, 250) { ChecksIn = true };
        world.Add(a);
        world.PlanChatter("CHA1", Event("ride-light-chop"));
        RunUntil(world, () => a.Pilot.CheckInUnanswered, 30);
        world.Advance(AtcSim.Sim.Pilot.CheckInRecallSec - 5);
        Assert.Empty(world.Chatter);

        world.Issue(new AcknowledgeCheckIn("CHA1"));
        RunUntil(world, () => world.Chatter.Count > 0, 30);
        Assert.Single(world.Chatter);
    }

    [Fact]
    public void Two_aircraft_do_not_chat_back_to_back()
    {
        // 兩架同時排好：第二架要等上一次閒聊之後 MinGapSec 才講，不會一句接一句全是閒話。
        var world = new World(Airport, Pilot, seed: 1);
        world.Add(new Aircraft("CHA1", B738, new Vec2(-20, 20), 90, 9000, 250));
        world.Add(new Aircraft("CHA2", B738, new Vec2(-20, -20), 90, 9000, 250));
        world.PlanChatter("CHA1", Event("cabin-pa-on-frequency"));
        world.PlanChatter("CHA2", Event("cabin-pa-on-frequency"));
        RunUntil(world, () => world.Chatter.Count == 2, 300);
        Assert.Equal(2, world.Chatter.Count);
        double gap = (world.Chatter[1].Tick - world.Chatter[0].Tick) * World.TickSeconds;
        Assert.InRange(gap, Chatter.MinGapSec, Chatter.MinGapSec + 5);
    }

    [Fact]
    public void It_never_talks_over_a_final_that_is_waiting_for_its_landing_clearance()
    {
        // 五邊 6 海浬內有一架對準、還沒落地許可：閒話先不講（和其他不急的話一樣）；許可給了才講。
        var world = new World(Airport, Pilot, seed: 1);
        var final = new Aircraft("FIN1", B738, Rwy.Threshold.Move(Rwy.CourseDeg + 180, 8), Rwy.CourseDeg, Ils.GlidepathFt(Rwy, 8) - 100, 160);
        world.Add(final);
        world.Add(new Aircraft("CHA1", B738, new Vec2(-20, 20), 90, 9000, 250));
        world.Issue(new ClearedApproach("FIN1", Rwy.Id));
        RunUntil(world, () => final.LocalizerCaptured && Ils.AlongTrackNm(Rwy, final.Position) < World.QuietFinalNm && world.FrequencyIdle, 300);
        world.PlanChatter("CHA1", Event("ride-light-chop"));
        RunUntil(world, () => Ils.AlongTrackNm(Rwy, final.Position) < 3, 300);
        Assert.Empty(world.Chatter);

        world.Issue(new ClearedToLand("FIN1", Rwy.Id));
        RunUntil(world, () => world.Chatter.Count > 0, 60);
        Assert.Single(world.Chatter);
        Assert.True(final.LandingCleared);
    }

    [Fact]
    public void Chatter_does_not_change_the_traffic()
    {
        // 自己的亂數、每架抽同樣多次：一樣的種子，到場和離場的航班、機型、程序、出現時間都和沒有閒聊時一樣。
        static List<string> Flights(World world)
        {
            var seen = new List<string>();
            while (world.TimeSeconds < 3600)
            {
                foreach (var a in world.Aircraft.Where(a => !seen.Any(s => s.StartsWith(a.Callsign + " "))))
                {
                    seen.Add($"{a.Callsign} {a.Type.Icao} {a.Procedure} {world.TimeSeconds:F0}");
                }

                world.Advance(4);
            }

            return seen;
        }

        var empty = DataCatalog.Load(
            File.ReadAllText(Path.Combine(DataDir, "aircraft-types.json")),
            Directory.GetFiles(Path.Combine(DataDir, "airports")).Order().Select(File.ReadAllText),
            Array.Empty<string>(),
            File.ReadAllText(Path.Combine(DataDir, "pilot.json")),
            File.ReadAllText(Path.Combine(DataDir, "airlines.json")));
        var with = Flights(World.WithTraffic(Catalog, "ZKES", TrafficLevel.Medium, 7));
        var without = Flights(World.WithTraffic(empty, "ZKES", TrafficLevel.Medium, 7));
        Assert.Equal(without, with);
    }

    [Theory]
    [InlineData("""{"id":"x","phase":"HoldingPoint","weight":1,"say":"{callsign}, what number are we?","answer":"number {number}","source":"t"}""", "{number}")]
    [InlineData("""{"id":"x","phase":"Descent","weight":1,"say":"{callsign}, hello","answer":"{callsign}, hello","source":"t"}""", "answer")]
    [InlineData("""{"id":"x","phase":"Descent","weight":1,"say":"hello","answer":"hello","source":"t"}""", "callsign")]
    [InlineData("""{"id":"x","phase":"Descent","weight":1,"approvedBy":"Altitude","say":"{callsign}, request lower","source":"t"}""", "answer")]
    [InlineData("""{"id":"x","phase":"Descent","weight":5,"say":"{callsign}, hello","source":"t"}""", "weight")]
    public void Chatter_data_that_would_say_something_broken_is_rejected_when_loading(string chatter, string mentions)
    {
        // 等待點沒有落地順序可填、回答又講一次呼號（會變成「CHA1, CHA1, hello」）、飛行員沒報呼號、要求沒有不批准的說法、權重超出範圍：
        // 載入時就擋下來，不要等玩家在遊戲裡聽到怪話。
        var ex = Assert.Throws<InvalidDataException>(() => DataCatalog.Load(
            File.ReadAllText(Path.Combine(DataDir, "aircraft-types.json")),
            Directory.GetFiles(Path.Combine(DataDir, "airports")).Order().Select(File.ReadAllText),
            Array.Empty<string>(),
            File.ReadAllText(Path.Combine(DataDir, "pilot.json")),
            File.ReadAllText(Path.Combine(DataDir, "airlines.json")),
            "[" + chatter + "]"));
        output.WriteLine(ex.Message);
        Assert.Contains(mentions, ex.Message);
    }

    private static string DataDir
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "data", "airports")))
            {
                dir = dir.Parent;
            }

            return Path.Combine(dir!.FullName, "data");
        }
    }
}
