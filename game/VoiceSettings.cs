using System.Collections.Generic;
using System.Linq;
using AtcSim.Sim;
using Godot;

namespace AtcSim.Game;

/// <summary>
/// 神經網路語音的聲音選擇，存在 user://settings.cfg 的 [audio]：管制員用哪個說話者、飛行員不用哪些說話者。
/// 在設定頁試聽後挑；遊戲每句話都重新讀，改了下一句就生效。
/// </summary>
public static class VoiceSettings
{
    private const string Path = "user://settings.cfg";
    private static int? _controller;
    private static HashSet<int>? _excluded;

    public static int ControllerSpeaker
    {
        get
        {
            if (_controller is null)
            {
                var config = Load();
                int value = config.GetValue("audio", "controller_speaker", RadioVoicePlan.DefaultControllerSpeaker).AsInt32();
                _controller = value is >= 0 and < RadioVoicePlan.Speakers ? value : RadioVoicePlan.DefaultControllerSpeaker;
            }

            return _controller.Value;
        }
        set
        {
            _controller = value;
            Save("controller_speaker", value);
        }
    }

    /// <summary>玩家聽過、覺得不像無線電上的人而排除的說話者，飛行員不會分到。</summary>
    public static IReadOnlySet<int> ExcludedSpeakers => _excluded ??= Load().GetValue("audio", "excluded_speakers", new int[0]).AsInt32Array().ToHashSet();

    public static void Exclude(int speaker)
    {
        var excluded = (HashSet<int>)ExcludedSpeakers;
        excluded.Add(speaker);
        Save("excluded_speakers", excluded.Order().ToArray());
    }

    public static void ClearExcluded()
    {
        _excluded = new HashSet<int>();
        Save("excluded_speakers", new int[0]);
    }

    public static int PilotSpeaker(string callsign) => RadioVoicePlan.PilotSpeaker(callsign, ControllerSpeaker, ExcludedSpeakers);

    private static ConfigFile Load()
    {
        var config = new ConfigFile();
        config.Load(Path);
        return config;
    }

    private static void Save(string key, Variant value)
    {
        var config = Load();
        config.SetValue("audio", key, value);
        config.Save(Path);
    }
}
