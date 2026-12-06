using AtcSim.Sim.Data;

namespace AtcSim.Sim;

/// <summary>
/// 一個教學步驟要玩家說的話，只列出需要的欄位。
/// 航向容許 ±10°（羅盤一格 5°，滑鼠點不準），高度、速度要點到那一格。
/// </summary>
public sealed record Expect(
    string Callsign,
    double? HeadingDeg = null,
    double? AltitudeFt = null,
    double? SpeedKt = null,
    bool Approach = false,
    bool Landing = false,
    bool Takeoff = false,
    string? HoldFix = null,
    bool Resume = false)
{
    public const double HeadingToleranceDeg = 10;

    /// <summary>照著做的指令，給「幫我做」與測試用。</summary>
    public IReadOnlyList<Command> Solution(string runway)
    {
        var commands = new List<Command>();
        if (HeadingDeg is not null || AltitudeFt is not null || SpeedKt is not null)
        {
            commands.Add(new Transmit(Callsign, HeadingDeg, null, AltitudeFt, SpeedKt));
        }

        if (HoldFix is not null)
        {
            commands.Add(new HoldAt(Callsign, HoldFix));
        }

        if (Resume)
        {
            commands.Add(new ResumeOwnNavigation(Callsign));
        }

        if (Approach)
        {
            commands.Add(new ClearedApproach(Callsign, runway));
        }

        if (Landing)
        {
            commands.Add(new ClearedToLand(Callsign, runway));
        }

        if (Takeoff)
        {
            commands.Add(new ClearedForTakeoff(Callsign));
        }

        return commands;
    }
}

/// <summary>教學步驟。Focus 是要玩家看的東西：呼號（飛機或進度條），或 <see cref="Centerline"/>。</summary>
public abstract record TutorialStep(string Text, string? Focus)
{
    public const string Centerline = "@centerline";
}

/// <summary>說明，玩家按「下一步」繼續。模擬暫停。</summary>
public sealed record InfoStep(string Text, string? Focus = null) : TutorialStep(Text, Focus);

/// <summary>要玩家下指令。模擬暫停，直到說出正確的話。</summary>
public sealed record ActionStep(string Text, Expect Expect) : TutorialStep(Text, Expect.Callsign);

/// <summary>等模擬裡的事發生，模擬照跑。</summary>
public sealed record WaitStep(string Text, string? Focus, Func<World, bool> Until) : TutorialStep(Text, Focus);

/// <summary>一課：建立世界、步驟、畫在雷達上的建議路線。</summary>
public sealed record TutorialLesson(
    string Title,
    string Summary,
    Func<DataCatalog, World> Create,
    IReadOnlyList<TutorialStep> Steps,
    Func<AirportData, IReadOnlyList<Vec2>> GuidePath);

public enum TutorialState { Running, Completed, Failed }

/// <summary>
/// 進行中的一課。每幀呼叫 <see cref="Update"/>：看玩家下過的指令（暫停時也看得到）與模擬狀態，決定走到哪一步。
/// 失敗時不補救，說明原因讓玩家重來。
/// </summary>
public sealed class TutorialRun
{
    private readonly HashSet<string> _approachSeen = new();
    private int _issuedAtStepStart;

    public TutorialRun(TutorialLesson lesson, DataCatalog catalog)
    {
        Lesson = lesson;
        World = lesson.Create(catalog);
        GuidePath = lesson.GuidePath(World.Airport!);
    }

    public TutorialLesson Lesson { get; }
    public World World { get; }
    public IReadOnlyList<Vec2> GuidePath { get; }
    public int StepIndex { get; private set; }
    public TutorialState State { get; private set; } = TutorialState.Running;
    public TutorialStep? Current => State == TutorialState.Running && StepIndex < Lesson.Steps.Count ? Lesson.Steps[StepIndex] : null;

    /// <summary>玩家說錯時的提示；說對或換步驟就清掉。</summary>
    public string? Hint { get; private set; }

