using System;
using System.Collections.Generic;
using System.Linq;
using AtcSim.Sim;
using Godot;

namespace AtcSim.Game;

/// <summary>
/// 右側的離場進度條：等待點的排隊順序、跑道上的飛機、跑道是否淨空、上一架起飛是誰、多久前，
/// 最下面是滑行中、還沒到等待點的飛機（淡色，不能點）。
/// 地面上的離場飛機不在雷達上，所有跑道指令都從這裡下（點進度條開右鍵選單）。
/// 原本在左側；2026-12-03 和到場對調（使用者比較常看左邊，到場要盯得比較緊）。
/// </summary>
public partial class StripBay : Node2D
{
    public const float Width = 280;
    private const float Right = 16;
    private const float StripHeight = 46;
    private const float Gap = 6;

    private static readonly Color Text = new("c4d4e4");
    private static readonly Color Dim = new("6f86a0");
    private static readonly Color StripBg = new(0.05f, 0.09f, 0.14f, 0.9f);
    private static readonly Color NoticeBg = new(0.05f, 0.09f, 0.14f, 0.45f);
    private static readonly Color HoverBg = new(0.1f, 0.18f, 0.27f, 0.95f);
    private static readonly Color Waiting = new("6f86a0");
    private static readonly Color OnRunway = new("f0c060");
    private static readonly Color Rolling = new("8fe39a");
    private static readonly Color Busy = new("ff7a6b");

    private readonly Font _sans = Fonts.Sans;
    private readonly Font _mono = Fonts.Mono;
    private readonly Dictionary<string, Rect2> _hitAreas = new();

    /// <summary>這架飛機的進度條在畫面上的範圍，不在進度條架上為 null。</summary>
    public Rect2? StripRectOf(string callsign) => _hitAreas.TryGetValue(callsign, out var r) ? r : null;
    private Vector2 _mouse = new(-1, -1);
    private (string Callsign, string Type, char Wake, double AtSeconds)? _lastTakeoff;

    public World World { get; init; } = null!;

    public TutorialRun? Tutorial { get; init; }

    private PanelDrag? _drag;

    /// <summary>按住標題列可以把整架拖走（<see cref="PanelDrag"/>）。</summary>
    private PanelDrag Drag => _drag ??= new PanelDrag("departures") { Enabled = Tutorial is null };

    /// <summary>點到進度條：呼號、按鍵、點擊位置。</summary>
    public event Action<string, MouseButton, Vector2>? StripClicked;

    public override void _Process(double delta)
    {
        foreach (var a in World.Aircraft.Where(a => a is { IsDeparture: true, Phase: FlightPhase.TakeoffRoll, TakeoffCleared: true }))
        {
            if (_lastTakeoff?.Callsign != a.Callsign)
            {
                _lastTakeoff = (a.Callsign, a.Type.Icao, a.Type.Wake.ToString()[0], World.TimeSeconds);
            }
        }
    }

    public override void _Input(InputEvent @event)
    {
        if (Drag.Track(@event))
        {
            GetViewport().SetInputAsHandled();
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (Drag.Press(@event))
        {
            GetViewport().SetInputAsHandled();
            return;
        }

        if (@event is InputEventMouseMotion motion)
        {
            _mouse = motion.Position;
            return;
        }

        if (@event is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left or MouseButton.Right } click
            && _hitAreas.FirstOrDefault(kv => kv.Value.HasPoint(click.Position)).Key is { } callsign)
        {
            GetViewport().SetInputAsHandled();
            StripClicked?.Invoke(callsign, click.ButtonIndex, click.Position);
        }
    }

    public override void _Draw()
    {
        _hitAreas.Clear();
        var runway = World.Airport?.DepartureRunways.FirstOrDefault() ?? World.ActiveRunway;
        if (runway is null)
        {
            return;
        }

        Vector2 size = GetViewportRect().Size;
        Vector2 offset = Drag.Begin(new Rect2(size.X - Right - Width, Hud.BarHeight + 8, Width, 28), size);
        float left = size.X - Right - Width + offset.X;
        // 下緣：教學時讓出教學提示框，開著高度輔助時讓出右下角的下滑道剖面（預設位置時；拖走後跟著移，但不超出畫面）。
        float bottom = Tutorial is not null ? TutorialOverlay.Top - 8
            : Math.Min((AssistSettings.AltitudeAssist ? size.Y - ProfileView.Height - ProfileView.Margin * 2 : size.Y - 16) + offset.Y, size.Y - 8);

        float y = Hud.BarHeight + 28 + offset.Y;
        DrawString(_sans, new Vector2(left, y), $"離場　跑道 {runway.Id}", fontSize: 16, modulate: Colors.White);
        Drag.DrawGrip(this);
        y += 24;

        var occupant = World.Aircraft.FirstOrDefault(a => a.OnRunway?.Id == runway.Id);
        string runwayText = occupant is null ? "跑道淨空" : $"跑道占用：{occupant.Callsign} {PhaseText(occupant)}";
        DrawString(_sans, new Vector2(left, y), runwayText, fontSize: 14, modulate: occupant is null ? Rolling : Busy);
        y += 20;

        if (_lastTakeoff is var (cs, type, wake, at))
        {
            var ago = TimeSpan.FromSeconds(World.TimeSeconds - at);
            DrawString(_sans, new Vector2(left, y), $"上一架起飛：{cs} {type} {wake}　{(int)ago.TotalMinutes}:{ago.Seconds:00} 前",
                fontSize: 14, modulate: Dim);
            y += 20;
        }

        // 起飛尾流的碼錶：Heavy 開始滑跑後兩分鐘內，Medium / Light 不能開始滑跑。
        if (World.DepartureWakeWaitSec(runway) > 0)
        {
            var wait = TimeSpan.FromSeconds(Math.Ceiling(World.DepartureWakeWaitSec(runway)));
            DrawString(_sans, new Vector2(left, y), $"Heavy 尾流：M / L 還要等 {(int)wait.TotalMinutes}:{wait.Seconds:00}",
                fontSize: 16, modulate: OnRunway);
            y += 22;
        }

        y += 8;
        // 跑道上的排最前面，等待點的照排隊順序。
        var strips = World.Aircraft
            .Where(a => a.IsDeparture && a.Phase != FlightPhase.Airborne)
            .OrderBy(a => a.Phase == FlightPhase.Holding)
            .ToList();
        var taxiing = World.TaxiingDepartures;
        if (strips.Count == 0 && taxiing.Count == 0)
        {
            DrawString(_sans, new Vector2(left, y + 18), "沒有等待離場的飛機", fontSize: 14, modulate: Dim);
        }

        int total = strips.Count + taxiing.Count;
        int shown = 0;
        bool Fits() => y + StripHeight <= bottom - (shown + 1 < total ? 22 : 0);
        foreach (var a in strips)
        {
            if (!Fits())
            {
                break;
            }

            DrawStrip(a, new Rect2(left, y, Width, StripHeight));
            y += StripHeight + Gap;
            shown++;
        }

        foreach (var e in taxiing)
        {
            if (shown < strips.Count || !Fits())
            {
                break;
            }

            DrawTaxiing(e, new Rect2(left, y, Width, StripHeight));
            y += StripHeight + Gap;
            shown++;
        }

        if (shown < total)
        {
            DrawString(_sans, new Vector2(left, y + 14), $"還有 {total - shown} 架", fontSize: 14, modulate: Dim);
        }
    }

