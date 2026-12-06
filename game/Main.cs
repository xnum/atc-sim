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
///   --tutorial=1                  直接開始第幾課教學
///   --settings                    直接開設定頁
///   --scenario=demo               用固定情境而不是交通產生器（--clicks、--screenshots 沒指定時的預設）
///   --sim-speed=8                 模擬時間快轉
///   --screenshots=60,300,600      在這些模擬秒數截圖，截完後結束程式
///   --screenshot-dir=/some/path   截圖存放位置
///   --ui-scale=1.25               暫時覆寫介面大小（不寫回設定檔）
///   --voice=on                    暫時覆寫語音開關 on / off（不寫回設定檔）。有 --screenshots 或 --clicks 的自動化執行預設 off，
///                                 免得截圖驗證時在喇叭上講話；加 --verbose 會印出每句的語速與實際念完的時間
///   --seed=42                     亂數種子（預設每次不同，啟動時印出）
///   --readback-error=1            覆寫複誦錯誤機率（每一項；一句三項就是三倍）
///   --say-again=0                 覆寫 Say again 機率
///   --no-response=0               覆寫沒反應（沒聽到）機率
///   --emergency=120:CAL101        在模擬第 120 秒讓 CAL101 宣告緊急（客艙冒煙）。條件和遊戲裡一樣：還沒對準、沒有別架在緊急
///   --go-around=CAL101            CAL101 出現後，第一次進場在短五邊遇到風切重飛（不扣分）
///   --fuel=60,120:CAL101          CAL101 出現後，油量改成模擬第 60 秒喊 MINIMUM FUEL、第 120 秒喊 MAYDAY FUEL
///   --save-file=/some/save.json   存檔位置（預設 user://save.json）。自動化執行（--screenshots、--clicks）沒給這個就不能存檔，免得蓋掉玩家的存檔
///   --load                        直接載入存檔（--save-file 或預設位置），跳過開始畫面
///   --tips=on                     第一次碰到的提示：on 每則都講（不讀也不寫設定檔），off 不講。不給時，自動化執行不講，平常照設定檔
///   --clicks=240:CAL101;242:~0,-150;243:~0,0;250:CAL101:right
///                                 在模擬秒數注入滑鼠事件。目標是呼號（飛機顯示位置）、
///                                 @x,y（畫面座標）、~dx,dy（相對畫面中心）或 呼號+dx,dy（相對飛機，點選單用）；
///                                 tut = 教學提示框的第一個按鈕，tip = 第一次提示的「知道了」。可加 :right、:move，或 :down / :up（只按下 / 只放開左鍵，中間用 :move 拖曳）。選單項目在右鍵點擊處 +36, 36+20×順序（0 = 許可 ILS 進場）。
///   截圖與點擊的時間前面加 r（例如 r12）表示開局後的真實秒數：教學會暫停模擬，用模擬時間就永遠等不到。
/// </summary>
public partial class Main : Node2D
{
    private readonly GameClock _clock = new();
    private string[] _args = Array.Empty<string>();
    private DataCatalog _catalog = null!;
    private World? _world;
    private Node? _game;
    private StartScreen? _start;
    private SettingsScreen? _settings;
    private DisplaySettings _display = null!;
    private Queue<Trigger> _screenshots = new();
    private Queue<(Trigger At, string Target, string Kind)> _clicks = new();
    private (double AtSec, string Callsign)? _emergency;
    private (double MinimumFuelSec, double MaydaySec, string Callsign)? _fuel;
    private string? _goAround;
    private double _startedAt;
    private string _screenshotDir = "";
    private RadarScope _radar = null!;
    private TutorialOverlay? _overlay;
    private TipOverlay? _tips;
    private int _startScreenFrames;
    private string? _savePath;
    private Hud? _hud;

