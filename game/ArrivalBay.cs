using System;
using System.Collections.Generic;
using System.Linq;
using AtcSim.Sim;
using Godot;

namespace AtcSim.Game;

/// <summary>
/// 左側的到場進度條（2026-12-03 從右側搬過來，使用者比較常看左邊）：最上面是下一架落地的（順序見 <see cref="World.ArrivalOrder"/>），
/// 最下面是還沒進來、預告要來的飛機（淡色，像真實系統提早印出的進度條）。
/// 點進度條等於點雷達上那架飛機；滑鼠停在進度條上，雷達上那架會亮起來，反過來也一樣。
/// 順序和距離跟著雷達掃描（每 4 秒）更新，不會在游標底下跳來跳去。
/// 左鍵按住進度條上下拖可以改落地順序（<see cref="World.SetArrivalSequence"/>），之後就照玩家排的，標題列的「恢復自動排序」改回來。
/// 所以左鍵點進度條是在放開時才算（沒拖動），右鍵照舊按下就開選單。
/// </summary>
public partial class ArrivalBay : Node2D
{
    public const float Width = 280;
    private const float Left = 16;
    private const float StripHeight = 46;
    private const float Gap = 6;
    private const double SweepSeconds = 4.0;

    private static readonly Color Text = new("c4d4e4");
    private static readonly Color Dim = new("6f86a0");
    private static readonly Color StripBg = new(0.05f, 0.09f, 0.14f, 0.9f);
    private static readonly Color NoticeBg = new(0.05f, 0.09f, 0.14f, 0.45f);
    private static readonly Color HoverBg = new(0.1f, 0.18f, 0.27f, 0.95f);
    private static readonly Color Highlight = new("8fd0ff");
    private static readonly Color Unestablished = new("6f86a0");
    private static readonly Color LateWarning = new("ffd84d");
    private static readonly Color LateAlert = new("ff5a5a");

    /// <summary>這個距離內，距離改成一位小數、每幀更新（短五邊上每秒都算數）。</summary>
    private const double LiveDistanceNm = 4;

    private readonly Font _sans = Fonts.Sans;
    private readonly Font _mono = Fonts.Mono;
    private readonly Dictionary<string, Rect2> _hitAreas = new();
    private readonly Dictionary<string, double> _distanceNm = new();
    private List<string> _order = new();
    private long _lastSweep = -1;
    private Rect2 _area;
    private Vector2 _mouse = new(-1, -1);
    private PanelDrag? _drag;

    /// <summary>游標離按下處超過這個距離才算拖曳；沒超過，放開就是點擊。</summary>
    private const float ReorderThresholdPx = 6;

    private (string Callsign, Vector2 From)? _press;
    private bool _reordering;
    private readonly List<(string Callsign, Rect2 Rect)> _drawn = new();
    private UiButton? _autoButton;

    public World World { get; init; } = null!;
    public TutorialRun? Tutorial { get; init; }

    /// <summary>按住標題列可以把整架拖走（<see cref="PanelDrag"/>）。</summary>
    private PanelDrag Drag => _drag ??= new PanelDrag("arrivals") { Enabled = Tutorial is null };

    /// <summary>雷達：滑鼠停在雷達上哪架飛機，這裡就把它的進度條亮起來。</summary>
    public RadarScope? Radar { get; set; }

    /// <summary>點到進度條：呼號、按鍵、點擊位置。預告條不能點（飛機還沒在頻道上）。</summary>
    public event Action<string, MouseButton, Vector2>? StripClicked;

    /// <summary>滑鼠停在哪架飛機的進度條上，沒有為 null。</summary>
    public string? Hovered { get; private set; }

    /// <summary>這一點在進度條架上（雷達不要把它當成指到底下的飛機）。</summary>
    public bool Covers(Vector2 point) => _area.HasPoint(point);