    public string? FailReason { get; private set; }

    /// <summary>說明與要玩家下指令的步驟暫停模擬：新手讀字、找按鈕都慢。</summary>
    public bool WantsPause => Current is InfoStep or ActionStep;

    public Expect? Expecting => (Current as ActionStep)?.Expect;

    public void Next()
    {
        if (Current is InfoStep)
        {
            Advance();
        }
    }

    public void DoItForMe()
    {
        if (Expecting is { } expect)
        {
            foreach (var command in expect.Solution(World.ActiveRunway!.Id))
            {
                World.Issue(command);
            }
        }
    }

    public void Update()
    {
        if (State != TutorialState.Running)
        {
            return;
        }

        if (Failure() is { } reason)
        {
            State = TutorialState.Failed;
            FailReason = reason;
            Hint = null;
            return;
        }

        while (Current switch
        {
            ActionStep a => Satisfied(a.Expect),
            WaitStep w => w.Until(World),
            _ => false,
        })
        {
            Advance();
        }

        if (StepIndex >= Lesson.Steps.Count)
        {
            State = TutorialState.Completed;
        }
    }

    private void Advance()
    {
        StepIndex++;
        Hint = null;
        _issuedAtStepStart = World.Issued.Count;
    }

    /// <summary>這一步開始後對這架飛機說過的話，最後一次說的為準（新指令取代舊的）。</summary>
    private bool Satisfied(Expect expect)
    {
        var said = World.Issued.Skip(_issuedAtStepStart).Select(i => i.Command).Where(c => c.Callsign == expect.Callsign).ToList();
        var transmits = said.OfType<Transmit>().ToList();
        bool ok = true;
        string? hint = null;

        void Field(double? want, double? got, Func<double, double, double> diff, double tolerance, string name, Func<double, string> show)
        {
            if (want is not { } w)
            {
                return;
            }

            if (got is not { } g)
            {
                ok = false;
            }
            else if (Math.Abs(diff(w, g)) > tolerance)
            {
                ok = false;
                hint ??= $"{name}要給 {show(w)}，你給的是 {show(g)}。再點一次飛機重新給，新的會取代剛才那句。";
            }
        }

        Field(expect.HeadingDeg, transmits.LastOrDefault(t => t.HeadingDeg is not null)?.HeadingDeg,
            Heading.ShortestDelta, Expect.HeadingToleranceDeg, "航向", v => $"{Heading.Normalize(v):000}");
        Field(expect.AltitudeFt, transmits.LastOrDefault(t => t.AltitudeFt is not null)?.AltitudeFt,
            (a, b) => a - b, 1, "高度", v => $"{v / 100:000}");
        Field(expect.SpeedKt, transmits.LastOrDefault(t => t.SpeedKt is not null)?.SpeedKt,
            (a, b) => a - b, 1, "速度", v => $"{v:0}");
        if (expect.HoldFix is { } holdFix)
        {
            var hold = said.OfType<HoldAt>().LastOrDefault();
            ok &= hold?.Fix == holdFix;
            if (hold is not null && hold.Fix != holdFix)
            {
                hint ??= $"要在 {holdFix} 等待，你選的是 {hold.Fix}。再右鍵點一次重選，新的會取代剛才那句。";
            }
        }

        ok &= !expect.Resume || said.OfType<ResumeOwnNavigation>().Any();
        ok &= !expect.Approach || said.OfType<ClearedApproach>().Any();
        ok &= !expect.Landing || said.OfType<ClearedToLand>().Any();
        ok &= !expect.Takeoff || said.OfType<ClearedForTakeoff>().Any();

        Hint = hint;
        return ok;
    }

