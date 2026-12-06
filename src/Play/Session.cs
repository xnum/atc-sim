using System.Text.Json;
using AtcSim.Sim;
using AtcSim.Sim.Data;

namespace AtcSim.Play;

/// <summary>
/// 一局文字試玩。每次執行都是新的程序：從存檔（和遊戲同一種 <see cref="SaveGame"/>，遊戲也能載入）重播回上次停下的那一步，
/// 下指令、往前走，再存回去。旁邊的 .meta.json 記看過的提示、無線電和事件報到哪裡。
/// </summary>
public sealed class Session
{
    /// <summary>一次 wait 最多走這麼久：真人一直看著畫面，不會閉眼兩分鐘以上。</summary>
    public const double MaxWaitSec = 120;

    private Session(World world, Meta meta)
    {
        World = world;
        State = meta;
    }

    public World World { get; }

    public Meta State { get; }

    /// <summary>報告和 wait 期間出現的第一次提示（遊戲裡會暫停、跳出說明框）。</summary>
    public List<TipText> NewTips { get; } = new();

    /// <summary>看過哪些提示、無線電和事件報告到第幾則。</summary>
    public sealed class Meta
    {
        public List<Tip> SeenTips { get; set; } = new();
        public int RadioReported { get; set; }
        public int EventsReported { get; set; }
    }

    private static readonly JsonSerializerOptions MetaJson = new() { WriteIndented = true };

    /// <summary>開新的一局：和遊戲開始畫面選交通量一樣，飛行員失誤是預設的「偶爾」。</summary>
    public static Session New(DataCatalog catalog, TrafficLevel level, int seed) =>
        new(World.WithTraffic(catalog, "ZKES", level, seed, catalog.Pilot.WithMistakes(1)), new Meta());

    public static Session Open(DataCatalog catalog, string path)
    {
        var loaded = World.Load(catalog, SaveGame.FromJson(File.ReadAllText(path)));
        if (loaded.Diverged)
        {
            throw new InvalidDataException("重播出來的局面和上次存的不一樣（模擬規則改過），這一局不能接著玩，請開新的一局");
        }

        var meta = File.Exists(MetaPath(path)) ? JsonSerializer.Deserialize<Meta>(File.ReadAllText(MetaPath(path))) ?? new Meta() : new Meta();
        return new Session(loaded.World, meta);
    }

    public void SaveTo(string path)
    {
        File.WriteAllText(path, World.Save().ToJson());
        File.WriteAllText(MetaPath(path), JsonSerializer.Serialize(State, MetaJson));
    }

    private static string MetaPath(string path) => path + ".meta.json";

    /// <summary>
    /// 讓模擬往前走最多 seconds 秒。真人會被頻率上的聲音和雷達上的變化叫回來，所以遇到要注意的事就提早停下，回傳原因；走完為 null。
    /// </summary>
    public string? Wait(double seconds)
    {
        long ticks = (long)Math.Round(Math.Clamp(seconds, 0, MaxWaitSec) / World.TickSeconds);
        var awaiting = World.Aircraft.Where(a => a.Pilot.AwaitingAnswer).Select(a => a.Callsign).ToHashSet();
        var stca = World.Separation.StcaAlerts.ToHashSet();
        var known = World.Aircraft.Select(a => a.Callsign).ToHashSet();
        var holding = World.Aircraft.Where(a => a.Phase == FlightPhase.Holding).Select(a => a.Callsign).ToHashSet();
        int events = World.Events.Count;

        // 提示每次從開局看起，沒講過的才講：上次停下時還在等頻率空出來的，這次補講。
        // 不把看到哪裡存起來，分好幾次執行和一口氣玩才會在同一刻講出同一則。
        var tips = new TipWatcher(State.SeenTips);
        for (long i = 0; i < ticks; i++)
        {
            World.Advance(World.TickSeconds);
            if (tips.Next(World) is { } tip)
            {
                NewTips.Add(tip);
                State.SeenTips.Add(tip.Tip);
                return $"第一次碰到的提示：{tip.Title}";
            }

            if (Attention(awaiting, stca, known, holding, events) is { } reason)
            {
                return reason;
            }
        }

        return null;
    }

    private string? Attention(HashSet<string> awaiting, HashSet<AircraftPair> stca, HashSet<string> known, HashSet<string> holding, int events)
    {
        var e = World.Events.Skip(events).FirstOrDefault(e => e.Kind is not (SimEventKind.Landed or SimEventKind.Departed));
        if (e is not null)
        {
            return $"事件：{Report.Describe(e)}";
        }

        if (World.Separation.StcaAlerts.FirstOrDefault(p => !stca.Contains(p)) is { A: not null } alert)
        {
            return $"STCA 警告：{alert.A} / {alert.B}";
        }

        foreach (var a in World.Aircraft)
        {
            if (a.Pilot.AwaitingAnswer && !awaiting.Contains(a.Callsign))
            {
                return $"{a.Callsign} 在等你回應";
            }

            if (!known.Contains(a.Callsign) && a.Phase == FlightPhase.Airborne)
            {
                return $"新的到場機 {a.Callsign} 進來了";
            }

            if (a.Phase == FlightPhase.Holding && !holding.Contains(a.Callsign))
            {
                return $"離場機 {a.Callsign} 到等待點了";
            }

            if (Rejected(a) is { } why)
            {
                return why;
            }
        }

        return null;
    }

    /// <summary>這一步剛發生的 Unable、Say again、複誦錯誤（畫面上紅色抖動、淡出、跳成別的值）。</summary>
    private string? Rejected(Aircraft a)
    {
        var p = a.Pilot;
        return Check(p.Lateral) ?? Check(p.Altitude) ?? Check(p.Speed) ?? Check(p.Approach) ?? Check(p.Landing) ?? Check(p.Ground);

        string? Check<T>(Clearance<T>? c)
            where T : notnull
        {
            if (c is null || c.PhaseTick != World.Tick)
            {
                return null;
            }

            return c.Phase switch
            {
                ClearancePhase.Unable => $"{a.Callsign} 回 Unable",
                ClearancePhase.SayAgain => $"{a.Callsign} 說 say again",
                ClearancePhase.ReadBack when !EqualityComparer<T>.Default.Equals(c.ReadBack, c.Commanded) => $"{a.Callsign} 複誦的和你說的不一樣",
                _ => null,
            };
        }
    }
}
