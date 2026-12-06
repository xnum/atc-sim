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

/// <summary>
/// 跑道。MissedApproachAltFt 是重飛後爬升到的高度。
/// InterceptAltFt 是進場圖上對準 localizer 後可以下降到的最低高度（最後進場點的高度，約 6 海浬處接下滑道）：
/// 已許可進場、對準時還在下滑道上方的飛機往這裡降，從上方穿過下滑道時接上。
/// Id 是編號加上平行跑道的 L / R / C（05L）。
/// MissedApproachHeadingDeg 是重飛後飛的航向，不寫就是跑道航向。平行跑道要寫：重飛航線和隔壁跑道的離場、重飛航線分開 30° 以上，
/// 兩條跑道才能同時用（ICAO Doc 4444 6.7.3）。
/// </summary>
public sealed record Runway(string Id, Vec2 Threshold, double CourseDeg, double LengthNm, double ElevationFt, double MissedApproachAltFt = 3000,
    double InterceptAltFt = 2000, double? MissedApproachHeadingDeg = null)
{
    /// <summary>跑道另一端。</summary>
    public Vec2 End => Threshold.Move(CourseDeg, LengthNm);

    /// <summary>重飛後飛的航向。</summary>
    public double MissedApproachCourseDeg => MissedApproachHeadingDeg ?? CourseDeg;
}

public sealed record Fix(string Name, Vec2 Pos);

/// <summary>到場程序上的一個點。高度是「在此高度通過」，速度是「通過時的速度」。</summary>
public sealed record StarFix(string Fix, double? AltFt = null, double? SpeedKt = null);

/// <summary>
/// 到場程序。Approach 是接在程序終點後面的公告進場路線（三邊、四邊、切入點），飛到五邊上的切入點：
/// 照程序飛的飛機收到進場許可，就接著飛這段、照上面的高度下降，不用雷達引導。沒有的（終點已在延長線上）為 null。
/// Runway 是這條程序落的跑道，進場路線接到它的五邊；不寫是機場的第一條跑道。
/// </summary>
public sealed record Star(string Name, IReadOnlyList<StarFix> Fixes, IReadOnlyList<StarFix>? Approach = null, string? Runway = null);

/// <summary>離場程序：從跑道起飛後依序飛過的航點。高度是「爬升到」，最後一點的高度是程序的頂高度。</summary>
public sealed record Sid(string Name, string Runway, IReadOnlyList<StarFix> Fixes);

/// <summary>交通組成裡的一種機型和它的比重（不必加總為 1）。</summary>
public sealed record TypeShare(string Type, double Weight);

/// <summary>
/// 機場的交通組成：機場大小決定飛來的機型和航空公司。小機場以 ATR 的國內線為主，
/// 中型機場 737 為主、ATR 飛國內線、A330 偶爾來，大型樞紐以廣體客機的國際線為主。
/// Airlines 是有飛這座機場的航空公司；每架飛機先依比重抽機型，再從其中有這個機型的航空公司抽一家。
/// </summary>
public sealed record TrafficMix(IReadOnlyList<TypeShare> Types, IReadOnlyList<string> Airlines, IReadOnlyList<HourlyFlights>? Schedule = null);

/// <summary>
/// 一天裡某個鐘點（當地時間 Hour:00–Hour:59）排定的到場、離場班次數，照真實機場的班表數的（見 design.md「交通與計分」）。
/// 中、重交通照這份班表的起伏產生交通，再加快播放（<see cref="TrafficSettings"/>）。
/// </summary>
public sealed record HourlyFlights(int Hour, int Arrivals, int Departures);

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

    /// <summary>有離場程序的跑道，也就是離場機用的跑道，依資料裡的順序。</summary>
    public IReadOnlyList<Runway> DepartureRunways => Runways.Where(r => Departures.Any(s => s.Runway == r.Id)).ToList();

    /// <summary>這條到場程序落的跑道（沒寫就是第一條）。</summary>
    public Runway? RunwayOf(Star star) => star.Runway is { } id ? Runways.FirstOrDefault(r => r.Id == id) : Runways.FirstOrDefault();
}

public sealed record Spawn(double AtSec, string Callsign, string Type, string Star);

public sealed record Scenario(string Name, string Airport, IReadOnlyList<Spawn> Spawns);

/// <summary>飛行員閒聊、報告、詢問會在哪一段講（見 <see cref="ChatterEvent"/>）。</summary>
public enum ChatterPhase
{
    /// <summary>到場機在空中、已經聯絡上、還沒對準 localizer。</summary>
    Descent,

    /// <summary>到場機已對準、已拿到落地許可、離跑道 2 海浬以外。</summary>
    Final,

    /// <summary>到場機落地後在跑道上減速。</summary>
    Rollout,

    /// <summary>離場機在等待點、已經喊過 ready。</summary>
    HoldingPoint,

    /// <summary>離場機起飛後爬升中、還沒交給區管。</summary>
    Climb,
}

/// <summary>飛行員要求的事，管制員給了哪一種指令就算批准（給了就不用再回）。</summary>
public enum ChatterApproval { Heading, Altitude, Orbit }

/// <summary>
/// 一種隨機的非例行通話（docs/design.md「生活感的通話」，資料在 data/chatter.json）：飛行員在 <paramref name="Phase"/> 講 <paramref name="Say"/>。
/// <paramref name="Answer"/> 是管制員「回應」時講的話；null 表示不用回（感謝、按錯鍵的客艙廣播）。
/// <paramref name="Reply"/> 是飛行員聽到回應後回的話，預設只回呼號。
/// <paramref name="ApprovedBy"/>：這是要求，給了這一種指令就是批准；回應（Answer）就是不批准。
/// <paramref name="Weight"/> 是相對的發生頻率：3 天天有、2 每週、1 少見。<paramref name="Source"/> 記出處，不給玩家看。
/// 文字裡的 {callsign}、{qnh} 之類在講出去時才填（<see cref="Chatter.Fill"/>）。
/// </summary>
public sealed record ChatterEvent(
    string Id,
    ChatterPhase Phase,
    int Weight,
    string Say,
    string Source,
    string? Answer = null,
    string? Reply = null,
    ChatterApproval? ApprovedBy = null)
{
    public bool IsDeparture => Phase is ChatterPhase.HoldingPoint or ChatterPhase.Climb;
}
