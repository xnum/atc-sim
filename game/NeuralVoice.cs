using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using PiperPhonemize;
using SherpaOnnx;

namespace AtcSim.Game;

/// <summary>
/// 神經網路語音：Piper libritts_r medium（904 個說話者），用 sherpa-onnx 在本機合成，比即時快約 50 倍。
/// 模型由 tools/fetch-voice.sh 下載到 repo 根目錄的 voices/（不進 git、不在 res:// 裡）；沒有模型或載入失敗就是 null，遊戲改用系統語音。
/// 模型只載入一次、所有 RadioVoice 共用（教學重來會重建節點）。espeak 是全域狀態：音素轉換和合成都在同一個鎖裡做。
/// </summary>
public sealed class NeuralVoice
{
    private const string Package = "vits-piper-en_US-libritts_r-medium";
    private static Task<NeuralVoice?>? _loading;

    private readonly OfflineTts _tts;
    private readonly object _gate = new();

    private NeuralVoice(OfflineTts tts) => _tts = tts;

    public sealed record Pcm(float[] Samples, int Rate)
    {
        public double Seconds => Samples.Length / (double)Rate;
    }

    /// <summary>在背景載入（只在主執行緒呼叫）。</summary>
    public static Task<NeuralVoice?> Load()
    {
        if (_loading is null)
        {
            string dir = Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "..", "voices", Package));
            // piper-phonemize 套件把 espeak-ng-data 放在組件旁邊。espeak 的路徑有長度上限，太長會默默改找 /usr/share 而失敗。
            string espeak = Path.Combine(AppContext.BaseDirectory, "espeak-ng-data");
            _loading = Task.Run(() => Create(dir, espeak));
        }

        return _loading;
    }

    private static NeuralVoice? Create(string dir, string espeak)
    {
        string model = Path.Combine(dir, "en_US-libritts_r-medium.onnx");
        if (!File.Exists(model))
        {
            GD.Print($"voice: no neural voice model at {dir} (run tools/fetch-voice.sh); using the system voice");
            return null;
        }

        try
        {
            if (PiperPhonemizeApi.Initialize(espeak) < 0)
            {
                GD.PushWarning($"voice: espeak-ng-data not usable at {espeak}; using the system voice");
                return null;
            }

            var config = new OfflineTtsConfig();
            config.Model.Vits.Model = model;
            config.Model.Vits.Tokens = Path.Combine(dir, "tokens.txt");
            config.Model.NumThreads = 2;
            config.Model.Provider = "cpu";
            var voice = new NeuralVoice(new OfflineTts(config));
            GD.Print($"voice: neural voice loaded ({voice._tts.NumSpeakers} speakers)");
            return voice;
        }
        catch (Exception e)
        {
            // 原生函式庫找不到之類：不能讓遊戲當掉，改用系統語音。
            GD.PushWarning($"voice: neural voice failed to load ({e.GetType().Name}: {e.Message}); using the system voice");
            return null;
        }
    }

    /// <summary>合成一句；lengthScale 大於 1 念得慢。音素轉換失敗回 null。可以從任何執行緒呼叫，同時只合成一句。</summary>
    public Pcm? Synthesize(string text, int speaker, double lengthScale)
    {
        lock (_gate)
        {
            int[][] phonemes;
            using (var result = PiperPhonemizeApi.Text(text, "en-us"))
            {
                if (result is null)
                {
                    return null;
                }

                phonemes = Enumerable.Range(0, result.NumSentences)
                    .Select(i => (result.GetPhonemesAsString(i) ?? "").Select(c => (int)c).ToArray())
                    .ToArray();
            }

            var config = new OfflineTtsGenerationConfig { Sid = speaker, Speed = (float)(1 / lengthScale), PhonemeCodepoints = phonemes };
            var audio = _tts.GenerateWithConfig("", config, null);
            return audio.Samples.Length == 0 ? null : new Pcm(audio.Samples, audio.SampleRate);
        }
    }
}