    private string? Failure()
    {
        foreach (var e in World.Events)
        {
            string? reason = e.Kind switch
            {
                SimEventKind.GoAround => $"{e.Callsign} 重飛了。{GoAroundReason(e.Detail)}",
                SimEventKind.LeftAirspace => $"{e.Callsign} 飛出管制範圍了。",
                SimEventKind.LossOfSeparation => $"{e.Callsign} 和 {e.Other} 太近了：水平 3 海浬、垂直 1000 呎以內就是失隔。",
                SimEventKind.WakeViolation => $"{e.Callsign} 離前機 {e.Other} 太近，尾流間隔不足。",
                _ => null,
            };
            if (reason is not null)
            {
                return reason;
            }
        }

        // 截獲 localizer 後給航向，飛行員視為中斷進場：飛機會照航向一直飛，不會有事件，所以要自己看。
        foreach (var a in World.Aircraft)
        {
            if (a.Pilot.Approach is not null)
            {
                _approachSeen.Add(a.Callsign);
            }
            else if (_approachSeen.Contains(a.Callsign))
            {
                return $"{a.Callsign} 的進場許可取消了：它對準延長線之後又收到航向，飛行員視為中斷進場。" +
                    "截獲之後就不要再給航向，交給它自己飛。";
            }
        }

        return null;
    }

    /// <summary>飛行員為什麼重飛、下次怎麼避免；正式遊戲第一次碰到時的提示也用這段。</summary>
    internal static string GoAroundReason(string? detail) => detail switch
    {
        null => "你下令重飛了。",
        "no landing clearance" => "飛到決斷高度還沒有落地許可，飛行員只好重飛。它開始沿下滑道下降後，就給「許可落地」。",
        "runway occupied" => $"跑道上還有飛機，飛行員只好重飛。放行離場要趁下一架到場飛機還在延長線的「放行」線（{Ils.ReleaseDistanceNm:0.0} 海浬）外。",
        "unstable approach, too high" => "離跑道 3 海浬時還在下滑道上方，太高了。要早點叫它下降到 030，並在離跑道 10 海浬以外切進延長線。",
        "unstable approach, too fast" => "離跑道 3 海浬時還太快。切入時把速度減到 160。",
        "unstable approach, not established" => "離跑道 3 海浬時還沒對準延長線。切入角不要超過 30°，也不要太晚轉。",
        _ => detail,
    };
}

/// <summary>內建的四課。數字都在模擬裡跑過（TutorialTests）。</summary>
public static class Tutorials
{
    private const string Airport = "ZKES";

    public static IReadOnlyList<TutorialLesson> All { get; } = new[] { StraightIn(), Vectors(), Departure(), Holding() };

