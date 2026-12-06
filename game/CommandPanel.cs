using System;
using System.Linq;
using AtcSim.Sim;
using Godot;

namespace AtcSim.Game;

/// <summary>
/// 左鍵點飛機打開的指令面板（= 按下通話鍵）。固定在畫面中央，版面仿照 PFD：
/// 左速度帶、中北朝上羅盤、右高度帶。點選只是「準備要說的話」（空心青色游標），
/// 點中心飛機才一次送出；點面板外取消。面板開著時模擬照常進行。
///
/// 羅盤記錄游標掃過的角度：游標先經過機頭方向，再沿圓環掃超過 180° 才點，就是指定反向大轉。
/// 沒經過機頭、或中途離開圓環，一律走最短方向，避免游標從任意位置進來時誤觸大轉。
/// 滾輪不在這裡處理，面板開著時仍可縮放地圖。
/// </summary>
public partial class CommandPanel : Node2D
{
    private const float CompassRadius = 190f;
    private const float SendRadius = 34f;
    private const float TapeOffset = CompassRadius + 120f;
    private const float TapeWidth = 92f;
    private const float TapeHalfHeight = CompassRadius + 20f;
    private const float HalfWidth = TapeOffset + TapeWidth / 2 + 24f;
    private const float HalfHeight = TapeHalfHeight + 56f;
    private const double ClosingSeconds = 0.35;
    private const double ArmWindowDeg = 15;
    private const float ApproachButtonWidth = 132f;
    private const float UntilButtonHeight = 28f;

    private static readonly Color Back = new(0.03f, 0.06f, 0.1f, 0.86f);
    private static readonly Color Frame = new("3a536e");
    private static readonly Color ScaleColor = new("8aa1b8");
    private static readonly Color Dim = new("4b6178");
    private static readonly Color Current = new("8fe39a");
    private static readonly Color Draft = new("5fd4f4");
    private static readonly Color Bug = new("e07be0");
    private static readonly Color Unable = new("ff5a5a");

    private readonly Font _font = Fonts.Mono;
    private readonly StyleBoxFlat _box = new()
    {
        BgColor = Back,
        BorderColor = Frame,
        CornerRadiusTopLeft = 14, CornerRadiusTopRight = 14, CornerRadiusBottomLeft = 14, CornerRadiusBottomRight = 14,
        BorderWidthTop = 1, BorderWidthBottom = 1, BorderWidthLeft = 1, BorderWidthRight = 1,
    };

    private Vector2 _mouse;
    private double? _unwrappedCursor;
    private double _lastCursorAngle;
    private double? _closingSince;

    public World World { get; init; } = null!;

    /// <summary>教學中：標出這一步要點的格子與航向。</summary>
    public TutorialRun? Tutorial { get; init; }

    public Aircraft? Target { get; private set; }
    public double? DraftHeading { get; private set; }
    public TurnDirection? DraftTurn { get; private set; }
    public double? DraftAltitude { get; private set; }
    public double? DraftSpeed { get; private set; }

    /// <summary>
    /// 這句話要不要帶 ILS 進場許可。真實管制員把切入航向、高度和進場許可併成一句講
    /// （「turn left heading 020, maintain 3000 feet until established on the localizer, cleared ILS approach runway 05」），
    /// 少講一句就少排一次頻率。右鍵選單的「許可 ILS 進場」照舊能單獨講。
    /// </summary>
    public bool DraftApproach { get; private set; }

    /// <summary>
    /// 選的速度守到 4 海浬（「reduce speed to 160 knots until 4 miles final」），沒選是平常的 5 海浬、不講出來。
    /// 真實管制員用這句讓五邊上的飛機晚一點減速；要先在速度帶選了速度才能按，離場機不能按。
    /// </summary>
    public bool DraftUntil4 { get; private set; }

    public bool IsOpen => Target is not null && _closingSince is null;

