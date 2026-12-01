using System;
using System.Collections.Generic;
using System.Linq;
using AtcSim.Sim;
using Godot;

namespace AtcSim.Game;

/// <summary>開始畫面：選交通量，順便看一次操作說明。</summary>
public partial class StartScreen : Node2D
{
    private static readonly (TrafficLevel Level, string Label, string Detail)[] Levels =
    {
        (TrafficLevel.Light, "輕", "約 4 分鐘一架到場、5 分鐘一架離場"),
        (TrafficLevel.Medium, "中", "約 3 分鐘一架到場、3.5 分鐘一架離場"),
        (TrafficLevel.Heavy, "重", "約 2 分鐘一架到場、2.5 分鐘一架離場（超過單跑道容量）"),
    };

    private static readonly Color Text = new("9fb4c9");
    private static readonly Color Dim = new("5f7690");

    private readonly Font _font = Fonts.Sans;
    private readonly List<(UiButton Button, TrafficLevel Level)> _buttons = new();

    public string AirportName { get; init; } = "";

    public event Action<TrafficLevel>? Chosen;

    public override void _Process(double delta) => QueueRedraw();

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click
            && _buttons.FirstOrDefault(b => b.Button.Rect.HasPoint(click.Position)) is { Button.Label: not null } hit)
        {
            GetViewport().SetInputAsHandled();
            Chosen?.Invoke(hit.Level);
        }
    }

    public override void _Draw()
    {
        Vector2 size = GetViewportRect().Size;
        float left = Math.Max(40, size.X / 2 - 460);
        float y = Math.Max(60, size.Y / 2 - 300);

        DrawString(_font, new Vector2(left, y), "ATC Sim", fontSize: 40, modulate: Colors.White);
        y += 36;
        DrawString(_font, new Vector2(left, y), $"{AirportName}　進近 + 塔台", fontSize: 18, modulate: Text);
        y += 50;

        DrawString(_font, new Vector2(left, y), "選擇交通量開始", fontSize: 17, modulate: Colors.White);
        y += 16;
        _buttons.Clear();
        foreach (var (level, label, detail) in Levels)
        {
            var button = new UiButton(new Rect2(left, y, 72, 40), label);
            _buttons.Add((button, level));
            button.Draw(this, _font, 18);
            DrawString(_font, new Vector2(left + 90, y + 26), detail, fontSize: 15, modulate: Text);
            y += 52;
        }

        y += 30;
        DrawString(_font, new Vector2(left, y), "操作", fontSize: 17, modulate: Colors.White);
        y += 28;
        foreach (string s in HelpText.Controls)
        {
            DrawString(_font, new Vector2(left, y), s, fontSize: 15, modulate: Text);
            y += 25;
        }

        y += 16;
        DrawString(_font, new Vector2(left, y), "規則", fontSize: 17, modulate: Colors.White);
        y += 28;
        foreach (string s in HelpText.Rules)
        {
            DrawString(_font, new Vector2(left, y), s, fontSize: 15, modulate: Text);
            y += 25;
        }

        y += 16;
        DrawString(_font, new Vector2(left, y), "遊戲中可隨時按上方的「說明」再看一次。", fontSize: 14, modulate: Dim);
    }
}
