using AtcSim.Sim.Data;

namespace AtcSim.Sim.Tests;

public class TutorialTests
{
    private static readonly DataCatalog Catalog = DataCatalog.LoadEmbedded();

    /// <summary>
    /// 照教學做的玩家：說明就按下一步，要下指令就照答案說（在模擬暫停時說，和遊戲裡一樣），其餘時間讓模擬跑。
    /// skip 為真的指令步驟不做，玩家自己按繼續讓時間走。
    /// </summary>
    private static TutorialRun Play(TutorialLesson lesson, Func<TutorialRun, bool>? skip = null, double maxSeconds = 1800, Action<TutorialRun>? each = null)
    {
        var run = new TutorialRun(lesson, Catalog);
        int acted = -1;
        for (double t = 0; t < maxSeconds && run.State == TutorialState.Running;)
        {
            run.Update();
            each?.Invoke(run);
            if (run.Current is InfoStep)
            {
                run.Next();
                continue;
            }

            if (run.Current is ActionStep && run.StepIndex != acted && skip?.Invoke(run) != true)
            {
                // 教學叫玩家在右鍵選單選的項目，當下必須是能按的（例如跑道淨空才能許可落地），否則玩家會卡住。
                var expect = run.Expecting!;
                var aircraft = run.World.Aircraft.First(a => a.Callsign == expect.Callsign);
                Assert.True(!expect.Approach || SpecialCommands.IsAvailable(run.World, aircraft, SpecialCommand.ClearedIlsApproach), $"step {run.StepIndex}: ILS disabled");
                Assert.True(!expect.Landing || SpecialCommands.IsAvailable(run.World, aircraft, SpecialCommand.ClearedToLand),
                    $"step {run.StepIndex}: landing disabled ({SpecialCommands.LandingBlocker(run.World, aircraft)})");
                Assert.True(!expect.Takeoff || SpecialCommands.IsAvailable(run.World, aircraft, SpecialCommand.ClearedForTakeoff), $"step {run.StepIndex}: takeoff disabled");
                Assert.True(expect.HoldFix is null || SpecialCommands.IsAvailable(run.World, aircraft, SpecialCommand.Hold), $"step {run.StepIndex}: hold disabled");
                Assert.True(!expect.Resume || SpecialCommands.IsAvailable(run.World, aircraft, SpecialCommand.ResumeOwnNavigation), $"step {run.StepIndex}: resume disabled");
                Assert.True(expect.SpeedKt is not { } kt || aircraft.Type.AcceptsSpeed(kt), $"step {run.StepIndex}: speed {expect.SpeedKt} greyed out for {aircraft.Type.Icao}");
                run.DoItForMe();
                acted = run.StepIndex;
                continue;
            }

            run.World.Advance(World.TickSeconds);
            t += World.TickSeconds;
        }

        return run;
    }

    public static TheoryData<int> Lessons => new(Enumerable.Range(0, Tutorials.All.Count));

    [Theory]
    [MemberData(nameof(Lessons))]
    public void Following_the_lesson_lands_the_arrival_without_incident(int index)
    {
        // 教學裡寫死的航向、觸發距離、速度都要真的能落地：改了 ILS 幾何、程序或飛行性能，這裡要會失敗。
        var run = Play(Tutorials.All[index]);

        Assert.True(run.State == TutorialState.Completed, $"{run.State} at step {run.StepIndex}: {run.FailReason}");
        Assert.Contains(run.World.Events, e => e.Kind == SimEventKind.Landed);
        Assert.DoesNotContain(run.World.Events, e => e.Kind is SimEventKind.GoAround or SimEventKind.LossOfSeparation or SimEventKind.LeftAirspace);
    }

    [Fact]
    public void A_wrong_altitude_gets_a_hint_and_the_corrected_one_completes_the_step()
    {
        var run = new TutorialRun(Tutorials.All[0], Catalog);
        while (run.Current is not ActionStep)
        {
            Assert.True(run.World.TimeSeconds < 120, $"stuck at step {run.StepIndex}");
            if (run.Current is InfoStep)
            {
                run.Next();
            }
            else
            {
                run.World.Advance(World.TickSeconds);
            }

            run.Update();
        }

        var expect = run.Expecting!;
        long tick = run.World.Tick;
        run.World.Issue(new Transmit(expect.Callsign, AltitudeFt: 4000, SpeedKt: 180));
        run.Update();

        Assert.Same(expect, run.Expecting);
        Assert.Contains("030", run.Hint);
        Assert.Contains("040", run.Hint);

        // 模擬一直暫停著，重新說一次對的就過關。
        run.World.Issue(new Transmit(expect.Callsign, AltitudeFt: 3000));
        run.Update();

        Assert.NotSame(expect, run.Expecting);
        Assert.Null(run.Hint);
        Assert.Equal(tick, run.World.Tick);
    }

    /// <summary>
    /// 標籤上會出現的指令記號，和畫面（game/RadarScope.LateralText、game/ClearanceText）寫法一致：
    /// 什麼狀態下會出現、教學文字裡要怎麼提到它。
    /// </summary>
    private static readonly (string Name, Func<Aircraft, bool> Shown, string Mentioned)[] LabelMarks =
    {
        ("speed", a => a.Pilot.Speed is not null, @"\bS\d{3}\b"),
        ("heading", a => a.Pilot.Lateral?.Commanded is HeadingClearance, @"\bH\d{3}\b"),
        ("direct", a => a.Pilot.Lateral?.Commanded is DirectClearance or OwnNavigationClearance, @">[A-Z]{5}\b"),
        ("hold", a => a.Pilot.Lateral?.Commanded is HoldClearance, @"\bHLD [A-Z]{5}\b"),
        ("approach", a => a.Pilot.Approach is not null, @"\bILS\d{2}\b"),
        ("localizer", a => a.Pilot.Approach is not null && a.LocalizerCaptured, @"\bLOC\d{2}\b"),
        ("landing", a => a.Pilot.Landing?.Commanded.Cleared == true, @"\bLAND\b"),
        ("descending", a => a.VerticalSpeedFpm < -300, "↓"),
    };

