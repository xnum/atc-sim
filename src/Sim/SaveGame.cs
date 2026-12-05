using AtcSim.Sim.Data;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace AtcSim.Sim;

/// <summary>
/// 一局的存檔（<see cref="World.Save"/>）：怎麼開局，加上玩家每一個輸入與當時的步數。不存飛機狀態，載入時重播（<see cref="World.Load"/>）。
/// <see cref="Fingerprint"/> 是存檔那一步的世界摘要，載入時用來發現重播出來的世界和存檔時不一樣。
/// </summary>
public sealed record SaveGame(
    int Version,
    string Airport,
    TrafficLevel Level,
    int Seed,
    PilotModel Pilot,
    long Tick,
    IReadOnlyList<SavedCommand> Commands,
    IReadOnlyList<SavedSequence> Sequences,
    string Fingerprint)
{
    /// <summary>存檔格式的版本；欄位改了就加一，舊格式的存檔讀不了。</summary>
    public const int CurrentVersion = 1;

    private static readonly JsonSerializerOptions Options = new()
    {
        Converters = { new JsonStringEnumConverter() },
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { AddCommandTypes } },
    };

    [JsonIgnore]
    public double TimeSeconds => Tick * World.TickSeconds;

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    public static SaveGame FromJson(string json) =>
        JsonSerializer.Deserialize<SaveGame>(json, Options) ?? throw new InvalidDataException("empty save");

    /// <summary>每一種指令都能存：用反射列出所有指令型別，之後新增的指令不用記得來這裡登記。</summary>
    private static void AddCommandTypes(JsonTypeInfo info)
    {
        if (info.Type != typeof(Command))
        {
            return;
        }

        info.PolymorphismOptions = new JsonPolymorphismOptions { TypeDiscriminatorPropertyName = "$type" };
        foreach (var type in typeof(Command).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(Command)) && !t.IsAbstract))
        {
            info.PolymorphismOptions.DerivedTypes.Add(new JsonDerivedType(type, type.Name));
        }
    }
}

/// <summary>玩家在第 <paramref name="Tick"/> 步下的指令（暫停時下的也記當時那一步）。</summary>
public sealed record SavedCommand(long Tick, Command Command);

/// <summary>玩家在第 <paramref name="Tick"/> 步排的到場順序；null = 恢復自動排序。</summary>
public sealed record SavedSequence(long Tick, IReadOnlyList<string>? Callsigns);

/// <summary>載入的世界。Diverged：重播出來的和存檔時不一樣（存檔後遊戲改過規則或資料）。</summary>
public sealed record LoadedGame(World World, bool Diverged);
