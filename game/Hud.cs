using System;
using System.Collections.Generic;
using System.Linq;
using AtcSim.Sim;
using Godot;

namespace AtcSim.Game;

/// <summary>
/// 上方資訊列：時間、暫停與倍速、說明、分數與統計；右側列出最近的得分事件。
/// 得分事件是遊戲回饋，不是管制輔助：它只說發生了什麼，不提示該怎麼做。
/// </summary>
public partial class Hud : Node2D
{
    public const float BarHeight = 62;

    /// <summary>第二列（頻率、天氣）的文字基線。第一列放按鈕、計分，視窗窄時兩者會疊在一起，所以分兩列。</summary>
    private const float InfoBaseline = 52;
    private const double FeedSeconds = 12;

    private static readonly Color BarColor = new(0.02f, 0.04f, 0.07f, 0.9f);
    private static readonly Color Text = new("9fb4c9");
    private static readonly Color Good = new("8fe39a");
    private static readonly Color Bad = new("ff7a6b");
    private static readonly Color Dim = new("6f86a0");
    private static readonly Color PilotVoice = new("c4f0c9");

    private readonly Font _font = Fonts.Sans;
    private readonly Font _mono = Fonts.Mono;
    private readonly List<(UiButton Button, Action OnClick)> _buttons = new();
    private bool _help;
    private double _scaleBeforeHelp;

    public World World { get; init; } = null!;
    public GameClock Clock { get; init; } = null!;

    /// <summary>結束這一局，回到開始畫面。</summary>
    public Action? OnQuit { get; init; }

    /// <summary>打開設定頁（蓋在遊戲上，開著時暫停）。</summary>
    public Action? OnSettings { get; init; }

    /// <summary>存檔；null 表示這一局不能存（教學、除錯參數開的局）。</summary>
    public Action? OnSave { get; init; }

    private (string Text, ulong ShownAtMs, ulong ForMs)? _notice;

    /// <summary>在按鈕列旁邊顯示一句話一段時間（真實時間），例如「已存檔」。</summary>
    public void Notice(string text, double seconds = 4) => _notice = (text, Time.GetTicksMsec(), (ulong)(seconds * 1000));

