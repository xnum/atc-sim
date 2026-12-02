using Godot;

namespace AtcSim.Game;

/// <summary>
/// 管制輔助的開關，存在 user://settings.cfg。目前只有一項「高度輔助」：延長線刻度旁標出下滑道高度，
/// 以及右下角的下滑道剖面。預設開啟，想要寫實的玩家自己關掉；教學時一律顯示。
/// </summary>
public static class AssistSettings
{
    private const string Path = "user://settings.cfg";
    private static bool? _altitudeAssist;

    public static bool AltitudeAssist
    {
        get
        {
            if (_altitudeAssist is null)
            {
                var config = new ConfigFile();
                _altitudeAssist = config.Load(Path) != Error.Ok || config.GetValue("assist", "altitude", true).AsBool();
            }

            return _altitudeAssist.Value;
        }
        set
        {
            _altitudeAssist = value;
            var config = new ConfigFile();
            config.Load(Path);
            config.SetValue("assist", "altitude", value);
            config.Save(Path);
        }
    }
}
