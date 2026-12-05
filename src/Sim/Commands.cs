namespace AtcSim.Sim;

/// <summary>玩家（或重播、測試、之後的語音輸入）對模擬下的指令。核心只透過指令改變狀態。</summary>
public abstract record Command(string Callsign);

public enum TurnDirection { Left, Right }

// ── 管制員的無線電通話：經過飛行員，有複誦延遲、反應延遲，可能複誦錯誤、Unable 或 Say again。
//    遊戲的玩家輸入只能用這一類。

/// <summary>
/// 一次通話裡的航向、高度、速度指令，沒給的欄位為 null。
/// 指定轉向（Turn）只在要飛機反向大轉時使用；null 表示走最短方向。
/// SpeedUntilNm：速度守到五邊離跑道頭幾海浬（「160 knots until 4 miles final」）；null 是平常的 5 海浬，不講出來。
/// </summary>
public sealed record Transmit(
    string Callsign,
    double? HeadingDeg = null,
    TurnDirection? Turn = null,
    double? AltitudeFt = null,
    double? SpeedKt = null,
    double? SpeedUntilNm = null) : Command(Callsign);

/// <summary>直飛航點。航點在程序上就接回程序，不在程序上就飛到該點後維持航向。</summary>
public sealed record ProceedDirect(string Callsign, string Fix) : Command(Callsign);

/// <summary>恢復照程序飛：直飛程序上的下一個航點，並恢復程序上的高度與速度限制。</summary>
public sealed record ResumeOwnNavigation(string Callsign) : Command(Callsign);

/// <summary>許可 ILS 進場。飛機繼續照目前的航向飛，進入 localizer 訊號範圍才截獲。</summary>
public sealed record ClearedApproach(string Callsign, string Runway) : Command(Callsign);

/// <summary>許可落地。沒有這個許可，飛行員到決斷高度就自行重飛。</summary>
public sealed record ClearedToLand(string Callsign, string Runway) : Command(Callsign);

/// <summary>繼續進場：跑道還沒淨空，落地許可晚點給。飛行員不會再主動要落地許可，但到決斷點還沒拿到一樣重飛。</summary>
public sealed record ContinueApproach(string Callsign, string Runway) : Command(Callsign);

/// <summary>只回應到場機的報到：「Dynasty 101, Kestrel Approach, radar contact」，沒有其他指令。</summary>
public sealed record AcknowledgeCheckIn(string Callsign) : Command(Callsign);

/// <summary>重飛：沿跑道航向爬升到重飛高度。</summary>
public sealed record GoAround(string Callsign) : Command(Callsign);

/// <summary>在航點等待：右轉、一分鐘航段，入航航道是收到指令時飛向航點的方向。維持目前高度。</summary>
public sealed record HoldAt(string Callsign, string Fix) : Command(Callsign);

/// <summary>
/// 原地轉一圈（orbit left / right）：往指定方向轉 360°，轉完回到原本的航向或程序。用來讓飛機晚一點到、拉開和前機的距離。
/// 用語照 ICAO（UAE GCAA AMC-69 4.3.3「KISH AIR 7136 ORBIT LEFT FOR SEQUENCING」）。
/// </summary>
public sealed record Orbit(string Callsign, TurnDirection Direction) : Command(Callsign);

/// <summary>進跑道等待。</summary>
public sealed record LineUpAndWait(string Callsign) : Command(Callsign);

/// <summary>
/// 條件式進跑道：「behind landing Dynasty 101, line up runway 05 behind」（蘇黎世：「behind Lufthansa line up runway 28 behind」）。
/// 等 Traffic（五邊上最前面那架到場機）落地從前面過去，飛行員自己進跑道等待，管制員不用再講一次。
/// </summary>
public sealed record LineUpBehind(string Callsign, string Traffic) : Command(Callsign);

/// <summary>許可起飛。還在等待點就直接滑進跑道起飛。</summary>
public sealed record ClearedForTakeoff(string Callsign) : Command(Callsign);

/// <summary>取消起飛許可。滑跑速度太快時飛行員會回 Unable。</summary>
public sealed record CancelTakeoff(string Callsign) : Command(Callsign);

// ── 直接設定自動駕駛，繞過飛行員、立即生效。
//    給飛行性能測試與飛行員執行指令用，遊戲輸入不應使用。

public sealed record AssignHeading(string Callsign, double HeadingDeg, TurnDirection? Turn = null) : Command(Callsign);

public sealed record AssignAltitude(string Callsign, double AltitudeFt) : Command(Callsign);

public sealed record AssignSpeed(string Callsign, double SpeedKt) : Command(Callsign);
