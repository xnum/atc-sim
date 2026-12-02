using Godot;

namespace AtcSim.Game;

/// <summary>
/// 管制輔助的開關，存在 user://settings.cfg。目前只有一項：延長線刻度旁標出下滑道高度。
/// 預設開啟，想要寫實的玩家自己關掉；教學時一律顯示。
/// </summary>
public static class AssistSettings
{
    private const string Path = "user://settings.cfg";
    private static bool? _glidepathLabels;

    public static bool GlidepathLabels
    {
        get
        {
            if (_glidepathLabels is null)
            {
                var config = new ConfigFile();
                _glidepathLabels = config.Load(Path) != Error.Ok || config.GetValue("assist", "glidepath_labels", true).AsBool();
            }

            return _glidepathLabels.Value;
        }
        set
        {
            _glidepathLabels = value;
            var config = new ConfigFile();
            config.Load(Path);
            config.SetValue("assist", "glidepath_labels", value);
            config.Save(Path);
        }
    }
}
