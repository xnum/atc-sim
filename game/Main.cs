using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AtcSim.Sim;
using AtcSim.Sim.Data;
using Godot;

namespace AtcSim.Game;

/// <summary>
/// 組裝點：開始畫面選交通量，再建立模擬世界與各畫面節點，推進時間。
///
/// 除錯用啟動參數（不是已定案的遊戲功能），放在 `--` 之後。帶了任何一個就跳過開始畫面：
///   --start-screen                顯示開始畫面，截一張圖後結束（驗證開始畫面排版用）
///   --level=medium                直接開始，交通量 light / medium / heavy
///   --scenario=demo               用固定情境而不是交通產生器（--clicks、--screenshots 沒指定時的預設）
///   --sim-speed=8                 模擬時間快轉
///   --screenshots=60,300,600      在這些模擬秒數截圖，截完後結束程式
///   --screenshot-dir=/some/path   截圖存放位置
///   --ui-scale=1.25               暫時覆寫介面大小（不寫回設定檔）
///   --seed=42                     亂數種子（預設每次不同，啟動時印出）
///   --readback-error=1            覆寫複誦錯誤機率
///   --say-again=0                 覆寫 Say again 機率
///   --clicks=240:KTR101;242:~0,-150;243:~0,0;250:KTR101:right
///                                 在模擬秒數注入滑鼠事件。目標是呼號（飛機顯示位置）、
///                                 @x,y（畫面座標）、~dx,dy（相對畫面中心）或 呼號+dx,dy（相對飛機，點選單用）；
///                                 可加 :right 或 :move。選單項目在右鍵點擊處 +36, 36+20×順序（0 = 許可 ILS 進場）。
/// </summary>
public partial class Main : Node2D
{
    private readonly GameClock _clock = new();
    private string[] _args = Array.Empty<string>();
    private DataCatalog _catalog = null!;
    private World? _world;
    private Node? _game;
    private StartScreen? _start;
    private Queue<double> _screenshots = new();
    private Queue<(double At, string Target, string Kind)> _clicks = new();
    private string _screenshotDir = "";
    private RadarScope _radar = null!;
    private int _startScreenFrames;

