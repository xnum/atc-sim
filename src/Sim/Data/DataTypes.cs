namespace AtcSim.Sim.Data;

public enum WakeCategory { Light, Medium, Heavy }

/// <summary>
/// 機型性能。數值是近似值，用來呈現機型差異，不是真實性能手冊。
/// MinSpeedKt / MaxSpeedKt 是飛行員能接受的指定速度範圍，超出就回 Unable；指令面板的速度帶也把範圍外的格子灰掉。
/// ApproachSpeedKt 是最後進場速度，低於 MinSpeedKt：只有飛行員在五邊自己減速時才會用到，管制員不能指定。
/// RotateSpeedKt 是起飛滑跑時離地的速度。
/// </summary>
public sealed record AircraftType(
    string Icao,
    WakeCategory Wake,
    double ClimbFpm,
    double DescentFpm,
    double AccelKtPerSec,
    double DecelKtPerSec,
    double MinSpeedKt,
    double MaxSpeedKt,
    double ApproachSpeedKt,
    double RotateSpeedKt)
{
    /// <summary>管制員指定這個速度，飛行員接不接受。面板灰掉的格子和飛行員回 Unable 用同一個判斷。</summary>
    public bool AcceptsSpeed(double kt) => kt >= MinSpeedKt && kt <= MaxSpeedKt;
}

/// <summary>
/// 真實航空公司：ICAO 三碼（雷達標籤與進度條上的呼號前綴）、無線電通話代號（Telephony，例如華航 CAL 唸 Dynasty），
/// 以及它真的有在飛、遊戲也有的機型。交通產生器只讓航空公司飛自己機隊裡的機型。
/// </summary>
public sealed record Airline(string Icao, string Telephony, IReadOnlyList<string> Fleet);

/// <summary>
/// 飛行員反應的參數。延遲以秒為單位，在最小與最大值之間均勻取亂數。
/// 複誦錯誤的機率依句子長短：一句裡每多一項（航向、高度、速度、進場、落地、跑道許可）多一份，一句講三項就是三倍。
/// Say again、沒反應（沒聽到，整句不回也不做）是每次通話的機率。數值尚未定案，先放在資料檔方便調整。
/// </summary>
public sealed record PilotModel(
    double ReadbackDelayMinSec,
    double ReadbackDelayMaxSec,
    double ExecutionDelayMinSec,
    double ExecutionDelayMaxSec,
    double ReadbackErrorChancePerItem,
    double SayAgainChance,
    double SpeechWordsPerSec = 0,
    double NoResponseChance = 0)
{
    /// <summary>立即複誦、立即執行、永遠正確，講話不佔時間。</summary>
    public static readonly PilotModel Instant = new(0, 0, 0, 0, 0, 0);

    /// <summary>失誤（複誦錯誤、Say again、沒反應）的機率乘上 factor：0 = 不會失誤（教學），延遲不變。</summary>
    public PilotModel WithMistakes(double factor) => this with
    {
        ReadbackErrorChancePerItem = ReadbackErrorChancePerItem * factor,
        SayAgainChance = Math.Min(1, SayAgainChance * factor),
        NoResponseChance = Math.Min(1, NoResponseChance * factor),
    };

    /// <summary>一句話講多久（步數）。SpeechWordsPerSec 為 0 表示講話不佔時間。</summary>
    internal long SpeechTicks(string text) => SpeechWordsPerSec <= 0 ? 0
        : (long)Math.Ceiling(Phraseology.SpokenWords(text) / SpeechWordsPerSec / World.TickSeconds);
}

/// <summary>跑道。MissedApproachAltFt 是重飛後爬升到的高度。</summary>
public sealed record Runway(string Id, Vec2 Threshold, double CourseDeg, double LengthNm, double ElevationFt, double MissedApproachAltFt = 3000)
{
    /// <summary>跑道另一端。</summary>
    public Vec2 End => Threshold.Move(CourseDeg, LengthNm);
}

public sealed record Fix(string Name, Vec2 Pos);

/// <summary>到場程序上的一個點。高度是「在此高度通過」，速度是「通過時的速度」。</summary>
public sealed record StarFix(string Fix, double? AltFt = null, double? SpeedKt = null);

public sealed record Star(string Name, IReadOnlyList<StarFix> Fixes);

/// <summary>離場程序：從跑道起飛後依序飛過的航點。高度是「爬升到」，最後一點的高度是程序的頂高度。</summary>
public sealed record Sid(string Name, string Runway, IReadOnlyList<StarFix> Fixes);

/// <summary>交通組成裡的一種機型和它的比重（不必加總為 1）。</summary>
public sealed record TypeShare(string Type, double Weight);

/// <summary>
/// 機場的交通組成：機場大小決定飛來的機型和航空公司。小機場以 ATR 的國內線為主，
/// 中型機場 737 為主、ATR 飛國內線、A330 偶爾來，大型樞紐以廣體客機的國際線為主。
/// Airlines 是有飛這座機場的航空公司；每架飛機先依比重抽機型，再從其中有這個機型的航空公司抽一家。
/// </summary>
public sealed record TrafficMix(IReadOnlyList<TypeShare> Types, IReadOnlyList<string> Airlines);

public sealed record AirportData(
    string Icao,
    string Name,
    IReadOnlyList<Runway> Runways,
    IReadOnlyList<Fix> Fixes,
    IReadOnlyList<Star> Stars,
    IReadOnlyList<Vec2> Coastline,
    IReadOnlyList<Sid>? Sids = null,
    TrafficMix? Traffic = null)
{
    public IReadOnlyList<Sid> Departures => Sids ?? Array.Empty<Sid>();
}

public sealed record Spawn(double AtSec, string Callsign, string Type, string Star);

public sealed record Scenario(string Name, string Airport, IReadOnlyList<Spawn> Spawns);
