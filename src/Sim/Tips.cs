using System.Text.RegularExpressions;
using AtcSim.Sim.Data;

namespace AtcSim.Sim;

/// <summary>
/// 正式遊戲裡第一次碰到才講的事。教學教的是每架都會遇到的流程；這些是偶爾才發生、或要先遇到才有感覺的，
/// 寫在說明視窗裡沒人會讀，所以等它真的發生時暫停一下，用兩三句講清楚，之後就不再講。
/// </summary>
public enum Tip
{
    Heavy,
    Queued,
    ReadbackError,
    SayAgain,
    Number,
    Emergency,
    MinimumFuel,
    WeatherGoAround,
    GoAround,
    Orbit,
    ApproachRoute,
    ChartDescent,
    DirectRequest,
    Chatter,
}

public sealed record TipText(Tip Tip, string Callsign, string Title, string Text);

/// <summary>
/// 看模擬裡發生了什麼，挑出還沒講過的那一則。只讀世界、不抽亂數、不改狀態：開著提示的一局和關著的交通完全一樣。
/// 事件與無線電用游標往下看，提示框開著時不呼叫 <see cref="Next"/>，之後也不會漏掉。
/// </summary>
public sealed class TipWatcher(IEnumerable<Tip> seen)
{
    private static readonly Regex NumberPhrase = new(@", number (\d+),", RegexOptions.Compiled);
    private static readonly Regex DirectPhrase = new(@", request direct (\w+)$", RegexOptions.Compiled);

    private readonly HashSet<Tip> _seen = new(seen);
    private int _events;
    private int _radio;
    private int _chatter;

    /// <summary>接著載入的存檔看：存檔之前發生的事不再拿出來講，只講載入之後的。</summary>
    public TipWatcher(IEnumerable<Tip> seen, World resumed) : this(seen)
    {
        _events = resumed.Events.Count;
        _radio = resumed.Radio.Count;
        _chatter = resumed.Chatter.Count;
    }

    public IReadOnlyCollection<Tip> Seen => _seen;

    private TipText? _pending;

    /// <summary>
    /// 下一則該講的提示；回傳的就算講過了。看到了先記著，等頻率上那段通話講完才拿出來：
    /// 「MAYDAY」要先聽到飛行員喊，才解釋它喊了什麼。只有「指令在排隊」當下就講，講的正是還沒輪到的那句。
    /// </summary>
    public TipText? Next(World world)
    {
        _pending ??= FromEvents(world) ?? FromRadio(world) ?? FromChatter(world) ?? FromState(world);
        if (_pending is not { } tip || (tip.Tip != Tip.Queued && !world.FrequencyIdle))
        {
            return null;
        }

        _pending = null;
        _seen.Add(tip.Tip);
        return tip;
    }

    private bool Due(Tip tip) => !_seen.Contains(tip);

    private TipText? FromEvents(World world)
    {
        while (_events < world.Events.Count)
        {
            var e = world.Events[_events++];
            TipText? tip = e.Kind switch
            {
                SimEventKind.Emergency when Due(Tip.Emergency) => Emergency(e.Callsign),
                SimEventKind.MinimumFuel when Due(Tip.MinimumFuel) => MinimumFuel(e.Callsign),
                SimEventKind.GoAround when RandomGoAround.IsRandom(e.Detail) && Due(Tip.WeatherGoAround) => WeatherGoAround(e.Callsign, e.Detail!),
                SimEventKind.GoAround when e.Detail is not null && !RandomGoAround.IsRandom(e.Detail) && Due(Tip.GoAround) => GoAround(e.Callsign, e.Detail),
                SimEventKind.LossOfSeparation when Due(Tip.Orbit) => Orbit(e.Callsign),
                _ => null,
            };
            if (tip is not null)
            {
                return tip;
            }
        }

        return null;
    }

