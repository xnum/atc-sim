using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AtcSim.Sim;
using AtcSim.Sim.Data;
using Godot;

namespace AtcSim.Game;

/// <summary>
/// 組裝點：載入資料、建立模擬世界、推進時間，畫面交給 RadarScope 與各 UI 節點。
///
/// 除錯用啟動參數（不是已定案的遊戲功能），放在 `--` 之後：
///   --sim-speed=8                 模擬時間快轉
///   --screenshots=60,300,600      在這些模擬秒數截圖，截完後結束程式
///   --screenshot-dir=/some/path   截圖存放位置
///   --ui-scale=1.25               暫時覆寫介面大小（不寫回設定檔）
///   --seed=42                     亂數種子（預設每次不同，啟動時印出）
///   --readback-error=1            覆寫複誦錯誤機率
///   --say-again=0                 覆寫 Say again 機率
///   --clicks=240:KTR101;242:~0,-150;243:~0,0;250:KTR101:right
///                                 在模擬秒數注入滑鼠事件。目標是呼號（飛機顯示位置）、
///                                 @x,y（畫面座標）或 ~dx,dy（相對畫面中心）；可加 :right 或 :move。
/// </summary>
public partial class Main : Node2D
{
    private World _world = null!;
    private double _simSpeed = 1;
    private Queue<double> _screenshots = new();
    private Queue<(double At, string Target, string Kind)> _clicks = new();
    private string _screenshotDir = "";
    private RadarScope _radar = null!;

    public override void _Ready()
    {
        // 羅盤要追蹤游標掃過的路徑，不能讓同一幀的多個滑鼠移動被合併成一個跳躍。
        Input.UseAccumulatedInput = false;

        string[] args = OS.GetCmdlineUserArgs();
        var catalog = DataCatalog.LoadEmbedded();
        var pilot = catalog.Pilot with
        {
            ReadbackErrorChance = Number(args, "--readback-error=") ?? catalog.Pilot.ReadbackErrorChance,
            SayAgainChance = Number(args, "--say-again=") ?? catalog.Pilot.SayAgainChance,
        };
        int seed = (int?)Number(args, "--seed=") ?? Random.Shared.Next();
        GD.Print($"seed {seed}");
        _world = World.FromScenario(catalog, "demo", seed, pilot);

        _simSpeed = Number(args, "--sim-speed=") ?? 1;
        _screenshots = new Queue<double>((Arg(args, "--screenshots=") ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => double.Parse(t, CultureInfo.InvariantCulture)));
        _clicks = new Queue<(double, string, string)>((Arg(args, "--clicks=") ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(c => c.Split(':'))
            .Select(p => (double.Parse(p[0], CultureInfo.InvariantCulture), p[1], p.Length > 2 ? p[2] : "left")));
        _screenshotDir = Arg(args, "--screenshot-dir=") ?? OS.GetUserDataDir();

        var panel = new CommandPanel { World = _world };
        var menu = new CommandMenu { World = _world };
        _radar = new RadarScope { World = _world, SimSpeed = _simSpeed, Panel = panel };
        _radar.AircraftClicked += (callsign, button, at) =>
        {
            var aircraft = _world.Aircraft.First(a => a.Callsign == callsign);
            if (button == MouseButton.Left)
            {
                panel.Open(aircraft);
            }
            else
            {
                menu.Open(aircraft, at);
            }
        };

        AddChild(new DisplaySettings { UiScaleOverride = Arg(args, "--ui-scale=") });
        AddChild(_radar);
        AddChild(new RadioSubtitles { World = _world });
        AddChild(panel); // 在雷達之後：先收到輸入，也畫在上層
        AddChild(menu);
    }

    public override void _Process(double delta)
    {
        _world.Advance(delta * _simSpeed);

        while (_clicks.TryPeek(out var click) && _world.TimeSeconds >= click.At)
        {
            _clicks.Dequeue();
            InjectClick(click.Target, click.Kind);
        }

        if (_screenshots.TryPeek(out double at) && _world.TimeSeconds >= at)
        {
            _screenshots.Dequeue();
            string path = $"{_screenshotDir}/t{(int)at:0000}.png";
            GetViewport().GetTexture().GetImage().SavePng(path);
            GD.Print($"screenshot {path}");
            if (_screenshots.Count == 0)
            {
                GetTree().Quit();
            }
        }
    }

    private void InjectClick(string target, string kind)
    {
        Vector2 center = GetViewportRect().Size / 2;
        Vector2? logical = target[0] switch
        {
            '@' => Point(target[1..]),
            '~' => center + Point(target[1..]),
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

    private static double? Number(string[] args, string prefix) =>
        Arg(args, prefix) is { } s ? double.Parse(s, CultureInfo.InvariantCulture) : null;

    private static string? Arg(string[] args, string prefix) =>
        args.FirstOrDefault(a => a.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..];
}