    /// <summary>第一課：從 SENDA 直進。教報到、讀標籤、下降、ILS、落地，以及無線電上的 ATIS、QNH、風。</summary>
    private static TutorialLesson StraightIn()
    {
        const string cs = "CAL101";
        return new TutorialLesson(
            "直進落地",
            "從延長線上直接進來：聽懂報到、下降、許可 ILS、許可落地",
            catalog =>
            {
                var world = NewWorld(catalog);
                world.Add(ArrivalBefore(catalog, "SENDA1A", "SENDA", nmBefore: 6, cs, "B738", 6000, 210, checksIn: true));
                return world;
            },
            new TutorialStep[]
            {
                new InfoStep("這一課讓 CAL101 從西南方直接飛進來，降落在 05 跑道。閃爍的圓圈就是它。", cs),
                // 等報到整句講完才往下：一開口就換步驟，下一步的說明會讓模擬停在它講到一半。
                new WaitStep("它剛從區管轉到你的頻率，第一件事是報到。聽它說什麼。", cs,
                    w => w.Radio.Any(m => m.Callsign == cs && m.Speaker == Speaker.Pilot && m.EndTick <= w.Tick)),
                new InfoStep("它說「Kestrel Approach, Dynasty 101, maintaining 6000 feet, SENDA 1 Alpha arrival, information Lima」。" +
                    "Kestrel Approach 是在叫你；Dynasty 101 是 CAL101 在無線電上的念法；maintaining 6000 feet 是它保持在 6000 呎；" +
                    "SENDA 1 Alpha arrival 是它走的到場程序。", cs),
                new InfoStep("最後的 information Lima 是說它聽過機場的天氣廣播（ATIS）第 L 版，知道現在的風和氣壓。" +
                    "廣播每 30 分鐘換一版、換下一個字母，右上角的「ATIS L」就是現在這版。左側進度條上它寫著黃字「報到待回」，等你回應。", cs),
                new InfoStep("標籤第一行是呼號，第二行是高度，以百呎為單位：060 = 6000 呎。第三行是機型、尾流等級（M = 中型）、速度。", cs),
                new InfoStep("虛線是跑道延長線，飛機要沿著它降落。刻度旁的數字是離跑道幾海浬、下滑道在那裡多高：" +
                    "「10nm 033」= 10 海浬處約 3300 呎。記法：高度約等於海浬 × 300 呎。", TutorialStep.Centerline),
                new ActionStep("它現在 6000 呎，比下滑道高。回應它，同時叫它下降到 3000 呎、減速到 180 節：" +
                    "左鍵點 CAL101 打開面板，右邊高度點 030，左邊速度點 180，再點中間的飛機送出。" +
                    "給它的第一句前面會自動加上「radar contact」（雷達上看到你了），這就是回應報到。下降講成「descend to 3000 feet」。",
                    new Expect(cs, AltitudeFt: 3000, SpeedKt: 180)),
                new WaitStep("看標籤：剛說的 030 和最下面一行的 S180 外面有框、字是淡的，表示你說了、飛行員還沒複誦；框不見、字變實心就是複誦了，飛機會開始下降。",
                    cs, w => Find(w, cs)?.Pilot.Altitude?.Phase is ClearancePhase.ReadBack or ClearancePhase.Executing),
                new InfoStep("標籤第二行現在是「060 030」：前面是現在的高度，後面是你給的高度；下降時中間會有 ↓，爬升是 ↑。" +
                    "第四行放你給的其他指令：S180 = 速度 180 節。", cs),
                new InfoStep("你那句最後帶了「QNH 1020」：機場現在的氣壓，單位百帕。飛行員把高度表調到這個值，報的高度才準，" +
                    "所以它也複誦了一次。右上角的 QNH 就是它。", cs),
                new ActionStep("許可 ILS 進場：右鍵點 CAL101，選「許可 ILS 進場」。它會自己對準延長線，等碰到下滑道就沿著下降。",
                    new Expect(cs, Approach: true)),
                new WaitStep("等它碰到下滑道、開始下降。可以按上方的 4× 加速。看第四行多出來的進場許可：淡色 ILS05 是還沒對準；" +
                    "金色 LOC05 是對準延長線了；綠底 ILS05 是上了下滑道，這時第二行你給的 030 會不見，它改沿下滑道下降。", cs, w => Find(w, cs)?.GlideslopeCaptured == true),
                new ActionStep("它開始沿下滑道下降了。許可落地：右鍵點 CAL101，選「許可落地」。沒給的話，飛行員到跑道前會自己重飛。",
                    new Expect(cs, Landing: true)),
                new WaitStep("等它落地。許可落地那句最後的 wind 是跑道上的風：「wind 040 degrees 8 knots」= 從 040 度方向吹來、8 節；幾乎沒風時說 wind calm。" +
                    "飛行員落地前要知道風，起飛許可也會帶。右上角也有。標籤第四行的 LAND 是已許可落地；離跑道 5 海浬時 S180 會不見，飛行員自己減到進場速度。", cs, w => Landed(w, cs)),
            },
            airport => new[] { Fix(airport, "SENDA").Move(Fix(airport, "SENDA").BearingTo(Fix(airport, "LUMEN")), 6), Fix(airport, "SENDA"), airport.Runways[0].Threshold });
    }