    /// <summary>滑行中的預告條：還沒到等待點、還沒在頻道上。</summary>
    private void DrawTaxiing(ExpectedDeparture e, Rect2 rect)
    {
        DrawRect(rect, NoticeBg);
        DrawRect(rect, Dim with { A = 0.5f }, filled: false, width: 1);

        float x = rect.Position.X + 14;
        float line1 = rect.Position.Y + 19;
        float line2 = rect.Position.Y + 38;
        DrawString(_mono, new Vector2(x, line1), e.Callsign, fontSize: 15, modulate: Dim);
        DrawString(_mono, new Vector2(x + 88, line1), $"{e.Type.Icao} {e.Type.Wake.ToString()[0]}", fontSize: 13, modulate: Dim);
        DrawString(_mono, new Vector2(x + 160, line1), e.Sid, fontSize: 13, modulate: Dim);

        var t = TimeSpan.FromSeconds(Math.Max(0, Math.Ceiling(e.DueSec - World.TimeSeconds)));
        DrawString(_sans, new Vector2(x, line2), $"滑行中，約 {(int)t.TotalMinutes}:{t.Seconds:00} 後到等待點", fontSize: 13, modulate: Dim);
    }

    private void DrawStrip(Aircraft a, Rect2 rect)
    {
        _hitAreas[a.Callsign] = rect;
        DrawRect(rect, rect.HasPoint(_mouse) ? HoverBg : StripBg);
        Color status = a.Phase switch
        {
            FlightPhase.Holding => Waiting,
            FlightPhase.TakeoffRoll when a.TakeoffCleared => Rolling,
            _ => OnRunway,
        };
        DrawRect(new Rect2(rect.Position, new Vector2(5, rect.Size.Y)), status);
        if (Tutorial?.Current?.Focus == a.Callsign)
        {
            DrawRect(rect.Grow(3), TutorialOverlay.Accent with { A = 0.5f + 0.5f * TutorialOverlay.Pulse }, filled: false, width: 2.5f);
        }

        float x = rect.Position.X + 14;
        float line1 = rect.Position.Y + 19;
        float line2 = rect.Position.Y + 38;
        DrawString(_mono, new Vector2(x, line1), a.Callsign, fontSize: 15, modulate: Colors.White);
        DrawString(_mono, new Vector2(x + 88, line1), $"{a.Type.Icao} {a.Type.Wake.ToString()[0]}", fontSize: 13, modulate: Text);
        DrawString(_mono, new Vector2(x + 160, line1), a.Procedure ?? "", fontSize: 13, modulate: Text);

        // 報告、詢問了還沒回（等待點上的離場機只能從右鍵選單「回應飛行員」回）。
        DrawString(_sans, new Vector2(x, line2), PhaseText(a) + (a.Pilot.UnansweredCall is not null ? " 待回" : ""), fontSize: 13, modulate: status);
        if (a.Pilot.Ground is { } ground)
        {
            ClearanceText.Draw(this, _sans, 13, World.TimeSeconds, new Vector2(x + 140, line2), ground,
                g => g == GroundClearance.LineUpBehind ? $"等 {a.Pilot.LineUpTraffic} 落地後進跑道" : GroundText(g), Text);
        }
    }

    private static string GroundText(GroundClearance g) => g switch
    {
        GroundClearance.LineUpAndWait => "進跑道等待",
        GroundClearance.Takeoff => "許可起飛",
        _ => "取消起飛",
    };

    private static string PhaseText(Aircraft a) => a.Phase switch
    {
        FlightPhase.Holding => "等待點",
        FlightPhase.LiningUp => "進跑道中",
        FlightPhase.LinedUp => "跑道上等待",
        FlightPhase.TakeoffRoll => a.TakeoffCleared ? $"起飛滑跑 {a.IasKt:0}kt" : $"中止起飛 {a.IasKt:0}kt",
        FlightPhase.Rollout => "落地滑跑",
        _ => "起飛爬升",
    };
}