    [Fact]
    public void Every_label_mark_the_lessons_put_up_is_explained_by_the_next_step_at_the_latest()
    {
        // 標籤上冒出來的字（S180、LOC05、LAND……）沒人講，玩家只能猜（2026-12-05 使用者：第一課玩到一半寫 S180，不知道是什麼）。
        // 照順序上課：前面的課講過的不用再講；這一課第一次出現的，最晚在出現的下一步要講到。
        var taught = new List<string>();
        foreach (var lesson in Tutorials.All)
        {
            var firstShown = new Dictionary<string, int>();
            Play(lesson, each: run =>
            {
                foreach (var a in run.World.Aircraft)
                {
                    foreach (var mark in LabelMarks.Where(m => !firstShown.ContainsKey(m.Name) && m.Shown(a)))
                    {
                        firstShown[mark.Name] = run.StepIndex;
                    }
                }
            });

            foreach (var (name, step) in firstShown)
            {
                string pattern = LabelMarks.First(m => m.Name == name).Mentioned;
                string known = string.Join("\n", taught.Concat(lesson.Steps.Take(step + 2).Select(s => s.Text)));
                Assert.True(System.Text.RegularExpressions.Regex.IsMatch(known, pattern),
                    $"{lesson.Title}: the {name} mark first shows at step {step + 1} but is not explained by step {step + 2}");
            }

            taught.AddRange(lesson.Steps.Select(s => s.Text));
        }
    }

    [Fact]
    public void The_first_lesson_waits_for_the_whole_check_in_before_explaining_it()
    {
        // 「聽它說什麼」那一步要留到報到講完：一開口就跳到下一步，玩家看到的是 1 直接跳 3，模擬也停在它講到一半。
        var run = new TutorialRun(Tutorials.All[0], Catalog);
        run.Next();
        Assert.Equal(1, run.StepIndex);
        long listenFrom = run.World.Tick;
        while (run.StepIndex == 1)
        {
            Assert.True(run.World.TimeSeconds < 60, "stuck waiting for the check-in");
            run.World.Advance(World.TickSeconds);
            run.Update();
        }

        var checkIn = Assert.Single(run.World.Radio);
        Assert.Equal((Speaker.Pilot, "CAL101"), (checkIn.Speaker, checkIn.Callsign));
        Assert.True(checkIn.EndTick <= run.World.Tick, "explained before the check-in ended");
        Assert.True(run.World.Tick - listenFrom >= checkIn.EndTick - checkIn.Tick, "the listening step was shorter than the check-in");
    }

    [Fact]
    public void The_first_lesson_quotes_the_check_in_and_the_QNH_exactly_as_they_are_spoken()
    {
        // 第一課逐字解釋飛行員的報到、你那句的 QNH，右上角的 ATIS 代號：飛行員報到的說法、天氣、教學的種子改了，教學文字就會講錯。
        var run = Play(Tutorials.All[0]);
        string text = string.Join("\n", run.Lesson.Steps.Select(s => s.Text));

        var checkIn = run.World.Radio.First(m => m is { Callsign: "CAL101", Speaker: Speaker.Pilot });
        Assert.Contains($"「{checkIn.Text}」", text);
        var atis = run.World.Weather!.Atis(checkIn.Tick * World.TickSeconds);
        Assert.Contains($"information {Weather.LetterName(atis.Letter)} ", text);
        Assert.Contains($"「ATIS {atis.Letter}」", text);

        var qnh = System.Text.RegularExpressions.Regex.Match(
            run.World.Radio.First(m => m is { Callsign: "CAL101", Speaker: Speaker.Controller }).Text, @"radar contact.*(QNH \d+)");
        Assert.True(qnh.Success, "the first instruction answers the check-in");
        Assert.Contains($"「{qnh.Groups[1].Value}」", text);
    }

    [Fact]
    public void Without_landing_clearance_the_lesson_fails_and_says_why()
    {
        var run = Play(Tutorials.All[0], skip: r => r.Expecting!.Landing);

        Assert.Equal(TutorialState.Failed, run.State);
        Assert.Contains("落地許可", run.FailReason);
    }

    [Fact]
    public void A_heading_after_localizer_capture_fails_the_lesson_instead_of_flying_away_silently()
    {
        // 照做到要許可落地那一步（已對準延長線），改給航向。
        var run = new TutorialRun(Tutorials.All[1], Catalog);
        for (int i = 0; i < 20000 && run.State == TutorialState.Running; i++)
        {
            run.Update();
            if (run.Current is InfoStep)
            {
                run.Next();
            }
            else if (run.Expecting is { Landing: true } landing)
            {
                run.World.Issue(new Transmit(landing.Callsign, HeadingDeg: 360));
                run.World.Advance(30);
                run.Update();
                break;
            }
            else if (run.Current is ActionStep)
            {
                run.DoItForMe();
                run.Update();
            }
            else
            {
                run.World.Advance(World.TickSeconds);
            }
        }

        Assert.Equal(TutorialState.Failed, run.State);
        Assert.Contains("中斷進場", run.FailReason);
    }
}