    public override void _Process(double delta)
    {
        long sweep = (long)Math.Floor(World.TimeSeconds / SweepSeconds);
        var arrivals = World.ArrivalOrder();
        if (sweep != _lastSweep)
        {
            _lastSweep = sweep;
            _order = arrivals.Select(a => a.Callsign).ToList();
            _distanceNm.Clear();
            if (World.ActiveRunway is { } rwy)
            {
                foreach (var a in arrivals)
                {
                    _distanceNm[a.Callsign] = Vec2.Distance(a.Position, rwy.Threshold);
                }
            }
        }
        else
        {
            // 掃描之間：落地離開的拿掉，新進來的接在最後（剛進來的一定最遠）。
            var alive = arrivals.Select(a => a.Callsign).ToHashSet();
            _order.RemoveAll(c => !alive.Contains(c));
            foreach (var a in arrivals.Where(a => !_order.Contains(a.Callsign)))
            {
                _order.Add(a.Callsign);
                if (World.ActiveRunway is { } rwy)
                {
                    _distanceNm[a.Callsign] = Vec2.Distance(a.Position, rwy.Threshold);
                }
            }
        }

        Hovered = _hitAreas.FirstOrDefault(kv => kv.Value.HasPoint(_mouse)).Key;
        QueueRedraw();
    }