    public override void _Process(double delta) => QueueRedraw();

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left or MouseButton.Right } click)
        {
            return;
        }

        if (_help)
        {
            _help = false; // 說明視窗開著時，點哪裡都是關閉，並恢復原本的倍速
            Clock.Scale = _scaleBeforeHelp;
            GetViewport().SetInputAsHandled();
            return;
        }

        if (click.Position.Y > BarHeight)
        {
            return;
        }

        if (click.ButtonIndex == MouseButton.Left && _buttons.FirstOrDefault(b => b.Button.Rect.HasPoint(click.Position)) is { OnClick: { } act })
        {
            act();
        }

        GetViewport().SetInputAsHandled();
    }

    public override void _Draw()
    {
        Vector2 size = GetViewportRect().Size;
        DrawRect(new Rect2(0, 0, size.X, BarHeight), BarColor);

        string name = World.Airport is { } a ? $"{a.Icao} {a.Name}" : "";
        var t = TimeSpan.FromSeconds(World.TimeSeconds);
        DrawString(_mono, new Vector2(16, 26), $"{name}   {(int)t.TotalHours:0}:{t.Minutes:00}:{t.Seconds:00}", fontSize: 15, modulate: Text);

        _buttons.Clear();
        float x = 300;
        AddButton(ref x, Clock.Scale == 0 ? "繼續" : "暫停", Clock.Scale == 0, () => Clock.Scale = Clock.Scale == 0 ? 1 : 0, 64);
        foreach (double speed in GameClock.Speeds)
        {
            AddButton(ref x, $"{speed:0}×", Clock.Scale == speed, () => Clock.Scale = speed, 44);
        }

        x += 12;
        AddButton(ref x, "說明", _help, OpenHelp, 64);
        AddButton(ref x, "高度輔助", AssistSettings.AltitudeAssist, () => AssistSettings.AltitudeAssist = !AssistSettings.AltitudeAssist, 88);
        AddButton(ref x, "高度圈", AssistSettings.AltitudeRings, () => AssistSettings.AltitudeRings = !AssistSettings.AltitudeRings, 72);
        AddButton(ref x, "截獲區", AssistSettings.LocalizerSector, () => AssistSettings.LocalizerSector = !AssistSettings.LocalizerSector, 72);
        AddButton(ref x, "間隔標記", AssistSettings.SpacingAids, () => AssistSettings.SpacingAids = !AssistSettings.SpacingAids, 88);
        AddButton(ref x, "語音", AssistSettings.RadioVoice, () => AssistSettings.RadioVoice = !AssistSettings.RadioVoice, 56);
        if (OnSettings is { } settings)
        {
            AddButton(ref x, "設定", false, settings, 64);
        }

        if (OnSave is { } save)
        {
            AddButton(ref x, "存檔", false, save, 64);
        }

        if (OnQuit is { } quit)
        {
            AddButton(ref x, "結束", false, () => CallDeferred(MethodName.Quit), 64);
        }
        foreach (var (button, _) in _buttons)
        {
            button.Draw(this, _font, 15);
        }

        if (Clock.Scale == 0 && !_help)
        {
            DrawString(_font, new Vector2(x + 16, 26), "暫停中", fontSize: 15, modulate: Bad);
        }

        // 第二列、按鈕底下：第一列右邊是計分，放不下。
        if (_notice is var (notice, shownAt, forMs) && Time.GetTicksMsec() - shownAt < forMs)
        {
            DrawString(_font, new Vector2(300, InfoBaseline), notice, fontSize: 15, modulate: Colors.White);
        }

        DrawFrequency(16);
        DrawWeather(size);

        DrawStats(size);
        DrawFeed(size);
        if (_help)
        {
            DrawHelp(size);
        }
    }

    /// <summary>
    /// 頻率：現在誰在講、有幾句指令排隊等著講。頻率一次只能一個人講，
    /// 按了送出不會馬上講出去，看這裡知道為什麼還沒動。
    /// </summary>
    private void DrawFrequency(float x)
    {
        var on = World.OnFrequency;
        // 管制員講完、飛行員還沒開口的那一兩秒，頻率是留給它的，不是空的。
        string? awaiting = on is null ? World.AwaitingReadback : null;
        string who = on is not null ? on.Speaker == Speaker.Controller ? $"你 → {on.Callsign}" : on.Callsign
            : awaiting is not null ? $"等 {awaiting} 複誦" : "空";
        Color color = on is not null ? on.Speaker == Speaker.Controller ? ClearanceText.QueuedColor : PilotVoice
            : awaiting is not null ? PilotVoice with { A = 0.6f } : Dim;
        DrawString(_font, new Vector2(x, InfoBaseline), "頻率", fontSize: 15, modulate: Dim);
        DrawString(_mono, new Vector2(x + 40, InfoBaseline), who, fontSize: 15, modulate: color);

        var waiting = World.WaitingToTransmit.Where(c => World.Aircraft.Any(a => a.Callsign == c && a.Pilot.HasQueued)).ToList();
        if (waiting.Count > 0)
        {
            float wx = x + 40 + _mono.GetStringSize(who, HorizontalAlignment.Left, -1, 15).X + 20;
            string count = $"排隊 {waiting.Count}";
            DrawString(_font, new Vector2(wx, InfoBaseline), count, fontSize: 15, modulate: ClearanceText.QueuedColor);
            DrawString(_mono, new Vector2(wx + _font.GetStringSize(count, HorizontalAlignment.Left, -1, 15).X + 10, InfoBaseline), string.Join(" ", waiting.Take(4)) + (waiting.Count > 4 ? " …" : ""),
                fontSize: 15, modulate: ClearanceText.QueuedColor with { A = 0.75f });
        }
    }

    /// <summary>天氣：塔台現在報的風、ATIS 的 QNH 和代號，第二列靠右。和無線電上講的是同一份。</summary>
    private void DrawWeather(Vector2 size)
    {
        if (World.Weather is not { } weather)
        {
            return;
        }

        var atis = weather.Atis(World.TimeSeconds);
        var wind = weather.WindNow(World.TimeSeconds);
        string text = $"{(wind.Calm ? wind.Display : $"風 {wind.Display}")}　QNH {atis.Qnh}　ATIS {atis.Letter}";
        float w = _font.GetStringSize(text, HorizontalAlignment.Left, -1, 15).X;
        DrawString(_font, new Vector2(size.X - 16 - w, InfoBaseline), text, fontSize: 15, modulate: Text);
    }

    private void Quit() => OnQuit?.Invoke();

    /// <summary>看說明時暫停，不然飛機會在你讀字的時候撞在一起。</summary>
    private void OpenHelp()
    {
        _help = true;
        _scaleBeforeHelp = Clock.Scale;
        Clock.Scale = 0;
    }

    private void AddButton(ref float x, string label, bool active, Action onClick, float width)
    {
        _buttons.Add((new UiButton(new Rect2(x, 6, width, 28), label, active), onClick));
        x += width + 6;
    }

    private void DrawStats(Vector2 size)
    {
        int Count(SimEventKind k) => World.Events.Count(e => e.Kind == k);
        string stats = $"落地 {Count(SimEventKind.Landed)}   離場 {Count(SimEventKind.Departed)}   重飛 {Count(SimEventKind.GoAround)}   " +
            $"失隔 {Count(SimEventKind.LossOfSeparation)}   尾流 {Count(SimEventKind.WakeViolation)}";
        string score = $"分數 {World.Score}";
        float scoreWidth = _font.GetStringSize(score, HorizontalAlignment.Left, -1, 17).X;
        float statsWidth = _font.GetStringSize(stats, HorizontalAlignment.Left, -1, 15).X;
        DrawString(_font, new Vector2(size.X - 16 - scoreWidth, 27), score, fontSize: 17, modulate: Colors.White);
        DrawString(_font, new Vector2(size.X - 40 - scoreWidth - statsWidth, 26), stats, fontSize: 15, modulate: Text);
    }

    private void DrawFeed(Vector2 size)
    {
        var recent = World.Events
            .Where(e => World.TimeSeconds - e.Tick * World.TickSeconds < FeedSeconds)
            .TakeLast(6)
            .ToList();
        float y = BarHeight + 24;
        foreach (var e in recent)
        {
            double age = World.TimeSeconds - e.Tick * World.TickSeconds;
            int points = Scoring.Points(e);
            // 不算分的事件不寫 0。緊急、油量用紅色引起注意；天氣重飛不是你的錯，用一般的顏色。
            string text = points == 0 ? Describe(e) : $"{(points > 0 ? "+" : "")}{points}  {Describe(e)}";
            Color color = points > 0 ? Good : points < 0 || e.Kind is SimEventKind.Emergency or SimEventKind.MinimumFuel ? Bad : Text;
            float w = _font.GetStringSize(text, HorizontalAlignment.Left, -1, 15).X;
            float alpha = (float)Math.Clamp((FeedSeconds - age) / 3, 0, 1);
            // 靠右，但在離場進度條架的左邊。
            DrawString(_font, new Vector2(size.X - 32 - StripBay.Width - w, y), text, fontSize: 15, modulate: color with { A = alpha });
            y += 22;
        }
    }

    public static string Describe(SimEvent e) => e.Kind switch
    {
        SimEventKind.Landed => $"{e.Callsign} 落地",
        SimEventKind.Departed => $"{e.Callsign} 已交給區管",
        SimEventKind.GoAround => $"{e.Callsign} 重飛：{GoAroundReason(e.Detail)}",
        SimEventKind.LossOfSeparation => $"失隔 {e.Callsign} / {e.Other}",
        SimEventKind.WakeViolation => $"尾流間隔不足 {e.Callsign} 跟 {e.Other}（需 {e.Detail}）",
        SimEventKind.LeftAirspace => $"{e.Callsign} 飛出管制範圍",
        SimEventKind.Emergency => $"{e.Callsign} 宣告緊急 7700：{EmergencyReasonText(e.Detail)}",
        SimEventKind.MinimumFuel => $"{e.Callsign} MINIMUM FUEL：再等就會宣告緊急",
        SimEventKind.EmergencyDelayed => $"{e.Other} 比緊急的 {e.Callsign} 先落地",
        _ => e.Kind.ToString(),
    };

    private static string EmergencyReasonText(string? detail) => detail switch
    {
        nameof(EmergencyReason.SmokeInCabin) => "客艙冒煙",
        nameof(EmergencyReason.Medical) => "機上急病",
        nameof(EmergencyReason.FuelLeak) => "疑似漏油",
        nameof(EmergencyReason.Fuel) => "油量不足",
        _ => detail ?? "",
    };

    private static string GoAroundReason(string? detail) => detail switch
    {
        null => "管制員指示",
        "no landing clearance" => "沒有落地許可",
        "runway occupied" => "跑道上有飛機",
        "unstable approach, too high" => "進場不穩定，太高",
        "unstable approach, too fast" => "進場不穩定，太快",
        "unstable approach, not established" => "進場不穩定，沒對準",
        "windshear" => "風切（天氣，不扣分）",
        "runway not in sight" => "看不到跑道（天氣，不扣分）",
        _ => detail,
    };

    private void DrawHelp(Vector2 size)
    {
        const float width = 900;
        float height = 120 + (HelpText.Controls.Length + HelpText.Legend.Length) * 26;
        var rect = new Rect2((size.X - width) / 2, (size.Y - height) / 2, width, height);
        DrawStyleBox(UiButton.Box(new Color(0.03f, 0.06f, 0.1f, 0.96f), new Color("3a536e"), 12), rect);
        float y = rect.Position.Y + 40;
        void Line(string s, Color c, int fontSize = 15)
        {
            DrawString(_font, new Vector2(rect.Position.X + 32, y), s, fontSize: fontSize, modulate: c);
            y += 26;
        }

        Line("操作", Colors.White, 17);
        foreach (string s in HelpText.Controls) Line(s, Text);
        y += 10;
        Line("圖例", Colors.White, 17);
        foreach (string s in HelpText.Legend) Line(s, Text);
        y += 4;
        Line("點任意處關閉", new Color("5f7690"), 13);
    }
}