    private TipText? FromRadio(World world)
    {
        while (_radio < world.Radio.Count)
        {
            var m = world.Radio[_radio++];
            if (m.Speaker == Speaker.Controller && Due(Tip.Number) && NumberPhrase.Match(m.Text) is { Success: true } number)
            {
                return Number(m.Callsign, number.Groups[1].Value);
            }

            // 報「established」的時候講：它接著就往下降，玩家會想知道為什麼。
            if (m.Speaker == Speaker.Pilot && Due(Tip.ChartDescent) && m.Text.Contains("established localizer", StringComparison.Ordinal)
                && world.Aircraft.FirstOrDefault(a => a.Callsign == m.Callsign) is { DescendingOnChart: true } descending)
            {
                return ChartDescent(m.Callsign, descending.ClearedAltitudeFt);
            }

            if (m.Speaker == Speaker.Pilot && Due(Tip.DirectRequest) && DirectPhrase.Match(m.Text) is { Success: true } direct)
            {
                return DirectRequest(m.Callsign, direct.Groups[1].Value);
            }

            if (m.Speaker == Speaker.Pilot && Due(Tip.SayAgain) && m.Text.StartsWith("Say again,", StringComparison.Ordinal))
            {
                return SayAgain(m.Callsign);
            }
        }

        return null;
    }

    /// <summary>第一次有飛行員報告、詢問、要求、等你回的時候講：怎麼回、不回會怎樣。不用回的閒聊（道謝、按錯鍵）不講。</summary>
    private TipText? FromChatter(World world)
    {
        while (_chatter < world.Chatter.Count)
        {
            var c = world.Chatter[_chatter++];
            if (Due(Tip.Chatter) && world.Aircraft.FirstOrDefault(a => a.Callsign == c.Callsign)?.Pilot.UnansweredCall is { } call)
            {
                return Chatter(c.Callsign, call.ApprovedBy is not null);
            }
        }

        return null;
    }

    private TipText? FromState(World world)
    {
        foreach (var a in world.Aircraft)
        {
            if (Due(Tip.Queued) && a.Pilot.HasQueued)
            {
                return Queued(a.Callsign);
            }

            if (Due(Tip.ReadbackError) && (Wrong(a.Pilot.Lateral) || Wrong(a.Pilot.Altitude) || Wrong(a.Pilot.Speed)))
            {
                return ReadbackError(a.Callsign);
            }

            if (Due(Tip.Heavy) && a.Type.Wake == WakeCategory.Heavy)
            {
                return Heavy(a.Callsign);
            }

            if (Due(Tip.ApproachRoute) && a.OnApproachRoute)
            {
                return ApproachRoute(a.Callsign);
            }
        }

        return null;
    }

    private static bool Wrong<T>(Clearance<T>? c) where T : notnull =>
        c is { Phase: ClearancePhase.ReadBack or ClearancePhase.Executing } && !EqualityComparer<T>.Default.Equals(c.Commanded, c.ReadBack);

    private static TipText Heavy(string cs) => new(Tip.Heavy, cs, "重型機",
        $"{cs} 是重型機，標籤上寫 H。它的翼尖會拖出很強的旋渦（尾流），後面的飛機要離遠一點：" +
        "五邊上 Medium 跟在 Heavy 後面要 5 海浬（前機後方的橘色橫線就是後機最近能到的地方），Heavy 起飛後 Medium 要等 2 分鐘才能起飛。");

    private static TipText Queued(string cs) => new(Tip.Queued, cs, "指令在排隊",
        $"頻率一次只能一個人講。現在有人在講，你給 {cs} 的指令先排隊，標籤上是藍框，等頻率空了才講出去。同一架排隊的指令會合成一句。");

    private static TipText ReadbackError(string cs) => new(Tip.ReadbackError, cs, "複誦錯了",
        $"{cs} 念回來的和你說的不一樣。標籤和面板上實心的值是它念回來的，它會照錯的飛。再點它、給一次正確的值，新的會取代錯的。");

    private static TipText SayAgain(string cs) => new(Tip.SayAgain, cs, "Say again",
        $"{cs} 說「say again」：它沒聽清楚，剛才那句不算數，標籤上的值會淡掉。點它再講一次。");

    private static TipText Number(string cs, string n) => new(Tip.Number, cs, $"Number {n}",
        $"你剛才跟 {cs} 講的「number {n}」是它的落地順序：前面還有飛機要先落地，順序照左側到場進度條。" +
        "標籤上寫 CONT（繼續進場）：continue approach 不是落地許可，跑道淨空後還要再許可落地，那時會變成 LAND。");