    public override void _Ready()
    {
        // 羅盤要追蹤游標掃過的路徑，不能讓同一幀的多個滑鼠移動被合併成一個跳躍。
        Input.UseAccumulatedInput = false;

        _args = OS.GetCmdlineUserArgs();
        _catalog = DataCatalog.LoadEmbedded();
        AddChild(new DisplaySettings { UiScaleOverride = Arg("--ui-scale=") });

        _screenshots = new Queue<double>((Arg("--screenshots=") ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => double.Parse(t, CultureInfo.InvariantCulture)));
        _clicks = new Queue<(double, string, string)>((Arg("--clicks=") ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(c => c.Split(':'))
            .Select(p => (double.Parse(p[0], CultureInfo.InvariantCulture), p[1], p.Length > 2 ? p[2] : "left")));
        _screenshotDir = Arg("--screenshot-dir=") ?? OS.GetUserDataDir();

        if (Arg("--start-screen") is not null)
        {
            ShowStartScreen();
        }
        else if (Arg("--level=") is { } level)
        {
            StartGame(Enum.Parse<TrafficLevel>(level, ignoreCase: true));
        }
        else if (Arg("--scenario=") is not null || _screenshots.Count > 0 || _clicks.Count > 0)
        {
            StartGame(null);
        }
        else
        {
            ShowStartScreen();
        }
    }

    private void ShowStartScreen()
    {
        _game?.QueueFree();
        _game = null;
        _world = null;
        _start = new StartScreen { AirportName = _catalog.Airports["ZKES"] is var a ? $"{a.Icao} {a.Name}" : "" };
        _start.Chosen += level =>
        {
            _start.QueueFree();
            _start = null;
            StartGame(level);
        };
        AddChild(_start);
    }

    /// <summary>level 為 null 時用固定情境（除錯與截圖驗證用）。</summary>
    private void StartGame(TrafficLevel? level)
    {
        var pilot = _catalog.Pilot with
        {
            ReadbackErrorChance = Number("--readback-error=") ?? _catalog.Pilot.ReadbackErrorChance,
            SayAgainChance = Number("--say-again=") ?? _catalog.Pilot.SayAgainChance,
        };
        int seed = (int?)Number("--seed=") ?? Random.Shared.Next();
        GD.Print($"seed {seed}");
        _world = level is { } l
            ? World.WithTraffic(_catalog, "ZKES", l, seed, pilot)
            : World.FromScenario(_catalog, Arg("--scenario=") ?? "demo", seed, pilot);
        _clock.Scale = Number("--sim-speed=") ?? 1;
        var world = _world;

        var panel = new CommandPanel { World = world };
        var menu = new CommandMenu { World = world };
        _radar = new RadarScope { World = world, Panel = panel };
        _radar.AircraftClicked += (callsign, button, at) =>
        {
            // 雷達回波最多晚 4 秒：飛機可能已經落地離開。
            if (world.Aircraft.FirstOrDefault(a => a.Callsign == callsign) is not { } aircraft)
            {
                return;
            }

            if (button == MouseButton.Left)
            {
                if (aircraft is { Phase: FlightPhase.Airborne, HandedOff: false })
                {
                    panel.Open(aircraft);
                }
            }
            else
            {
                menu.Open(aircraft, at);
            }
        };

        // 地面上的離場飛機只在進度條上，沒有面板可用：左右鍵都開選單。
        var strips = new StripBay { World = world };
        strips.StripClicked += (callsign, _, at) =>
        {
            if (world.Aircraft.FirstOrDefault(a => a.Callsign == callsign) is { } aircraft)
            {
                menu.Open(aircraft, at);
            }
        };

        _game = new Node2D { Name = "Game" };
        _game.AddChild(_radar);
        _game.AddChild(new RadioSubtitles { World = world });
        _game.AddChild(strips); // 在雷達之後：進度條蓋在地圖上，點擊先給進度條
        _game.AddChild(panel); // 在雷達之後：先收到輸入，也畫在上層
        _game.AddChild(new Hud { World = world, Clock = _clock, OnQuit = ShowStartScreen }); // 再之後：面板開著時仍可按暫停
        _game.AddChild(menu);
        AddChild(_game);
    }

    public override void _Process(double delta)
    {
        if (_world is null)
        {
            if (_start is not null && Arg("--start-screen") is not null && ++_startScreenFrames == 30)
            {
                SaveScreenshot($"{_screenshotDir}/start.png");
                GetTree().Quit();
            }

            return;
        }

        _world.Advance(delta * _clock.Scale);

        while (_clicks.TryPeek(out var click) && _world.TimeSeconds >= click.At)
        {
            _clicks.Dequeue();
            InjectClick(click.Target, click.Kind);
        }

        if (_screenshots.TryPeek(out double at) && _world.TimeSeconds >= at)
        {
            _screenshots.Dequeue();
            SaveScreenshot($"{_screenshotDir}/t{(int)at:0000}.png");
            if (_screenshots.Count == 0)
            {
                GetTree().Quit();
            }
        }
    }

    private void SaveScreenshot(string path)
    {
        GetViewport().GetTexture().GetImage().SavePng(path);
        GD.Print($"screenshot {path}");
    }

    private void InjectClick(string target, string kind)
    {
        Vector2 center = GetViewportRect().Size / 2;
        Vector2? logical = target[0] switch
        {
            '@' => Point(target[1..]),
            '~' => center + Point(target[1..]),
            _ when target.IndexOf('+') is var plus and > 0 => _radar.ScreenPositionOf(target[..plus]) + Point(target[(plus + 1)..]),
            _ => _radar.ScreenPositionOf(target),
        };
        if (logical is not { } p)
        {
            GD.PrintErr($"click target {target} not found");
            return;
        }

        // 事件從視窗進來，座標是實體像素；視窗會依介面縮放換算回畫面座標。
        Vector2 window = p * GetWindow().ContentScaleFactor;
        Input.ParseInputEvent(new InputEventMouseMotion { Position = window, GlobalPosition = window });
        if (kind == "move")
        {
            return;
        }

        var button = kind == "right" ? MouseButton.Right : MouseButton.Left;
        Input.ParseInputEvent(new InputEventMouseButton { Position = window, GlobalPosition = window, ButtonIndex = button, Pressed = true });
        Input.ParseInputEvent(new InputEventMouseButton { Position = window, GlobalPosition = window, ButtonIndex = button, Pressed = false });
    }

    private static Vector2 Point(string xy)
    {
        var parts = xy.Split(',').Select(v => float.Parse(v, CultureInfo.InvariantCulture)).ToArray();
        return new Vector2(parts[0], parts[1]);
    }

    private double? Number(string prefix) =>
        Arg(prefix) is { } s ? double.Parse(s, CultureInfo.InvariantCulture) : null;

    private string? Arg(string prefix) =>
        _args.FirstOrDefault(a => a.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..];
}
