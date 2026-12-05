using System;
using System.Collections.Generic;
using System.Linq;
using AtcSim.Sim;
using Godot;

namespace AtcSim.Game;

/// <summary>開始畫面：選教學或交通量，順便看一次操作說明；右上角進設定頁。規則在遊戲中的「說明」裡。</summary>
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
    private readonly List<(UiButton Button, int Lesson)> _lessons = new();

    public string AirportName { get; init; } = "";

    public event Action<TrafficLevel>? Chosen;

    /// <summary>選了第幾課（從 0 起算）。</summary>
    public event Action<int>? TutorialChosen;

    public event Action? SettingsChosen;

    /// <summary>存檔的那一局；沒有存檔為 null。</summary>
    public SaveGame? Saved { get; init; }

    /// <summary>上次載入失敗之類要告訴玩家的話。</summary>
    public string? Message { get; init; }

    public event Action? ContinueChosen;

    private UiButton? _continue;

    private UiButton _settings;

    public override void _Process(double delta) => QueueRedraw();

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } s && _settings.Rect.HasPoint(s.Position))
        {
            GetViewport().SetInputAsHandled();
            SettingsChosen?.Invoke();
        }
        else if (@event is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } k && _continue is { } cont && cont.Rect.HasPoint(k.Position))
        {
            GetViewport().SetInputAsHandled();
            ContinueChosen?.Invoke();
        }
        else if (@event is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click
            && _buttons.FirstOrDefault(b => b.Button.Rect.HasPoint(click.Position)) is { Button.Label: not null } hit)
        {
            GetViewport().SetInputAsHandled();
            Chosen?.Invoke(hit.Level);
        }
        else if (@event is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } c
            && _lessons.FirstOrDefault(b => b.Button.Rect.HasPoint(c.Position)) is { Button.Label: not null } lesson)
        {
            GetViewport().SetInputAsHandled();
            TutorialChosen?.Invoke(lesson.Lesson);
        }
    }

    public override void _Draw()
    {
        Vector2 size = GetViewportRect().Size;
        float left = Math.Max(40, size.X / 2 - 460);
        // 多出「繼續」那一列（和載入失敗的訊息）就整頁往上移，不把最下面的操作說明擠出畫面。
        float y = Math.Max(40, size.Y / 2 - 300 - (Saved is null ? 0 : 52) - (Message is null ? 0 : 36));

        DrawString(_font, new Vector2(left, y), "ATC Sim", fontSize: 40, modulate: Colors.White);
        y += 36;
        DrawString(_font, new Vector2(left, y), $"{AirportName}　進近 + 塔台", fontSize: 18, modulate: Text);
        _settings = new UiButton(new Rect2(left + 840, y - 66, 80, 40), "設定");
        _settings.Draw(this, _font, 16);
        y += 50;

        DrawString(_font, new Vector2(left, y), "第一次玩？從教學開始", fontSize: 17, modulate: Colors.White);
        y += 16;
        _lessons.Clear();
        for (int i = 0; i < Tutorials.All.Count; i++)
        {
            var lesson = Tutorials.All[i];
            var button = new UiButton(new Rect2(left, y, 150, 40), $"{i + 1}　{lesson.Title}");
            _lessons.Add((button, i));
            button.Draw(this, _font, 16);
            DrawString(_font, new Vector2(left + 168, y + 26), lesson.Summary, fontSize: 15, modulate: Text);
            y += 52;
        }

        y += 30;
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

        _continue = null;
        if (Saved is { } saved)
        {
            _continue = new UiButton(new Rect2(left, y, 72, 40), "繼續");
            _continue.Value.Draw(this, _font, 18);
            var t = TimeSpan.FromSeconds(saved.TimeSeconds);
            string level = Levels.First(l => l.Level == saved.Level).Label;
            DrawString(_font, new Vector2(left + 90, y + 26), $"存檔的那一局：交通量{level}，{(int)t.TotalHours:0}:{t.Minutes:00}:{t.Seconds:00}，載入後先暫停",
                fontSize: 15, modulate: Text);
            y += 52;
        }

        if (Message is { } message)
        {
            DrawString(_font, new Vector2(left, y + 20), message, fontSize: 15, modulate: new Color("ff7a6b"));
            y += 36;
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
        DrawString(_font, new Vector2(left, y), "規則在教學裡學；標籤、顏色的意思在遊戲中上方的「說明」裡。", fontSize: 14, modulate: Dim);
    }
}
