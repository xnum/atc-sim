using AtcSim.Sim.Data;

namespace AtcSim.Sim.Tests;

public class TutorialTests
{
    private static readonly DataCatalog Catalog = DataCatalog.LoadEmbedded();

    /// <summary>
    /// 照教學做的玩家：說明就按下一步，要下指令就照答案說（在模擬暫停時說，和遊戲裡一樣），其餘時間讓模擬跑。
    /// skip 為真的指令步驟不做，玩家自己按繼續讓時間走。
    /// </summary>
    private static TutorialRun Play(TutorialLesson lesson, Func<TutorialRun, bool>? skip = null, double maxSeconds = 1800)
    {
        var run = new TutorialRun(lesson, Catalog);
        int acted = -1;
        for (double t = 0; t < maxSeconds && run.State == TutorialState.Running;)
        {
            run.Update();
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
        while (run.Current is InfoStep)
        {
            run.Next();
        }

        var expect = run.Expecting!;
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
        Assert.Equal(0, run.World.Tick);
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