    /// <summary>第二課：從 MIRRA 用航向繞進五邊（三邊、四邊、切入）。</summary>
    private static TutorialLesson Vectors()
    {
        const string cs = "ANA202";
        return new TutorialLesson(
            "引導進五邊",
            "從旁邊進來：用三個航向繞一個 U 字切進延長線",
            catalog =>
            {
                var world = NewWorld(catalog);
                world.Add(ArrivalBefore(catalog, "MIRRA1A", "MIRRA", nmBefore: 5, cs, "B738", 6000, 210));
                return world;
            },
            new TutorialStep[]
            {
                new InfoStep("ANA202 從西北方來，不在延長線上。要用航向帶它繞一個 U 字：先往外飛，再轉向延長線，最後斜斜切進去。淡色的線是建議路線。", cs),
                new InfoStep("延長線上的紫色扇形是 localizer 的訊號範圍：已許可 ILS 進場、朝跑道飛的飛機進到扇形裡才會自己對準。" +
                    "地圖上越靠近機場越深的藍色圈標著大約該在的高度（百呎），只是參考。", TutorialStep.Centerline),
                new WaitStep("等它飛到 MIRRA。", cs, w => Find(w, cs) is { } a && Vec2.Distance(a.Position, Fix(w.Airport!, "MIRRA")) < 1.5),
                new ActionStep("先往外飛：航向 230、高度 030、速度 180，一次送出。航向在羅盤左下方點 230。",
                    new Expect(cs, HeadingDeg: 230, AltitudeFt: 3000, SpeedKt: 180)),
                new WaitStep("標籤第四行的 H230 是你給的航向。它現在背著跑道飛。等它飛到延長線 13 海浬刻度的旁邊，太早轉會來不及下降。", cs,
                    w => Find(w, cs) is { } a && Ils.AlongTrackNm(w.ActiveRunway!, a.Position) >= 13),
                new ActionStep("轉向延長線：航向 140。", new Expect(cs, HeadingDeg: 140)),
                new WaitStep("等它離虛線大約 3 海浬。", cs, w => Find(w, cs) is { } a && Math.Abs(Ils.CrossTrackNm(w.ActiveRunway!, a.Position)) <= 3),
                new ActionStep("斜切進去：航向 080、速度 160，送出後再右鍵「許可 ILS 進場」。和延長線差 30°，飛機不會衝過頭。",
                    new Expect(cs, HeadingDeg: 80, SpeedKt: 160, Approach: true)),
                new WaitStep("等它對準延長線、碰到下滑道開始下降。對準之後標籤上的 H080 會不見，也不要再給航向，那會取消進場。可以按 4× 加速。",
                    cs, w => Find(w, cs)?.GlideslopeCaptured == true),
                new ActionStep("許可落地：右鍵點 ANA202，選「許可落地」。", new Expect(cs, Landing: true)),
                new WaitStep("等它落地。", cs, w => Landed(w, cs)),
            },
            airport =>
            {
                var rwy = airport.Runways[0];
                var mirra = Fix(airport, "MIRRA");
                double cross = Ils.CrossTrackNm(rwy, mirra);
                return new[]
                {
                    mirra.Move(mirra.BearingTo(Fix(airport, "HADEN")), 5), mirra,
                    OnApproach(rwy, 13, cross), OnApproach(rwy, 13.6, Math.Sign(cross) * 3), OnApproach(rwy, 11.5, 0), rwy.Threshold,
                };
            });
    }