    private static TipText Emergency(string cs) => new(Tip.Emergency, cs, "MAYDAY",
        $"{cs} 宣告緊急，標籤和進度條出現紅底 7700。讓它優先落地：宣告後每有一架別的到場機比它先落地就 −20；宣告時已經對準 localizer 的不算。");

    private static TipText MinimumFuel(string cs) => new(Tip.MinimumFuel, cs, "MINIMUM FUEL",
        $"{cs} 等太久，油快不夠了，標籤上出現紅框 FUEL。現在只是告訴你、不扣分；再讓它等下去，它會喊 MAYDAY FUEL，變成緊急機並 −30。");

    private static TipText Orbit(string cs) => new(Tip.Orbit, cs, "失隔：讓後面那架晚一點到",
        $"{cs} 和別架水平不到 3 海浬、高度不到 1000 呎，失去隔離。兩架快要擠在一起時，可以叫後面那架原地轉一圈：" +
        "右鍵點它，選「原地轉一圈」再選左或右。它轉 360°（約兩分鐘）後接著飛原本的航向或程序，等於晚兩分鐘到；標籤上轉的時候寫 ORB。");

    private static TipText ApproachRoute(string cs) => new(Tip.ApproachRoute, cs, "照公告路線進場",
        $"{cs} 照程序飛的時候拿到進場許可，接著飛程序後面那段較淡的線：轉四邊、對準 localizer，照線上的高度自己下降，不用再給航向和高度。" +
        "不擠的時候可以讓它少飛一段：叫它直飛線上後面的點（例如四邊的 BALDA、BREVA 或五邊的 FINOR）。已經在引導（給了航向）的飛機，許可進場不會回到線上。");

    private static TipText ChartDescent(string cs, double toFt) => new(Tip.ChartDescent, cs, "照進場圖下降",
        $"{cs} 對準 localizer 時還在下滑道上方，照進場圖自己降到 {toFt:F0} 呎、從上方接下滑道；你先前給的高度不再適用。" +
        "太高還是接不到，所以遠一點就要先叫它下降。在下滑道下方的則維持高度，等下滑道下來。");

    private static TipText DirectRequest(string cs, string fix) => new(Tip.DirectRequest, cs, $"要求直飛 {fix}",
        $"{cs} 在三邊上，想直飛四邊的 {fix}、少飛一段。不擠就批准：右鍵點它，選「直飛航點」再選 {fix}，接著許可 ILS 進場，它從 {fix} 照路線下降、對準跑道，約早兩分鐘落地。" +
        "後面有飛機擋著就不用理它，它繼續照程序飛，不會再問。");

    private static TipText Chatter(string cs, bool request) => new(Tip.Chatter, cs, request ? "飛行員的要求" : "飛行員在等你回",
        (request
            ? $"{cs} 在要求一件事。可以就給它要的指令（例如要下降就給高度），那就是批准；不行就點它、什麼都不選直接點中心飛機，就是回「不行」。"
            : $"{cs} 在跟你報告或問你事情。點它、什麼都不選直接點中心飛機就是回應：報告回 roger，問題會照實回答。") +
        "不回也不扣分，它等兩分鐘就不等了，只是頻率上少了一句該有的回話。等待點上的離場機從右鍵選單「回應飛行員」回。");

    private static TipText WeatherGoAround(string cs, string detail) => new(Tip.WeatherGoAround, cs, "天氣重飛",
        $"{cs} {(detail == "windshear" ? "在短五邊遇到風切" : "到決斷高度還看不到跑道")}，重飛了。這是天氣，不是你的錯，不扣分。" +
        "它會爬升重來，再把它引導回五邊排進去。");

    private static TipText GoAround(string cs, string detail) => new(Tip.GoAround, cs, "重飛：−15",
        $"{cs} 重飛了。{TutorialRun.GoAroundReason(detail)}" +
        "它沿跑道航向爬升；前面有剛起飛的飛機時，馬上把其中一架轉開：兩分鐘內拉開到 3 海浬或高度差 1000 呎就不算失隔，之後再擠在一起就算。" +
        "再把它引導回五邊排進去。");
}
