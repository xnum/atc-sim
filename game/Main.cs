using System;
using AtcSim.Sim;
using Godot;

namespace AtcSim.Game;

/// <summary>
/// 骨架場景：一架飛機，左鍵點地圖就指定朝那個方向的航向，用來確認 Godot 能驅動 Sim 核心。
/// </summary>
public partial class Main : Node2D
{
    private const float PixelsPerNm = 12f;

    private readonly World _world = new();

    public override void _Ready()
    {
        _world.Add(new Aircraft("EVA123", x: -20, y: 0, headingDeg: 90, groundSpeedKt: 240));
    }

    public override void _Process(double delta)
    {
        _world.Advance(delta);
        QueueRedraw();
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left })
        {
            return;
        }

        var aircraft = _world.Aircraft[0];
        Vector2 target = ToNm(GetLocalMousePosition());
        double heading = Mathf.RadToDeg(Math.Atan2(target.X - aircraft.X, target.Y - aircraft.Y));
        _world.Issue(new AssignHeading(aircraft.Callsign, heading));
    }

    public override void _Draw()
    {
        foreach (var aircraft in _world.Aircraft)
        {
            Vector2 pos = ToScreen(aircraft.X, aircraft.Y);

            // 速度向量線：一分鐘後的位置，真實雷達也有這個工具。
            double rad = Mathf.DegToRad(aircraft.HeadingDeg);
            double oneMinuteNm = aircraft.GroundSpeedKt / 60.0;
            Vector2 ahead = ToScreen(
                aircraft.X + oneMinuteNm * Math.Sin(rad),
                aircraft.Y + oneMinuteNm * Math.Cos(rad));

            DrawLine(pos, ahead, Colors.LightGreen, 1f);
            DrawCircle(pos, 4f, Colors.LightGreen);
            DrawString(ThemeDB.FallbackFont, pos + new Vector2(8, -8),
                $"{aircraft.Callsign} {aircraft.HeadingDeg:000}/{aircraft.AssignedHeadingDeg:000}",
                fontSize: 14, modulate: Colors.LightGreen);
        }
    }

    private Vector2 Center => GetViewportRect().Size / 2;

    // Sim 的 Y 向北，螢幕的 Y 向下。
    private Vector2 ToScreen(double xNm, double yNm) =>
        Center + new Vector2((float)xNm, -(float)yNm) * PixelsPerNm;

    private Vector2 ToNm(Vector2 screen)
    {
        Vector2 v = (screen - Center) / PixelsPerNm;
        return new Vector2(v.X, -v.Y);
    }
}