    /// <summary>第三課：先放一架離場，再讓到場落地。</summary>
    private static TutorialLesson Departure()
    {
        const string dep = "JAL301";
        const string arr = "UIA302";
        return new TutorialLesson(
            "起飛與落地",
            "同一條跑道：趁到場還遠時放行離場",
            catalog =>
            {
                var world = NewWorld(catalog);
                var airport = world.Airport!;
                var sid = airport.Departures.First(s => s.Name == "NORTA1D");
                var route = sid.Fixes.Select(f => new RoutePoint(f.Fix, Fix(airport, f.Fix), f.AltFt, f.SpeedKt)).ToList();
                world.Add(Aircraft.Departure(dep, catalog.AircraftTypes["B738"], airport.Runways[0], route, sid.Name, catalog.SpokenCallsign(dep)));
                world.Add(ArrivalBefore(catalog, "SENDA1A", "SENDA", nmBefore: 10, arr, "AT72", 7000, 210));
                return world;
            },
            new TutorialStep[]
            {
                new InfoStep("右上角是離場進度條：停在跑道頭等待點、等你放行的飛機。地上的飛機只在這裡，雷達上看不到。", dep),
                new InfoStep($"只有一條跑道，起飛和落地輪流用。延長線上 {Ils.ReleaseDistanceNm:0.0} 海浬有一條「放行」短線：下一架到場機還在線外才放行離場，它來得及在到場機到之前離開跑道。到場的 UIA302 還在 25 海浬外，現在放行最安全。", arr),
                new ActionStep("放行：點進度條上的 JAL301，選「許可起飛」。", new Expect(dep, Takeoff: true)),
                new WaitStep("它會自己進跑道、滑跑、離地。", dep, w => Find(w, dep)?.Phase == FlightPhase.Airborne),
                new InfoStep("離地後它就出現在雷達上，自己沿虛線的離場程序（SID）爬到 7000 呎，出 30 海浬自動交給區管。通常不用管它。", dep),
                new ActionStep("接著處理到場的 UIA302，和第一課一樣：下降到 030、速度 180。", new Expect(arr, AltitudeFt: 3000, SpeedKt: 180)),
                new ActionStep("許可 ILS 進場。", new Expect(arr, Approach: true)),
                new WaitStep("等它碰到下滑道、開始下降。可以按 4× 加速。", arr, w => Find(w, arr)?.GlideslopeCaptured == true),
                new ActionStep("許可落地。", new Expect(arr, Landing: true)),
                new WaitStep("等它落地。", arr, w => Landed(w, arr)),
            },
            airport => new[] { Fix(airport, "SENDA").Move(Fix(airport, "SENDA").BearingTo(Fix(airport, "LUMEN")), 10), Fix(airport, "SENDA"), airport.Runways[0].Threshold });
    }

    /// <summary>第四課：兩架一前一後從 SENDA 直進，後面那架先在 SENDA 等待，等前機落地前再放出來。</summary>
    private static TutorialLesson Holding()
    {
        const string lead = "EVA501";
        const string follower = "UIA502";
        return new TutorialLesson(
            "在航點等待",
            "後面那架太近：先讓它在航點上繞圈，前機快落地再放出來",
            catalog =>
            {
                var world = NewWorld(catalog);
                world.Add(ArrivalBefore(catalog, "SENDA1A", "SENDA", nmBefore: 6, lead, "B738", 6000, 210));
                world.Add(ArrivalBefore(catalog, "SENDA1A", "SENDA", nmBefore: 10, follower, "B738", 7000, 210));
                return world;
            },
            new TutorialStep[]
            {
                new InfoStep("EVA501 和後面的 UIA502 都要從 SENDA 直進，只差 4 海浬。前機進五邊會減速，後機就會追上來，太近了。", follower),
                new InfoStep("這時候叫後面那架先在航點上空繞圈等，叫做「等待航線」：飛到航點、右轉往回飛一分鐘、再右轉飛回航點，一圈約 4 分鐘，一直重複。", follower),
                new ActionStep("先照第一課處理前機：EVA501 下降到 030、速度 180。", new Expect(lead, AltitudeFt: 3000, SpeedKt: 180)),
                new ActionStep("許可 EVA501 ILS 進場。", new Expect(lead, Approach: true)),
                new ActionStep("叫 UIA502 等待：右鍵點 UIA502，選「在航點等待」，再選 SENDA。", new Expect(follower, HoldFix: "SENDA")),
                new WaitStep("等它飛到 SENDA、右轉往回飛。標籤上的 HLD SENDA 表示它在等待。它維持現在的高度；速度沒給的話不超過 230 節。可以按 4× 加速。",
                    follower, w => Find(w, follower) is { IsHolding: true } a && Math.Abs(Heading.ShortestDelta(a.HeadingDeg, 230)) < 20),
                new InfoStep("繞圈的飛機占住航點上空的那個高度。如果再來一架也要在同一點等，要給它不同的高度，至少差 1000 呎，不然兩架在同一個圈裡會失隔。", follower),
                new WaitStep("等 EVA501 碰到下滑道、開始下降。", lead, w => Find(w, lead)?.GlideslopeCaptured == true),
                new ActionStep("許可 EVA501 落地。", new Expect(lead, Landing: true)),
                new WaitStep("UIA502 會一直繞圈，等 EVA501 落地。", lead, w => Landed(w, lead)),
                new InfoStep("跑道空出來了。要讓 UIA502 離開等待，給它新的路就好：航向、直飛、恢復照程序飛都會結束等待。", follower),
                new ActionStep("右鍵點 UIA502，選「恢復照程序飛」。它會飛回 SENDA，從那裡直進。", new Expect(follower, Resume: true)),
                new ActionStep("標籤第四行的 >SENDA 是它正飛向 SENDA，直飛航點也這樣標。現在叫 UIA502 下降到 030、速度 180。", new Expect(follower, AltitudeFt: 3000, SpeedKt: 180)),
                new ActionStep("許可 UIA502 ILS 進場。", new Expect(follower, Approach: true)),
                new WaitStep("等它碰到下滑道、開始下降。", follower, w => Find(w, follower)?.GlideslopeCaptured == true),
                new ActionStep("許可 UIA502 落地。", new Expect(follower, Landing: true)),
                new WaitStep("等它落地。", follower, w => Landed(w, follower)),
            },
            airport => new[] { Fix(airport, "SENDA").Move(Fix(airport, "SENDA").BearingTo(Fix(airport, "LUMEN")), 10), Fix(airport, "SENDA"), airport.Runways[0].Threshold });
    }

