using System.Diagnostics;
using System.Reflection;
using AtcSim.Sim.Data;
using Xunit.Abstractions;

namespace AtcSim.Sim.Tests;

/// <summary>
/// 存檔、載入（docs/design.md「存檔」）：存的是開局參數和玩家的輸入，載入時重播。
/// 重播要回到一模一樣的世界——飛機、分數、說過的話都一樣——之後接著玩也要和沒中斷過一樣。
/// </summary>
public class SaveGameTests(ITestOutputHelper output)
{
    private static readonly DataCatalog Catalog = DataCatalog.LoadEmbedded();

    /// <summary>
    /// 笨管制員之外，再做玩家會做、而笨管制員不做的事：在進度條上排順序（影響「number 2」）、叫已許可進場的繼續進場、
    /// 暫停時下指令（同一步連下兩句）。只看世界狀態決定，兩個世界狀態一樣就下一樣的指令。
    /// </summary>
    private static void PlayLikeAPlayer(World world, int round)
    {
        var arrivals = world.ArrivalOrder().Where(a => a.Phase == FlightPhase.Airborne).ToList();
        if (round % 20 == 5)
        {
            world.SetArrivalSequence(arrivals.Select(a => a.Callsign).Reverse());
        }

        if (round % 20 == 15)
        {
            world.SetArrivalSequence(null);
        }

        foreach (var a in arrivals.Where(a => SpecialCommands.IsAvailable(world, a, SpecialCommand.ContinueApproach)).Take(1))
        {
            world.Issue(new ContinueApproach(a.Callsign, world.ActiveRunway!.Id));
        }

        if (round % 7 == 0 && arrivals.FirstOrDefault(a => !a.LocalizerCaptured) is { } far)
        {
            world.Issue(new Transmit(far.Callsign, SpeedKt: 210));
            world.Issue(new Transmit(far.Callsign, AltitudeFt: 5000)); // 改主意：同一步的第二句
        }
    }

    private static World Play(World world, double untilSec, ref int round)
    {
        var bot = new AutoplayTests.Bot(world);
        while (world.TimeSeconds < untilSec)
        {
            world.Advance(4);
            bot.Act();
            PlayLikeAPlayer(world, round++);
        }

        return world;
    }

    private static SaveGame RoundTrip(SaveGame save) => SaveGame.FromJson(save.ToJson());

    /// <summary>世界的全部可見狀態：用來比兩個世界是不是同一個。</summary>
    private static string Describe(World world) =>
        world.Fingerprint() + "\n" + string.Join("\n", world.Radio.Select(m => $"{m.Tick}-{m.EndTick} {m.Callsign}: {m.Text}"))
        + "\n" + string.Join("\n", world.Events) + "\n" + string.Join("\n", world.ArrivalOrder().Select(a => a.Callsign))
        + "\n" + string.Join("\n", world.ExpectedArrivals.Select(e => $"{e.Callsign} {e.DueSec}"));

    [Fact]
    public void A_saved_game_loads_back_into_the_same_world()
    {
        int round = 0;
        var world = Play(World.WithTraffic(Catalog, "ZKES", TrafficLevel.Heavy, 3), 1800, ref round);
        world.Issue(new Transmit(world.Aircraft.First(a => a.Phase == FlightPhase.Airborne).Callsign, HeadingDeg: 90)); // 暫停時下的，還沒生效

        var stopwatch = Stopwatch.StartNew();
        var loaded = World.Load(Catalog, RoundTrip(world.Save()));
        output.WriteLine($"replayed {world.TimeSeconds / 60:F0} min, {world.Issued.Count} commands in {stopwatch.ElapsedMilliseconds} ms");

        Assert.False(loaded.Diverged);
        Assert.Equal(Describe(world), Describe(loaded.World));
        Assert.True(world.Events.Count(e => e.Kind is SimEventKind.Landed or SimEventKind.Departed) > 5, "the game should have gone somewhere");
    }

    [Fact]
    public void Playing_on_after_a_save_and_load_is_the_same_as_never_stopping()
    {
        // 載入後的世界要記得重播過的輸入：再存一次、再載一次，還是同一局。
        int round = 0;
        var straight = Play(World.WithTraffic(Catalog, "ZKES", TrafficLevel.Medium, 7), 900, ref round);
        var save = RoundTrip(straight.Save());
        int roundAtSave = round;
        Play(straight, 1500, ref round);

        round = roundAtSave;
        var resumed = Play(World.Load(Catalog, save).World, 1500, ref round);
        var again = World.Load(Catalog, RoundTrip(resumed.Save()));

        Assert.False(again.Diverged);
        Assert.Equal(Describe(straight), Describe(resumed));
        Assert.Equal(Describe(straight), Describe(again.World));
    }

    [Fact]
    public void A_save_that_no_longer_replays_to_the_same_world_says_so()
    {
        // 存檔後遊戲改了規則或資料，同樣的輸入會走出別的結果；不能裝作載入成功。這裡把飛行員講話的速度改快一點來模擬資料改過。
        int round = 0;
        var world = Play(World.WithTraffic(Catalog, "ZKES", TrafficLevel.Light, 5), 900, ref round);
        var save = world.Save();
        var changed = save with { Pilot = save.Pilot with { SpeechWordsPerSec = save.Pilot.SpeechWordsPerSec * 1.1 } };

        Assert.True(World.Load(Catalog, changed).Diverged);
        Assert.False(World.Load(Catalog, save).Diverged);
    }

    [Fact]
    public void Every_kind_of_command_survives_the_save_file()
    {
        // 用反射列出所有指令：之後新增的指令存不進去，這裡會先失敗。
        var commands = typeof(Command).Assembly.GetTypes()
            .Where(t => t.IsSubclassOf(typeof(Command)) && !t.IsAbstract)
            .Select(t => (Command)Sample(t.GetConstructors().Single()))
            .ToList();
        Assert.True(commands.Count >= 16, $"only {commands.Count} command types found");
        var save = new SaveGame(SaveGame.CurrentVersion, "ZKES", TrafficLevel.Medium, 1, Catalog.Pilot, 100,
            commands.Select((c, i) => new SavedCommand(i, c)).ToList(), new[] { new SavedSequence(3, new[] { "A", "B" }), new SavedSequence(4, null) }, "x");

        var back = RoundTrip(save);

        Assert.Equal(commands, back.Commands.Select(c => c.Command));
        Assert.Equal(save with { Commands = back.Commands, Sequences = back.Sequences }, back);
        Assert.Equal(new[] { "A", "B" }, back.Sequences[0].Callsigns);
        Assert.Null(back.Sequences[1].Callsigns);
    }

    /// <summary>每個參數填非預設值（null 欄位也填上），才看得出哪個欄位沒存到。</summary>
    private static object Sample(ConstructorInfo ctor) => ctor.Invoke(ctor.GetParameters().Select(p =>
        (Nullable.GetUnderlyingType(p.ParameterType) ?? p.ParameterType) switch
        {
            var t when t == typeof(string) => (object)$"{p.Name}1",
            var t when t == typeof(double) => 123.5,
            var t when t.IsEnum => Enum.GetValues(t).GetValue(1)!,
            var t => throw new NotSupportedException($"{ctor.DeclaringType!.Name}.{p.Name}: {t.Name}"),
        }).ToArray());
}
