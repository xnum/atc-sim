using System;
using System.Collections.Generic;
using System.Linq;
using AtcSim.Sim;
using Godot;

namespace AtcSim.Game;

/// <summary>
/// 管制輔助的開關，存在 user://settings.cfg。預設都開啟，想要寫實的玩家自己關掉；教學時一律顯示。
/// <list type="bullet">
/// <item>高度輔助：延長線刻度旁標出下滑道高度，以及右下角的下滑道剖面。</item>
/// <item>高度圈：依離機場的距離把地圖塗成幾圈，標出大約該在的高度。</item>
/// <item>截獲區：localizer 訊號範圍塗成扇形，飛機在裡面、朝跑道飛、已許可進場才會截獲。</item>
/// <item>間隔標記：飛機外的隔離圈（兩圈相碰 = 3 海浬），以及五邊上前機後方的間隔標記。</item>
/// </list>
/// 語音（無線電念出來）也存在這裡，放在 [audio]：它不是管制輔助，只是同一個存設定的地方。
/// </summary>
public static class AssistSettings
{
    private const string Path = "user://settings.cfg";
    private static readonly Dictionary<string, bool> Cache = new();

    public static bool AltitudeAssist
    {
        get => Get("altitude");
        set => Set("altitude", value);
    }

    public static bool AltitudeRings
    {
        get => Get("altitude_rings");
        set => Set("altitude_rings", value);
    }

    public static bool LocalizerSector
    {
        get => Get("localizer_sector");
        set => Set("localizer_sector", value);
    }

    public static bool SpacingAids
    {
        get => Get("spacing");
        set => Set("spacing", value);
    }

    /// <summary>把無線電通話用系統語音念出來。預設開啟；<see cref="RadioVoiceOverride"/> 有值時以它為準。</summary>
    public static bool RadioVoice
    {
        get => RadioVoiceOverride ?? Get("radio_voice", "audio");
        set
        {
            RadioVoiceOverride = null;
            Set("radio_voice", value, "audio");
        }
    }

    /// <summary>啟動參數暫時覆寫語音開關，不寫回設定檔；玩家在 HUD 切換後就失效。</summary>
    public static bool? RadioVoiceOverride { get; set; }

    /// <summary>飛行員失誤的多寡：0 不會、1 偶爾（預設，照 data/pilot.json）、2 常常（機率加倍）。開新局時套用；教學一律不會。</summary>
    public static int PilotMistakes
    {
        get
        {
            if (_pilotMistakes is null)
            {
                var config = new ConfigFile();
                config.Load(Path);
                int value = config.GetValue("game", "pilot_mistakes", 1).AsInt32();
                _pilotMistakes = value is >= 0 and <= 2 ? value : 1;
            }

            return _pilotMistakes.Value;
        }
        set
        {
            _pilotMistakes = value;
            var config = new ConfigFile();
            config.Load(Path);
            config.SetValue("game", "pilot_mistakes", value);
            config.Save(Path);
        }
    }

    /// <summary>正式遊戲裡講過的第一次提示（[tips]），下一局不再講。設定頁每一幀都問，所以記在記憶體裡。</summary>
    public static IReadOnlyCollection<Tip> SeenTips
    {
        get
        {
            if (_seenTips is null)
            {
                var config = new ConfigFile();
                config.Load(Path);
                _seenTips = Enum.GetValues<Tip>().Where(t => config.GetValue("tips", t.ToString(), false).AsBool()).ToHashSet();
            }

            return _seenTips;
        }
    }

    public static void MarkTipSeen(Tip tip)
    {
        _seenTips = null;
        var config = new ConfigFile();
        config.Load(Path);
        config.SetValue("tips", tip.ToString(), true);
        config.Save(Path);
    }

    /// <summary>設定頁的「重看提示」：忘了某則在講什麼，清掉之後下一局再碰到時會重新講。</summary>
    public static void ForgetSeenTips()
    {
        _seenTips = null;
        var config = new ConfigFile();
        config.Load(Path);
        if (config.HasSection("tips"))
        {
            config.EraseSection("tips");
            config.Save(Path);
        }
    }

    private static HashSet<Tip>? _seenTips;

    private static int? _pilotMistakes;

    private static bool Get(string key, string section = "assist")
    {
        if (!Cache.TryGetValue(key, out bool value))
        {
            var config = new ConfigFile();
            value = config.Load(Path) != Error.Ok || config.GetValue(section, key, true).AsBool();
            Cache[key] = value;
        }

        return value;
    }

    private static void Set(string key, bool value, string section = "assist")
    {
        Cache[key] = value;
        var config = new ConfigFile();
        config.Load(Path);
        config.SetValue(section, key, value);
        config.Save(Path);
    }
}