    /// <summary>教學的飛行員保留延遲，但不會複誦錯誤、要你再說一次或沒反應：第一次玩就碰到會卡住。</summary>
    private static World NewWorld(DataCatalog catalog) =>
        new(catalog.Airports[Airport], catalog.Pilot.WithMistakes(0), seed: 1);

    /// <summary>在到場程序上、某航點前 nmBefore 海浬處出現，朝該航點飛，之後照程序。</summary>
    private static Aircraft ArrivalBefore(DataCatalog catalog, string star, string fix, double nmBefore, string callsign, string type, double altitudeFt, double iasKt,
        bool checksIn = false)
    {
        var airport = catalog.Airports[Airport];
        var route = World.RouteOf(airport, airport.Stars.First(s => s.Name == star)).SkipWhile(p => p.Name != fix).ToList();
        int i = airport.Stars.First(s => s.Name == star).Fixes.ToList().FindIndex(f => f.Fix == fix);
        var previous = Fix(airport, airport.Stars.First(s => s.Name == star).Fixes[i - 1].Fix);
        var start = route[0].Pos.Move(route[0].Pos.BearingTo(previous), nmBefore);
        return new Aircraft(callsign, catalog.AircraftTypes[type], start, start.BearingTo(route[0].Pos), altitudeFt, iasKt, route, catalog.SpokenCallsign(callsign))
        {
            Procedure = checksIn ? star : null,
            ChecksIn = checksIn,
        };
    }

    private static Vec2 OnApproach(Runway rwy, double alongNm, double crossNm) =>
        rwy.Threshold.Move(rwy.CourseDeg + 180, alongNm).Move(rwy.CourseDeg + 90, crossNm);

    private static Vec2 Fix(AirportData airport, string name) => airport.Fixes.First(f => f.Name == name).Pos;

    private static Aircraft? Find(World world, string callsign) => world.Aircraft.FirstOrDefault(a => a.Callsign == callsign);

    private static bool Landed(World world, string callsign) =>
        world.Events.Any(e => e.Kind == SimEventKind.Landed && e.Callsign == callsign);
}
