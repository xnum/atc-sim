using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AtcSim.Sim;
using AtcSim.Sim.Data;
using Godot;

namespace AtcSim.Game;

/// <summary>
/// 組裝點：載入資料、建立模擬世界、推進時間，畫面交給 RadarScope。
///
/// 除錯用啟動參數（不是已定案的遊戲功能），放在 `--` 之後：
///   --sim-speed=8                 模擬時間快轉
///   --screenshots=60,300,600      在這些模擬秒數截圖，截完後結束程式
///   --screenshot-dir=/some/path   截圖存放位置
///   --ui-scale=1.25               暫時覆寫介面大小（不寫回設定檔）
/// </summary>
public partial class Main : Node2D
{
    private World _world = null!;
    private double _simSpeed = 1;
    private Queue<double> _screenshots = new();
    private string _screenshotDir = "";

    public override void _Ready()
    {
        string[] args = OS.GetCmdlineUserArgs();
        _world = World.FromScenario(DataCatalog.LoadEmbedded(), "demo");
        _simSpeed = Arg(args, "--sim-speed=") is { } s ? double.Parse(s, CultureInfo.InvariantCulture) : 1;
        _screenshots = new Queue<double>((Arg(args, "--screenshots=") ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => double.Parse(t, CultureInfo.InvariantCulture)));
        _screenshotDir = Arg(args, "--screenshot-dir=") ?? OS.GetUserDataDir();
        AddChild(new DisplaySettings { UiScaleOverride = Arg(args, "--ui-scale=") });
        AddChild(new RadarScope { World = _world, SimSpeed = _simSpeed });
    }

    public override void _Process(double delta)
    {
        _world.Advance(delta * _simSpeed);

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

    private static string? Arg(string[] args, string prefix) =>
        args.FirstOrDefault(a => a.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..];
}