    // 用 _Input：游標停在哪裡，不管別的節點有沒有處理這個移動事件。
    public override void _Input(InputEvent @event)
    {
        if (@event is InputEventMouseMotion motion)
        {
            _mouse = motion.Position;
        }

        if (Drag.Track(@event))
        {
            GetViewport().SetInputAsHandled();
        }

        if (_press is not { } press)
        {
            return;
        }

        if (@event is InputEventMouseMotion move)
        {
            _reordering |= move.Position.DistanceTo(press.From) > ReorderThresholdPx;
            GetViewport().SetInputAsHandled(); // 不讓雷達拿去平移
        }
        else if (@event is InputEventMouseButton { Pressed: false, ButtonIndex: MouseButton.Left } release)
        {
            GetViewport().SetInputAsHandled();
            _press = null;
            if (_reordering)
            {
                _reordering = false;
                MoveTo(press.Callsign, InsertIndex(press.Callsign, release.Position.Y));
            }
            else
            {
                StripClicked?.Invoke(press.Callsign, MouseButton.Left, press.From);
            }
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (World.ArrivalSequenceIsManual && _autoButton is { } auto
            && @event is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } autoClick && auto.Rect.HasPoint(autoClick.Position))
        {
            GetViewport().SetInputAsHandled();
            World.SetArrivalSequence(null);
            _lastSweep = -1; // 馬上照自動排序重排，不等下一次掃描
        }
        else if (Drag.Press(@event))
        {
            GetViewport().SetInputAsHandled();
        }
        else if (@event is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left or MouseButton.Right } click
            && _hitAreas.FirstOrDefault(kv => kv.Value.HasPoint(click.Position)).Key is { } callsign)
        {
            GetViewport().SetInputAsHandled();
            if (click.ButtonIndex == MouseButton.Left)
            {
                _press = (callsign, click.Position);
            }
            else
            {
                StripClicked?.Invoke(callsign, click.ButtonIndex, click.Position);
            }
        }
    }

    /// <summary>拖著的進度條放在這個高度，會插到第幾個（不算它自己，只看畫出來的進度條）。</summary>
    private int InsertIndex(string dragged, float y) =>
        _drawn.Count(d => d.Callsign != dragged && d.Rect.GetCenter().Y < y);

    /// <summary>把一架移到第 index 個，畫面上的順序就是玩家的進場計畫，交給模擬（五邊間隔標記也照這個）。</summary>
    private void MoveTo(string callsign, int index)
    {
        if (!_order.Remove(callsign))
        {
            return; // 拖的時候它已經落地離開
        }

        _order.Insert(Math.Min(index, _order.Count), callsign);
        World.SetArrivalSequence(_order);
    }

    public override void _Draw()
    {
        _hitAreas.Clear();
        if (World.ActiveRunway is not { } runway)
        {
            _area = default;
            return;
        }

        Vector2 size = GetViewportRect().Size;
        Vector2 offset = Drag.Begin(new Rect2(Left, Hud.BarHeight + 8, Width, 28), size);
        float left = Left + offset.X;
        float top = Hud.BarHeight + offset.Y;
        // 下緣：預設位置時讓出左下角的無線電字幕；拖走後跟著移，但不超出畫面。
        float bottom = Math.Min(size.Y - RadioSubtitles.Height + offset.Y, size.Y - 8);

        float y = top + 28;
        DrawString(_sans, new Vector2(left, y), $"到場　跑道 {runway.Id}", fontSize: 16, modulate: Colors.White);
        Drag.DrawGrip(this);
        _autoButton = World.ArrivalSequenceIsManual ? new UiButton(new Rect2(left + 140, top + 10, 108, 24), "恢復自動排序") : null;
        _autoButton?.Draw(this, _sans, 13);
        y += 12;

        var aircraft = _order.Select(c => World.Aircraft.FirstOrDefault(a => a.Callsign == c)).OfType<Aircraft>().ToList();
        var notices = World.ExpectedArrivals;
        if (aircraft.Count == 0 && notices.Count == 0)
        {
            DrawString(_sans, new Vector2(left, y + 24), "沒有到場飛機", fontSize: 14, modulate: Dim);
        }

        int total = aircraft.Count + notices.Count;
        int shown = 0;
        _drawn.Clear();
        bool Fits() => y + StripHeight <= bottom - (shown + 1 < total ? 22 : 0);
        foreach (var a in aircraft)
        {
            if (!Fits())
            {
                break;
            }

            DrawStrip(a, new Rect2(left, y, Width, StripHeight));
            _drawn.Add((a.Callsign, new Rect2(left, y, Width, StripHeight)));
            y += StripHeight + Gap;
            shown++;
        }

        DrawReorder();

        foreach (var e in notices)
        {
            if (shown < aircraft.Count || !Fits())
            {
                break;
            }

            DrawNotice(e, new Rect2(left, y, Width, StripHeight));
            y += StripHeight + Gap;
            shown++;
        }

        if (shown < total)
        {
            DrawString(_sans, new Vector2(left, y + 14), $"還有 {total - shown} 架", fontSize: 14, modulate: Dim);
            y += 22;
        }

        _area = new Rect2(left, top, Width, y - top);
    }

    /// <summary>拖曳中：被拖的那張框起來，要插進去的位置畫一條亮線。</summary>
    private void DrawReorder()
    {
        if (!_reordering || _press is not { } press)
        {
            return;
        }

        int from = _drawn.FindIndex(d => d.Callsign == press.Callsign);
        if (from < 0)
        {
            return;
        }

        DrawRect(_drawn[from].Rect.Grow(2), Highlight, filled: false, width: 2);
        var others = _drawn.Where(d => d.Callsign != press.Callsign).ToList();
        int index = InsertIndex(press.Callsign, _mouse.Y);
        float lineY = index < others.Count ? others[index].Rect.Position.Y - Gap / 2 : (others.Count > 0 ? others[^1].Rect.End.Y : _drawn[from].Rect.End.Y) + Gap / 2;
        float x = _drawn[from].Rect.Position.X;
        DrawLine(new Vector2(x - 6, lineY), new Vector2(x + Width + 6, lineY), Highlight, 3);
    }

    private void DrawStrip(Aircraft a, Rect2 rect)
    {
        _hitAreas[a.Callsign] = rect;
        bool lit = Hovered == a.Callsign || Radar?.Hovered == a.Callsign;
        DrawRect(rect, lit ? HoverBg : StripBg);
        if (lit)
        {
            DrawRect(rect, Highlight, filled: false, width: 1.5f);
        }

        // 左邊色條只表示對準到哪一步：灰 = 還沒截獲，金 = 對準 localizer，綠 = 上了下滑道。
        // 落地許可看第二行的 LAND，不搶色條：先給落地許可的飛機一樣看得出還沒對準。
        Color status = a.GlideslopeCaptured ? ClearanceText.GlideslopeColor
            : a.LocalizerCaptured ? ClearanceText.LocalizerColor : Unestablished;
        DrawRect(new Rect2(rect.Position, new Vector2(5, rect.Size.Y)), status);

        float x = rect.Position.X + 14;
        float line1 = rect.Position.Y + 19;
        float line2 = rect.Position.Y + 38;
        DrawString(_mono, new Vector2(x, line1), a.Callsign, fontSize: 15, modulate: Colors.White);
        DrawString(_mono, new Vector2(x + 88, line1), $"{a.Type.Icao} {a.Type.Wake.ToString()[0]}", fontSize: 13, modulate: Text);
        // 緊急機、喊過 MINIMUM FUEL 的：程序的位置換成 7700 或 FUEL。管制員這時要知道的是這個，不是程序。
        if (EmergencyBadge.DrawFor(this, _mono, 13, new Vector2(x + 160, line1), a) == 0)
        {
            DrawString(_mono, new Vector2(x + 160, line1), a.Procedure ?? "", fontSize: 13, modulate: Text);
        }

        // 短五邊：距離即時、一位小數；還沒拿到落地許可（說了還沒複誦也算沒拿到），2 海浬內變黃、1 海浬內變紅。
        // 決斷點在 0.6 海浬，講加複誦要幾秒，紅色就是快來不及了。
        var pilot = a.Pilot;
        double? live = a.OnRunway is null && World.ActiveRunway is { } rwy
            && Vec2.Distance(a.Position, rwy.Threshold) is var d && d < LiveDistanceNm ? d : null;
        string where = a.OnRunway is not null ? "落地滑跑"
            : live is { } liveNm ? $"{liveNm:0.0}nm"
            : _distanceNm.TryGetValue(a.Callsign, out double nm) ? $"{nm:0}nm" : "";
        bool cleared = pilot.Landing is { Commanded.Cleared: true, Phase: ClearancePhase.ReadBack or ClearancePhase.Executing };
        Color whereColor = live is { } close && a.ApproachRunway is not null && !cleared
            ? close < 1 ? LateAlert : close < 2 ? LateWarning : status
            : status;
        float fx = x + DrawStringWidth(new Vector2(x, line2), where, _sans, whereColor) + 12;
        if (pilot.CheckInUnanswered)
        {
            // 報到了還沒回：飛行員過一陣子會再叫，又占一次頻率。點進度條、點中心飛機就是回 radar contact。
            fx += DrawStringWidth(new Vector2(fx, line2), "報到待回", _sans, LateWarning) + 12;
        }
        else if (pilot.UnansweredCall is { } call)
        {
            // 報告、詢問、要求了還沒回：不回也沒關係，飛行員等一陣子就不等了。
            fx += DrawStringWidth(new Vector2(fx, line2), call.ApprovedBy is not null ? "要求待回" : "待回", _sans, Text) + 12;
        }

        void Field<T>(Clearance<T>? c, Func<T, string> format)
            where T : notnull
        {
            if (c is not null && ClearanceText.Draw(this, _mono, 13, World.TimeSeconds, new Vector2(fx, line2), c, format, Text) is var w and > 0)
            {
                fx += w + 8;
            }
        }

        Field(pilot.Lateral, RadarScope.LateralText);
        Field(pilot.Speed, ClearanceText.Speed);
        if (pilot.Approach is { } app && ClearanceText.DrawApproach(this, _mono, 13, World.TimeSeconds, new Vector2(fx, line2), app, a, Text) is var aw and > 0)
        {
            fx += aw + 8;
        }

        Field(pilot.Landing, l => l.Cleared ? "LAND" : "CONT");
    }

    /// <summary>預告條：還沒進來的飛機。過了預計時間還沒進來 = 入口附近有飛機，正在等。</summary>
    private void DrawNotice(ExpectedArrival e, Rect2 rect)
    {
        DrawRect(rect, NoticeBg);
        DrawRect(rect, Dim with { A = 0.5f }, filled: false, width: 1);

        float x = rect.Position.X + 14;
        float line1 = rect.Position.Y + 19;
        float line2 = rect.Position.Y + 38;
        DrawString(_mono, new Vector2(x, line1), e.Callsign, fontSize: 15, modulate: Dim);
        DrawString(_mono, new Vector2(x + 88, line1), $"{e.Type.Icao} {e.Type.Wake.ToString()[0]}", fontSize: 13, modulate: Dim);
        DrawString(_mono, new Vector2(x + 160, line1), e.Star, fontSize: 13, modulate: Dim);

        double left = e.DueSec - World.TimeSeconds;
        var t = TimeSpan.FromSeconds(Math.Max(0, Math.Ceiling(left)));
        string text = left > 0 ? $"約 {(int)t.TotalMinutes}:{t.Seconds:00} 後從 {e.EntryFix} 進入" : $"{e.EntryFix} 附近有飛機，等待進入";
        DrawString(_sans, new Vector2(x, line2), text, fontSize: 13, modulate: Dim);
    }

    private float DrawStringWidth(Vector2 at, string text, Font font, Color color)
    {
        DrawString(font, at, text, fontSize: 13, modulate: color);
        return font.GetStringSize(text, HorizontalAlignment.Left, -1, 13).X;
    }
}