    public override void _Ready()
    {
        // 羅盤要追蹤游標掃過的路徑，不能讓同一幀的多個滑鼠移動被合併成一個跳躍。
        Input.UseAccumulatedInput = false;

        _args = OS.GetCmdlineUserArgs();
        _catalog = DataCatalog.LoadEmbedded();
        _display = new DisplaySettings { UiScaleOverride = Arg("--ui-scale=") };
        AddChild(_display);
        AddChild(new Redraw { Key = () => (_world, _world?.Tick, _world?.Issued.Count, _clock.Scale) });

        _screenshots = new Queue<Trigger>((Arg("--screenshots=") ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(Trigger.Parse));
        _clicks = new Queue<(Trigger, string, string)>((Arg("--clicks=") ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(c => c.Split(':'))
            .Select(p => (Trigger.Parse(p[0]), p[1], p.Length > 2 ? p[2] : "left")));
        _screenshotDir = Arg("--screenshot-dir=") ?? OS.GetUserDataDir();
        if (Arg("--emergency=")?.Split(':') is [var at, var callsign])
        {
            _emergency = (double.Parse(at, CultureInfo.InvariantCulture), callsign);
        }

        _goAround = Arg("--go-around=");
        if (Arg("--fuel=")?.Split(':') is [var times, var fuelCallsign] && times.Split(',') is [var minimumFuel, var mayday])
        {
            _fuel = (double.Parse(minimumFuel, CultureInfo.InvariantCulture), double.Parse(mayday, CultureInfo.InvariantCulture), fuelCallsign);
        }
        AssistSettings.RadioVoiceOverride = Arg("--voice=") is { } voice ? voice == "on"
            : _screenshots.Count > 0 || _clicks.Count > 0 ? false : null;
        _savePath = Arg("--save-file=") ?? (_screenshots.Count > 0 || _clicks.Count > 0 ? null : "user://save.json");

        if (Arg("--start-screen") is not null)
        {
            ShowStartScreen();
        }
        else if (Arg("--settings") is not null)
        {
            ShowSettings();
        }
        else if (Arg("--load") is not null)
        {
            LoadGame();
        }
        else if (Arg("--tutorial=") is { } lesson)
        {
            StartTutorial(int.Parse(lesson, CultureInfo.InvariantCulture) - 1);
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

    /// <summary>遊戲中打開設定頁：暫停，關掉後恢復原本的倍速（和看說明一樣）。蓋在最上層，最先收到輸入。</summary>
    private void ShowSettingsInGame()
    {
        double scale = _clock.Scale;
        _clock.Scale = 0;
        var game = _game;
        SettingsScreen? settings = null;
        settings = new SettingsScreen
        {
            Display = _display,
            Airlines = _catalog.Airlines.Values.ToList(),
            Overlay = true,
            OnBack = () => Callable.From(() =>
            {
                settings!.QueueFree();
                if (_game == game)
                {
                    _clock.Scale = scale;
                }
            }).CallDeferred(),
        };
        _game!.AddChild(settings);
    }

    private void ShowStartScreen() => ShowStartScreen(null);

    private void ShowStartScreen(string? message)
    {
        _settings?.QueueFree();
        _settings = null;
        _game?.QueueFree();
        _game = null;
        _world = null;
        SaveGame? saved = null;
        try
        {
            saved = ReadSave();
        }
        catch (Exception e)
        {
            GD.PrintErr($"save {_savePath}: {e.Message}");
            message ??= "存檔讀不了（檔案壞了或是舊版遊戲的格式），下次存檔會蓋掉它。";
        }

        _start = new StartScreen { AirportName = _catalog.Airports["ZKES"] is var a ? $"{a.Icao} {a.Name}" : "", Saved = saved, Message = message };
        _start.Chosen += level => StartGame(level);
        _start.ContinueChosen += () => Callable.From(LoadGame).CallDeferred();
        _start.TutorialChosen += StartTutorial;
        _start.SettingsChosen += () => Callable.From(ShowSettings).CallDeferred();
        AddChild(_start);
    }

    private void ShowSettings()
    {
        _start?.QueueFree();
        _start = null;
        _settings = new SettingsScreen
        {
            Display = _display,
            Airlines = _catalog.Airlines.Values.ToList(),
            OnBack = () => Callable.From(ShowStartScreen).CallDeferred(),
        };
        AddChild(_settings);
    }

    /// <summary>level 為 null 時用固定情境（除錯與截圖驗證用）。</summary>
    private void StartGame(TrafficLevel? level)
    {
        // 自動化執行（截圖、注入點擊）不吃玩家的設定，結果只由參數決定，和語音開關一樣。
        bool automated = _screenshots.Count > 0 || _clicks.Count > 0;
        var mistakes = _catalog.Pilot.WithMistakes(automated ? 1 : AssistSettings.PilotMistakes);
        var pilot = mistakes with
        {
            ReadbackErrorChancePerItem = Number("--readback-error=") ?? mistakes.ReadbackErrorChancePerItem,
            SayAgainChance = Number("--say-again=") ?? mistakes.SayAgainChance,
            NoResponseChance = Number("--no-response=") ?? mistakes.NoResponseChance,
        };
        int seed = (int?)Number("--seed=") ?? Random.Shared.Next();
        GD.Print($"seed {seed}, pilot mistakes: readback error {pilot.ReadbackErrorChancePerItem:0.###}/item, say again {pilot.SayAgainChance:0.###}, no response {pilot.NoResponseChance:0.###}");
        var world = level is { } l
            ? World.WithTraffic(_catalog, "ZKES", l, seed, pilot)
            : World.FromScenario(_catalog, Arg("--scenario=") ?? "demo", seed, pilot);
        // 除錯參數（緊急、油量、重飛）不是玩家的輸入，存檔重播不會重做，這種局不給存。
        bool saveable = level is not null && Arg("--emergency=") is null && Arg("--fuel=") is null && Arg("--go-around=") is null;
        BuildGame(world, null, saveable);
        AddTips(world, null, automated);
    }

    /// <summary>
    /// 第一次碰到的提示。自動化執行預設不開（會暫停模擬，用模擬時間的觸發就等不到）；--tips=on 時每則都講、不寫回設定檔。
    /// 載入的存檔只講載入之後發生的事。
    /// </summary>
    private void AddTips(World world, World? resumed, bool automated)
    {
        bool? tips = Arg("--tips=") is { } t ? t == "on" : null;
        if (tips ?? !automated)
        {
            var seen = tips is null ? AssistSettings.SeenTips : Array.Empty<Tip>();
            _tips = new TipOverlay
            {
                World = world,
                Clock = _clock,
                Watcher = resumed is null ? new TipWatcher(seen) : new TipWatcher(seen, resumed),
                OnSeen = tips is null ? AssistSettings.MarkTipSeen : null,
            };
            _game!.AddChild(_tips); // 最後加入：按鈕最先收到點擊
        }
    }

    private SaveGame? ReadSave() =>
        _savePath is not null && FileAccess.FileExists(_savePath) ? SaveGame.FromJson(FileAccess.GetFileAsString(_savePath)) : null;

    /// <summary>載入存檔：從頭重播到存檔那一步，先暫停讓玩家看清楚局面再繼續。</summary>
    private void LoadGame()
    {
        LoadedGame loaded;
        try
        {
            var save = ReadSave() ?? throw new System.IO.FileNotFoundException(_savePath ?? "no save path");
            ulong started = Time.GetTicksMsec();
            loaded = World.Load(_catalog, save);
            GD.Print($"loaded {_savePath} in {Time.GetTicksMsec() - started} ms: {save.Commands.Count} commands, diverged {loaded.Diverged}, fingerprint {loaded.World.Fingerprint()}");
        }
        catch (Exception e)
        {
            GD.PrintErr($"load {_savePath}: {e}");
            ShowStartScreen("存檔讀不了（檔案壞了或是舊版遊戲的格式）。");
            return;
        }

        var world = loaded.World;
        BuildGame(world, null, saveable: true);
        _clock.Scale = 0;
        _hud!.Notice(loaded.Diverged
            ? "這個存檔是舊版遊戲存的：重播出來的局面和存檔時不完全一樣"
            : $"已載入存檔（{Clock(world.TimeSeconds)}），按繼續開始", loaded.Diverged ? 20 : 8);
        AddTips(world, world, _screenshots.Count > 0 || _clicks.Count > 0);
    }

    /// <summary>存這一局（只有一個存檔位置，會蓋掉上一個）。</summary>
    private void SaveCurrentGame()
    {
        if (_world is null || _savePath is null)
        {
            return;
        }

        var save = _world.Save();
        using (var file = FileAccess.Open(_savePath, FileAccess.ModeFlags.Write))
        {
            if (file is null)
            {
                GD.PrintErr($"save {_savePath}: {FileAccess.GetOpenError()}");
                _hud?.Notice($"存檔失敗：{FileAccess.GetOpenError()}", 10);
                return;
            }

            file.StoreString(save.ToJson());
        }

        GD.Print($"saved {_savePath}: {save.Commands.Count} commands, fingerprint {save.Fingerprint}");
        _hud?.Notice($"已存檔（{Clock(save.TimeSeconds)}）");
    }

    private static string Clock(double seconds) => TimeSpan.FromSeconds(seconds) is var t ? $"{(int)t.TotalHours:0}:{t.Minutes:00}:{t.Seconds:00}" : "";

    private void StartTutorial(int index)
    {
        var run = new TutorialRun(Tutorials.All[index], _catalog);
        BuildGame(run.World, run);
        _overlay = new TutorialOverlay
        {
            Run = run,
            Clock = _clock,
            LessonNumber = index + 1,
            // 從提示框的按鈕觸發：要等這一幀的輸入處理完，再拆掉整個畫面。
            OnRestart = () => Callable.From(() => StartTutorial(index)).CallDeferred(),
            OnNextLesson = index + 1 < Tutorials.All.Count ? () => Callable.From(() => StartTutorial(index + 1)).CallDeferred() : null,
            OnQuit = () => Callable.From(ShowStartScreen).CallDeferred(),
        };
        _game!.AddChild(_overlay); // 最後加入：按鈕最先收到點擊
    }

    private void BuildGame(World world, TutorialRun? tutorial, bool saveable = false)
    {
        _start?.QueueFree();
        _start = null;
        _game?.QueueFree();
        _overlay = null;
        _tips = null;
        _world = world;
        _clock.Scale = Number("--sim-speed=") ?? 1;
        _startedAt = Time.GetTicksMsec() / 1000.0;

        var panel = new CommandPanel { World = world, Tutorial = tutorial };
        var menu = new CommandMenu { World = world, Tutorial = tutorial };
        _radar = new RadarScope { World = world, Panel = panel, Tutorial = tutorial };
        void AircraftClicked(string callsign, MouseButton button, Vector2 at)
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
        }

        _radar.AircraftClicked += AircraftClicked;

        // 到場進度條和雷達上的飛機是同一架：點哪裡都一樣。
        var arrivals = new ArrivalBay { World = world, Tutorial = tutorial, Radar = _radar };
        arrivals.StripClicked += AircraftClicked;
        _radar.Arrivals = arrivals;

        // 地面上的離場飛機只在進度條上，沒有面板可用：左右鍵都開選單。
        var strips = new StripBay { World = world, Tutorial = tutorial };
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
        _game.AddChild(new RadioVoice { World = world, Clock = _clock });
        _game.AddChild(new ProfileView { World = world, Tutorial = tutorial });
        _game.AddChild(strips); // 在雷達之後：進度條蓋在地圖上，點擊先給進度條
        _game.AddChild(arrivals);
        _game.AddChild(new RadioPopups { World = world, Clock = _clock, Radar = _radar, Strips = strips }); // 面板之下：開面板時不擋羅盤
        _game.AddChild(new PenaltyMarks { World = world, Radar = _radar }); // 對話框之上：扣分不被蓋住
        _game.AddChild(panel); // 在雷達之後：先收到輸入，也畫在上層
        _hud = new Hud
        {
            World = world,
            Clock = _clock,
            OnQuit = ShowStartScreen,
            OnSettings = () => Callable.From(ShowSettingsInGame).CallDeferred(),
            OnSave = saveable && _savePath is not null ? SaveCurrentGame : null,
        };
        _game.AddChild(_hud); // 再之後：面板開著時仍可按暫停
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
        }
        else
        {
            _world.Advance(delta * _clock.Scale);
        }

        if (_world is not null && _emergency is var (emergencyAt, emergencyCallsign) && _world.TimeSeconds >= emergencyAt)
        {
            _emergency = null;
            _world.DeclareEmergency(emergencyCallsign, EmergencyReason.SmokeInCabin);
        }

        if (_world is not null && _fuel is var (minimumFuelSec, maydaySec, fuelCs) && _world.Aircraft.Any(a => a.Callsign == fuelCs))
        {
            _fuel = null;
            _world.SetFuel(fuelCs, minimumFuelSec, maydaySec);
        }

        if (_world is not null && _goAround is { } goAroundCs && _world.Aircraft.Any(a => a.Callsign == goAroundCs))
        {
            _goAround = null;
            _world.PlanGoAround(goAroundCs, RandomGoAroundReason.Windshear);
        }

        // 開始畫面、設定頁沒有模擬時間：只有 r 開頭的真實秒數會觸發。
        double sim = _world?.TimeSeconds ?? 0;
        double real = Time.GetTicksMsec() / 1000.0 - _startedAt;
        while (_clicks.TryPeek(out var click) && click.At.Due(sim, real))
        {
            _clicks.Dequeue();
            InjectClick(click.Target, click.Kind);
        }

        if (_screenshots.TryPeek(out var at) && at.Due(sim, real))
        {
            _screenshots.Dequeue();
            SaveScreenshot($"{_screenshotDir}/{(at.Real ? "r" : "t")}{(int)at.Seconds:0000}.png");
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
            _ when target == "tut" => _overlay?.FirstButtonCenter,
            _ when target == "tip" => _tips?.ButtonCenter,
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
        if (kind != "up")
        {
            Input.ParseInputEvent(new InputEventMouseButton { Position = window, GlobalPosition = window, ButtonIndex = button, Pressed = true });
        }

        if (kind != "down")
        {
            Input.ParseInputEvent(new InputEventMouseButton { Position = window, GlobalPosition = window, ButtonIndex = button, Pressed = false });
        }
    }

    private static Vector2 Point(string xy)
    {
        var parts = xy.Split(',').Select(v => float.Parse(v, CultureInfo.InvariantCulture)).ToArray();
        return new Vector2(parts[0], parts[1]);
    }

    /// <summary>除錯觸發時間：模擬秒數，或加 r 前綴的開局後真實秒數。</summary>
    private readonly record struct Trigger(double Seconds, bool Real)
    {
        public static Trigger Parse(string text) => text.StartsWith('r')
            ? new Trigger(double.Parse(text[1..], CultureInfo.InvariantCulture), true)
            : new Trigger(double.Parse(text, CultureInfo.InvariantCulture), false);

        public bool Due(double simSeconds, double realSeconds) => (Real ? realSeconds : simSeconds) >= Seconds;
    }

    private double? Number(string prefix) =>
        Arg(prefix) is { } s ? double.Parse(s, CultureInfo.InvariantCulture) : null;

    private string? Arg(string prefix) =>
        _args.FirstOrDefault(a => a.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..];
}