    private Vector2 C => GetViewportRect().Size / 2;
    private double Now => Time.GetTicksMsec() / 1000.0;
    private double SimNow => World.TimeSeconds;

    public void Open(Aircraft aircraft)
    {
        Target = aircraft;
        DraftHeading = null;
        DraftTurn = null;
        DraftAltitude = null;
        DraftSpeed = null;
        DraftApproach = false;
        DraftUntil4 = false;
        _unwrappedCursor = null;
        _closingSince = null;
    }

    public override void _Process(double delta)
    {
        if (Target is not null && !World.Aircraft.Contains(Target))
        {
            Target = null; // 飛出範圍
        }

        if (_closingSince is { } since && Now - since > ClosingSeconds)
        {
            Target = null;
            _closingSince = null;
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (!IsOpen)
        {
            return;
        }

        switch (@event)
        {
            case InputEventMouseMotion m:
                _mouse = m.Position;
                TrackSweep(m.Position);
                break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } b:
                _mouse = b.Position;
                Click(b.Position);
                GetViewport().SetInputAsHandled();
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left or MouseButton.Right }:
                GetViewport().SetInputAsHandled(); // 面板是 modal：點擊不穿透到地圖
                break;
        }
    }

    private void Click(Vector2 p)
    {
        Vector2 v = p - C;
        if (ApproachButton.HasPoint(p))
        {
            if (ApproachAvailable)
            {
                DraftApproach = !DraftApproach;
            }
        }
        else if (UntilButton.HasPoint(p))
        {
            if (UntilAvailable)
            {
                DraftUntil4 = !DraftUntil4;
            }
        }
        else if (v.Length() <= SendRadius)
        {
            Send();
        }
        else if (v.Length() <= CompassRadius + 36)
        {
            PickHeading(p);
        }
        else if (TapeRow(p, -1, SpeedValues) is { } speed)
        {
            if (!Target!.Type.AcceptsSpeed(speed))
            {
                return; // 這個機型飛不了的速度灰掉、點了沒反應
            }

            DraftSpeed = DraftSpeed == speed ? null : speed;
        }
        else if (TapeRow(p, 1, AltitudeValues) is { } altitude)
        {
            DraftAltitude = DraftAltitude == altitude ? null : altitude;
        }
        else if (Math.Abs(v.X) > HalfWidth || Math.Abs(v.Y) > HalfHeight)
        {
            Target = null; // 點面板外：取消，還沒開口
        }
    }

    private void Send()
    {
        bool approach = DraftApproach && ApproachAvailable;
        if (DraftHeading is null && DraftAltitude is null && DraftSpeed is null && !approach)
        {
            if (Target!.Pilot.AwaitingAnswer) // 報告、詢問、要求了還沒回也一樣：回 roger、回答、或不批准
            {
                // 報到了還沒回：什麼都沒選就送出 = 只回「radar contact」。
                World.Issue(new AcknowledgeCheckIn(Target.Callsign));
                _closingSince = Now;
                return;
            }

            Target = null; // 沒有要改的，等於放開通話鍵
            return;
        }

        // 同一格模擬時間送進去的指令在同一句講出去（World 先收齊再開口）。
        if (DraftHeading is not null || DraftAltitude is not null || DraftSpeed is not null)
        {
            World.Issue(new Transmit(Target!.Callsign, DraftHeading, DraftTurn, DraftAltitude, DraftSpeed,
                UntilAvailable && DraftUntil4 ? UntilNm : null));
        }

        if (approach)
        {
            World.Issue(new ClearedApproach(Target!.Callsign, World.ExpectedRunway(Target!)!.Id));
        }

        _closingSince = Now;
    }

    private void PickHeading(Vector2 p)
    {
        TrackSweep(p);
        double heading = Snap(CursorAngle(p), ClearanceGrid.HeadingStepDeg);
        heading = heading == 0 ? 360 : heading;
        // 沒有從機頭開始掃（_unwrappedCursor 為 null）就走最短方向。
        double swept = _unwrappedCursor is { } u ? u - Target!.HeadingDeg : 0;
        TurnDirection? turn = Math.Abs(swept) > 180 ? (swept > 0 ? TurnDirection.Right : TurnDirection.Left) : null;

        bool same = DraftHeading == heading && DraftTurn == turn;
        DraftHeading = same ? null : heading;
        DraftTurn = same ? null : turn;
    }

    /// <summary>累計游標繞羅盤掃過的角度（相對飛機目前航向，不折回 0–360），用來判斷轉向。</summary>
    private void TrackSweep(Vector2 p)
    {
        float r = (p - C).Length();
        if (r < SendRadius || r > CompassRadius + 36)
        {
            _unwrappedCursor = null; // 離開圓環：掃描中斷
            return;
        }

        double angle = CursorAngle(p);
        double heading = Target!.HeadingDeg;
        if (_unwrappedCursor is { } u)
        {
            _unwrappedCursor = u + Heading.ShortestDelta(_lastCursorAngle, angle);
        }
        else if (Math.Abs(Heading.ShortestDelta(heading, angle)) <= ArmWindowDeg)
        {
            _unwrappedCursor = heading + Heading.ShortestDelta(heading, angle); // 經過機頭：開始記錄
        }

        _lastCursorAngle = angle;
        if (_unwrappedCursor is null)
        {
            return;
        }

        // 掃超過一圈就減掉一圈，方向不變。
        double swept = _unwrappedCursor.Value - heading;
        if (Math.Abs(swept) >= 360)
        {
            _unwrappedCursor -= Math.Sign(swept) * 360;
        }
    }

    public override void _Draw()
    {
        if (Target is not { } a)
        {
            return;
        }

        float fade = _closingSince is { } since ? 1 - (float)((Now - since) / ClosingSeconds) : 1;
        if (_closingSince is not null)
        {
            Redraw.Request(); // 送出後淡出
        }

        Modulate = new Color(1, 1, 1, Math.Clamp(fade, 0, 1));

        DrawStyleBox(_box, new Rect2(C - new Vector2(HalfWidth, HalfHeight), new Vector2(HalfWidth, HalfHeight) * 2));
        DrawString(_font, C + new Vector2(-HalfWidth + 24, -HalfHeight + 30),
            $"{a.Callsign}  {a.Type.Icao}", fontSize: 18, modulate: Current);
        float hintWidth = _font.GetStringSize("點外面取消", HorizontalAlignment.Left, -1, 12).X;
        DrawString(_font, C + new Vector2(HalfWidth - 24 - hintWidth, -HalfHeight + 30), "點外面取消", fontSize: 12, modulate: Dim);

        var expect = Tutorial?.Expecting is { } e && e.Callsign == a.Callsign ? e : null;
        DrawCompass(a);
        if (expect?.HeadingDeg is { } wantHeading)
        {
            Vector2 dir = Dir(wantHeading);
            Color accent = TutorialOverlay.Accent with { A = 0.5f + 0.5f * TutorialOverlay.Pulse };
            DrawLine(C + dir * (CompassRadius - 26), C + dir * (CompassRadius + 8), accent, 5f, true);
            DrawCentered(((int)Heading.Normalize(wantHeading)).ToString("000"), C + dir * (CompassRadius + 26), 15, accent);
        }

        DrawApproachButton();
        DrawTape(a, -1, SpeedValues, a.IasKt, DraftSpeed, Kts(a.Pilot.Speed), "KT", v => $"{v:0}", expect?.SpeedKt, a.Type.AcceptsSpeed);
        DrawUntilButton();
        DrawTape(a, 1, AltitudeValues, a.AltitudeFt, DraftAltitude, a.Pilot.Altitude, "FT", v => $"{v / 100:000}", expect?.AltitudeFt);

        if (_closingSince is { } s)
        {
            // 送出：面板中心脈衝。
            float t = (float)((Now - s) / ClosingSeconds);
            DrawArc(C, SendRadius + 80 * t, 0, Mathf.Tau, 64, Draft with { A = 1 - t }, 3f, true);
        }
    }

    private void DrawCompass(Aircraft a)
    {
        DrawArc(C, CompassRadius, 0, Mathf.Tau, 128, ScaleColor, 1.5f, true);
        for (int deg = 0; deg < 360; deg += 5)
        {
            float len = deg % 30 == 0 ? 16 : deg % 10 == 0 ? 10 : 5;
            Vector2 dir = Dir(deg);
            DrawLine(C + dir * CompassRadius, C + dir * (CompassRadius - len), ScaleColor, 1f, true);
            if (deg % 30 == 0)
            {
                string label = deg switch { 0 => "N", 90 => "E", 180 => "S", 270 => "W", _ => (deg / 10).ToString("00") };
                DrawCentered(label, C + dir * (CompassRadius - 32), 15, ScaleColor);
            }
        }

        // 游標位置的航向（還沒點）。
        Vector2 mv = _mouse - C;
        if (mv.Length() > SendRadius && mv.Length() <= CompassRadius + 36)
        {
            double hover = Snap(CursorAngle(_mouse), ClearanceGrid.HeadingStepDeg);
            Vector2 dir = Dir(hover);
            DrawLine(C + dir * SendRadius, C + dir * CompassRadius, Dim, 1f, true);
            DrawCentered(((int)(hover == 0 ? 360 : hover)).ToString("000"), C + dir * (CompassRadius + 22), 13, ScaleColor);
        }

        // 已說出的航向：空心 = 等複誦，實心 = 飛行員複誦的值。
        if (a.Pilot.Lateral is { } lateral)
        {
            DrawHeadingClearance(lateral);
        }

        if (DraftHeading is { } draft)
        {
            double delta = TurnDelta(a.HeadingDeg, draft, DraftTurn);
            float start = (float)Mathf.DegToRad(a.HeadingDeg - 90);
            DrawArc(C, CompassRadius - 22, start, start + (float)Mathf.DegToRad(delta), 96, Draft, 3f, true);
            DrawRimBug(draft, Draft, filled: false);
            DrawCentered(((int)draft).ToString("000"), C + new Vector2(0, 64), 22, Draft);
        }

        // 目前航向：中心飛機符號，點它送出。
        Vector2 nose = Dir(a.HeadingDeg);
        DrawLine(C + nose * SendRadius, C + nose * (CompassRadius - 18), Current with { A = 0.7f }, 2f, true);
        DrawAircraftSymbol(a.HeadingDeg);
        DrawArc(C, SendRadius, 0, Mathf.Tau, 48, Current with { A = 0.5f }, 1f, true);
        bool hasDraft = DraftHeading is not null || DraftAltitude is not null || DraftSpeed is not null || (DraftApproach && ApproachAvailable);
        string hint = hasDraft ? "點中心飛機送出"
            : a.Pilot.CheckInUnanswered ? "它報到了：點中心飛機回 radar contact，或直接給指令"
            : a.Pilot.UnansweredCall is { ApprovedBy: not null } ? "它在要求：給它要的指令就是批准，點中心飛機是不批准"
            : a.Pilot.AwaitingAnswer ? $"它在等你回：點中心飛機回應（{CommandMenu.AnswerText(a.Pilot)}），也可以不理" : "";
        DrawCentered(hint, C + new Vector2(0, CompassRadius + 44), 13, Draft);
    }

    /// <summary>標題列中間的「許可 ILS」開關：選了是青色實框（跟其他準備中的值一樣），說不出口時灰掉。</summary>
    private Rect2 ApproachButton => new(C + new Vector2(-ApproachButtonWidth / 2, -HalfHeight + 10), new Vector2(ApproachButtonWidth, 28));

    private bool ApproachAvailable => Target is { } t && SpecialCommands.IsAvailable(World, t, SpecialCommand.ClearedIlsApproach);

    private void DrawApproachButton()
    {
        Rect2 r = ApproachButton;
        string label = $"許可 ILS {(Target is { } t ? World.ExpectedRunway(t) : World.ActiveRunway)?.Id}";
        if (!ApproachAvailable)
        {
            DrawRect(r, Dim with { A = 0.6f }, filled: false, width: 1f);
            DrawCentered(label, r.GetCenter(), 14, Dim with { A = 0.6f });
            return;
        }

        if (r.HasPoint(_mouse))
        {
            DrawRect(r, ScaleColor with { A = 0.12f });
        }

        DrawRect(r, DraftApproach ? Draft : ScaleColor, filled: false, width: DraftApproach ? 2f : 1f);
        DrawCentered(label, r.GetCenter(), 14, DraftApproach ? Draft : ScaleColor);
    }

    private const double UntilNm = 4;

    /// <summary>「到 4nm」只對到場機有意義（五邊上的距離），而且要先選了速度。</summary>
    private bool UntilAvailable => DraftSpeed is not null && Target is { IsDeparture: false };

    /// <summary>速度帶下面的「到 4nm」開關：選了是青色實框，還沒選速度時灰掉。</summary>
    private Rect2 UntilButton => new(C + new Vector2(-TapeOffset - TapeWidth / 2, TapeHalfHeight + 12), new Vector2(TapeWidth, UntilButtonHeight));

    private void DrawUntilButton()
    {
        Rect2 r = UntilButton;
        string label = $"到 {UntilNm:0}nm";
        if (!UntilAvailable)
        {
            DrawRect(r, Dim with { A = 0.6f }, filled: false, width: 1f);
            DrawCentered(label, r.GetCenter(), 14, Dim with { A = 0.6f });
            return;
        }

        if (r.HasPoint(_mouse))
        {
            DrawRect(r, ScaleColor with { A = 0.12f });
        }

        DrawRect(r, DraftUntil4 ? Draft : ScaleColor, filled: false, width: DraftUntil4 ? 2f : 1f);
        DrawCentered(label, r.GetCenter(), 14, DraftUntil4 ? Draft : ScaleColor);
    }

    /// <summary>速度帶只畫節數。</summary>
    private static Clearance<double>? Kts(Clearance<SpeedClearance>? c) =>
        c is null ? null : new(c.Commanded.Kt, c.ReadBack.Kt, c.Phase, c.PhaseTick, Kts(c.Previous));

    private void DrawHeadingClearance(Clearance<LateralClearance> c)
    {
        double? Hdg(LateralClearance l) => l is HeadingClearance h ? h.HeadingDeg : null;
        switch (c.Phase)
        {
            case ClearancePhase.Queued or ClearancePhase.Sent or ClearancePhase.NoResponse when Hdg(c.Commanded) is { } h:
                DrawRimBug(h, Bug, filled: false);
                break;
            case ClearancePhase.ReadBack or ClearancePhase.Executing when Hdg(c.ReadBack) is { } h:
                DrawRimBug(h, Bug, filled: true);
                break;
            case ClearancePhase.Unable or ClearancePhase.SayAgain when Hdg(c.Commanded) is { } h:
                if (Rejected(c.Phase, c.PhaseTick) is { } style)
                {
                    DrawRimBug(h + style.Shake * 0.6, style.Color, filled: false);
                }
                else if (c.Previous is { } p)
                {
                    DrawHeadingClearance(p);
                }

                break;
        }
    }

    private void DrawTape(Aircraft a, int side, double[] values, double current, double? draft,
        Clearance<double>? clearance, string unit, Func<double, string> format, double? expected, Func<double, bool>? accepts = null)
    {
        float x = C.X + side * TapeOffset;
        float rowH = TapeHalfHeight * 2 / values.Length;
        float top = C.Y - TapeHalfHeight;
        var rect = new Rect2(x - TapeWidth / 2, top, TapeWidth, TapeHalfHeight * 2);
        DrawRect(rect, Frame, filled: false, width: 1f);
        DrawCentered(unit, new Vector2(x, top - 12), 12, Dim);

        for (int i = 0; i < values.Length; i++)
        {
            var row = new Rect2(rect.Position.X, top + i * rowH, TapeWidth, rowH);
            bool enabled = accepts?.Invoke(values[i]) ?? true;
            if (!enabled)
            {
                // 機型飛不了的速度：真實管制員憑經驗知道，玩家看格子就知道，不用試了才被回 Unable。
                DrawCentered(format(values[i]), row.GetCenter(), 15, Dim with { A = 0.6f });
                continue;
            }

            if (row.HasPoint(_mouse))
            {
                DrawRect(row, ScaleColor with { A = 0.12f });
            }

            if (expected == values[i])
            {
                DrawRect(row.Grow(1), TutorialOverlay.Accent with { A = 0.5f + 0.5f * TutorialOverlay.Pulse }, filled: false, width: 3f);
            }

            if (draft == values[i])
            {
                DrawRect(row.Grow(-2), Draft, filled: false, width: 2f);
            }

            DrawCentered(format(values[i]), row.GetCenter(), 15, draft == values[i] ? Draft : ScaleColor);
        }

        // 目前值：內側的指標，插在兩格之間。
        float inner = x - side * (TapeWidth / 2);
        float y = ValueY(values, Math.Clamp(current, values[^1], values[0]), top, rowH);
        DrawColoredPolygon(new[] { new Vector2(inner, y), new Vector2(inner - side * 12, y - 7), new Vector2(inner - side * 12, y + 7) }, Current);

        // 已說出的值：外側的游標。
        float outer = x + side * (TapeWidth / 2);
        DrawTapeClearance(clearance, values, top, rowH, outer, side);
        if (draft is { } d)
        {
            DrawTapeBug(outer, ValueY(values, d, top, rowH), side, Draft, filled: false);
        }
    }

    private void DrawTapeClearance(Clearance<double>? c, double[] values, float top, float rowH, float outer, int side)
    {
        if (c is null)
        {
            return;
        }

        switch (c.Phase)
        {
            case ClearancePhase.Queued or ClearancePhase.Sent or ClearancePhase.NoResponse:
                DrawTapeBug(outer, ValueY(values, c.Commanded, top, rowH), side, Bug, filled: false);
                break;
            case ClearancePhase.ReadBack or ClearancePhase.Executing:
                DrawTapeBug(outer, ValueY(values, c.ReadBack, top, rowH), side, Bug, filled: true);
                break;
            default:
                if (Rejected(c.Phase, c.PhaseTick) is { } style)
                {
                    DrawTapeBug(outer + style.Shake, ValueY(values, c.Commanded, top, rowH), side, style.Color, filled: false);
                }
                else
                {
                    DrawTapeClearance(c.Previous, values, top, rowH, outer, side);
                }

                break;
        }
    }

    /// <summary>Unable：抖動變紅；Say again：淡出。時間過了就不畫，退回上一個已確認的值。</summary>
    private (Color Color, float Shake)? Rejected(ClearancePhase phase, long phaseTick)
    {
        double age = SimNow - phaseTick * World.TickSeconds;
        return phase switch
        {
            ClearancePhase.Unable when age < 2.0 => (Unable, 4 * MathF.Sin((float)age * 40)),
            ClearancePhase.SayAgain when age < 1.5 => (Bug with { A = (float)(1 - age / 1.5) }, 0),
            _ => null,
        };
    }

    private void DrawTapeBug(float x, float y, int side, Color color, bool filled)
    {
        // PFD 上的游標：朝向刻度的凹口。
        var points = new[]
        {
            new Vector2(x, y - 9), new Vector2(x + side * 10, y - 9), new Vector2(x + side * 10, y + 9),
            new Vector2(x, y + 9), new Vector2(x + side * 5, y),
        };
        DrawPoly(points, color, filled);
    }

    private void DrawRimBug(double heading, Color color, bool filled)
    {
        Vector2 dir = Dir(heading);
        Vector2 side = new(-dir.Y, dir.X);
        Vector2 b = C + dir * (CompassRadius + 2);
        var points = new[]
        {
            b + side * 9, b + side * 9 + dir * 12, b - side * 9 + dir * 12, b - side * 9, b + dir * 6,
        };
        DrawPoly(points, color, filled);
    }

    private void DrawPoly(Vector2[] points, Color color, bool filled)
    {
        if (filled)
        {
            DrawColoredPolygon(points, color);
        }
        else
        {
            DrawPolyline(points.Append(points[0]).ToArray(), color, 2f, true);
        }
    }

    private void DrawAircraftSymbol(double heading)
    {
        DrawSetTransform(C, (float)Mathf.DegToRad(heading), Vector2.One);
        var body = new[]
        {
            new Vector2(0, -18), new Vector2(3, -10), new Vector2(3, -3), new Vector2(16, 4), new Vector2(16, 7),
            new Vector2(3, 3), new Vector2(2, 12), new Vector2(7, 16), new Vector2(7, 18), new Vector2(0, 16),
            new Vector2(-7, 18), new Vector2(-7, 16), new Vector2(-2, 12), new Vector2(-3, 3), new Vector2(-16, 7),
            new Vector2(-16, 4), new Vector2(-3, -3), new Vector2(-3, -10),
        };
        DrawColoredPolygon(body, Current);
        DrawSetTransform(Vector2.Zero, 0, Vector2.One);
    }

    private void DrawCentered(string text, Vector2 center, int size, Color color)
    {
        Vector2 s = _font.GetStringSize(text, HorizontalAlignment.Left, -1, size);
        DrawString(_font, center + new Vector2(-s.X / 2, s.Y / 2 - _font.GetDescent(size)), text, fontSize: size, modulate: color);
    }

    private double? TapeRow(Vector2 p, int side, double[] values)
    {
        float x = C.X + side * TapeOffset;
        float top = C.Y - TapeHalfHeight;
        if (Math.Abs(p.X - x) > TapeWidth / 2 || p.Y < top || p.Y >= top + TapeHalfHeight * 2)
        {
            return null;
        }

        int row = (int)((p.Y - top) / (TapeHalfHeight * 2 / values.Length));
        return values[Math.Clamp(row, 0, values.Length - 1)];
    }

    private static float ValueY(double[] values, double value, float top, float rowH)
    {
        // 值由上而下遞減，每格等距。
        double step = values[0] - values[1];
        return top + rowH * (float)((values[0] - value) / step + 0.5);
    }

    private static double TurnDelta(double from, double to, TurnDirection? turn) => turn switch
    {
        TurnDirection.Right => Heading.Normalize(to - from),
        TurnDirection.Left => -Heading.Normalize(from - to),
        _ => Heading.ShortestDelta(from, to),
    };

    private double CursorAngle(Vector2 p)
    {
        Vector2 v = p - C;
        return Heading.Normalize(Mathf.RadToDeg(Math.Atan2(v.X, -v.Y)));
    }

    private static Vector2 Dir(double headingDeg)
    {
        double r = Mathf.DegToRad(headingDeg);
        return new Vector2((float)Math.Sin(r), -(float)Math.Cos(r));
    }

    private static double Snap(double value, double step) => Heading.Normalize(Math.Round(value / step) * step);

    private static readonly double[] SpeedValues = Range(ClearanceGrid.MaxSpeedKt, ClearanceGrid.MinSpeedKt, ClearanceGrid.SpeedStepKt);
    private static readonly double[] AltitudeValues = Range(ClearanceGrid.MaxAltitudeFt, ClearanceGrid.MinAltitudeFt, ClearanceGrid.AltitudeStepFt);

    private static double[] Range(double from, double to, double step) =>
        Enumerable.Range(0, (int)((from - to) / step) + 1).Select(i => from - i * step).ToArray();
}
