using System.Collections.Generic;
using Godot;

namespace AtcSim.Game;

/// <summary>
/// 管制輔助的開關，存在 user://settings.cfg。預設都開啟，想要寫實的玩家自己關掉；教學時一律顯示。
/// <list type="bullet">
/// <item>高度輔助：延長線刻度旁標出下滑道高度，以及右下角的下滑道剖面。</item>
/// <item>高度圈：依離機場的距離把地圖塗成幾圈，標出大約該在的高度。</item>
/// <item>截獲區：localizer 訊號範圍塗成扇形，飛機在裡面、朝跑道飛、已許可進場才會截獲。</item>
/// </list>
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

    private static bool Get(string key)
    {
        if (!Cache.TryGetValue(key, out bool value))
        {
            var config = new ConfigFile();
            value = config.Load(Path) != Error.Ok || config.GetValue("assist", key, true).AsBool();
            Cache[key] = value;
        }

        return value;
    }

    private static void Set(string key, bool value)
    {
        Cache[key] = value;
        var config = new ConfigFile();
        config.Load(Path);
        config.SetValue("assist", key, value);
        config.Save(Path);
    }
}
