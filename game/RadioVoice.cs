using System;
using System.Collections.Generic;
using System.Linq;
using AtcSim.Sim;
using Godot;

namespace AtcSim.Game;

/// <summary>
/// 把無線電通話念出來。有神經網路語音模型（<see cref="NeuralVoice"/>，見 RadioVoice.Neural.cs）就用它，加無線電效果；
/// 沒有就用作業系統內建的語音（Godot 的 DisplayServer TTS，macOS 走系統語音，不用下載，沒有無線電效果）。
/// 只念字幕上同一句話，不帶任何畫面上沒有的資訊：靜音照樣能玩。
///
/// 規則（也寫在 docs/design.md）：
/// <list type="bullet">
/// <item>管制員固定一個聲音；飛行員依呼號穩定挑一個聲音（系統語音另加音高），不同飛機聽起來不同。</item>
/// <item>語速對上這句話占頻率的時間（已乘上模擬倍速）。</item>
/// <item>一句念完才念下一句，不打斷：頻率上換下一句時，上一句還沒念完就讓下一句等（2026-12-06 使用者回報報到念到一半被切掉）。</item>
/// <item>念不過來就不念這句：系統語音是最快也超過占用時間 <see cref="Overrun"/> 倍，或已經有一句在等；
/// 神經網路語音是晚太多才念得完（<see cref="RadioVoicePlan.MaxLagSec"/>）。</item>
/// <item>倍速超過 <see cref="MaxVoicedScale"/>（4×）整個不念：怎麼壓都念不完，跳著念聽起來像壞掉（2026-12-06 使用者決定）。</item>
/// <item>暫停時語音跟著暫停，恢復後接著念。</item>
/// </list>
/// 沒有語音功能的環境（--headless、沒有模型也沒有英文系統語音）整個節點不動作。
/// </summary>
public partial class RadioVoice : Node
{
    // 實測 macOS AVSpeechSynthesizer（2026-12-02，Samantha、Daniel、Karen）：Godot 的 rate 參數 → 念同一句的時間，以 rate 1.5 為 1。
    // rate 大於 1 時 Godot 把 1–10 線性對到系統的預設–最快語速，實際語速不是線性；各語音的曲線形狀相同，只差一個倍數。
    // rate 1.0 不放進來：Godot 這時不設定語速，實測時間忽長忽短。
    private static readonly (float Rate, double Time)[] RateCurve =
    {
        (1.5f, 1.000), (2f, 0.869), (2.5f, 0.789), (3f, 0.708), (4f, 0.577), (5.5f, 0.455), (7f, 0.404), (10f, 0.284),
    };

    /// <summary>還沒量過的語音，在 rate 1.5 每個字幾秒（起始值取自精簡語音 Daniel、Samantha 在 rate 1.6–2.7 的實測，扣掉固定時間後換算）。之後依每句實際念完的時間修正。</summary>
    private const double DefaultSecPerWord = 0.36;

    /// <summary>
    /// 每句和字數無關的固定時間（開口前的延遲、逗號的停頓）。實測（2026-12-02，Daniel、Samantha 精簡語音）同一語速下
    /// 6 個字和 11–15 個字的句子，差出來的時間換算約 0.6–0.8 秒。原本把它平均攤到每個字，短句校準完長句就念太快（只用掉目標的八成）。
    /// </summary>
    private const double FixedSec = 0.6;

    /// <summary>最快的語速念完仍超過占用時間這個倍數，就不念：念不完，後面的句子會越拖越晚。</summary>
    private const double Overrun = 1.25;

    /// <summary>
    /// 倍速超過這個就不念（2026-12-06 使用者：「四倍就乾脆全都不講 不然顯得很 buggy」）。
    /// 4× 每句要念快約 4.4 倍，最快只到 2.22 倍（<see cref="RadioVoicePlan.MaxTempo"/>），會跳掉大半。
    /// 切到 4× 時正在念的那句念完（不切斷），排著的不念。
    /// </summary>
    private const double MaxVoicedScale = 2;

    /// <summary>
    /// 語音 callback 是全域的，只有一個節點能接。教學重來時舊節點在幀尾才離開，那時新節點已經註冊好了，
    /// 舊節點不能把新節點的 callback 清掉。
    /// </summary>
    private static RadioVoice? _callbackOwner;

    private readonly Dictionary<string, double> _secPerWord = new();
    private readonly Dictionary<long, Utterance> _utterances = new();
    private bool _system;
    private string _controllerVoice = "";
    private string[] _pilotVoices = Array.Empty<string>();
    private RadioMessage? _last;
    private bool _paused;
    private bool _enabled;
    private bool _tooFast;
    private long _nextId = 1;

    public World World { get; init; } = null!;
    public GameClock Clock { get; init; } = null!;

    public override void _Ready()
    {
        _enabled = AssistSettings.RadioVoice;
        _last = World.OnFrequency; // 開局時已經在講的那句不從中間開始念
        ReadyNeural();
        ReadySystem();
    }

    private void ReadySystem()
    {
        if (!DisplayServer.HasFeature(DisplayServer.Feature.TextToSpeech))
        {
            return;
        }

        var english = DisplayServer.TtsGetVoices()
            .Where(v => v["language"].AsString().StartsWith("en", StringComparison.Ordinal))
            .Select(v => v["id"].AsString())
            .Distinct()
            .ToList();
        // macOS 另外有 Bubbles、Zarvox 之類的特效聲（com.apple.speech.synthesis.voice.*）和 Grandma 一類的 Eloquence 聲，
        // 不像無線電上的人。只用一般語音（含 Siri 語音）；其他平台沒有這些前綴，就用全部英文語音。
        var voices = english.Where(id => id.StartsWith("com.apple.voice.", StringComparison.Ordinal)
            || id.StartsWith("com.apple.ttsbundle.", StringComparison.Ordinal)).ToList();
        if (voices.Count == 0)
        {
            voices = english;
        }

        if (voices.Count == 0)
        {
            return;
        }

        // 精簡語音很機械（2026-12-02 試聽），只用最好的幾個：依品質排，至少留三個（管制員一個、飛行員兩個以上），
        // 同一品質整組一起留。玩家在系統設定下載 Premium / Enhanced 語音後就自動改用。管制員用排第一的。
        var ranked = voices.OrderByDescending(Quality).ThenBy(id => id, StringComparer.Ordinal).ToList();
        int floor = Quality(ranked[Math.Min(2, ranked.Count - 1)]);
        voices = ranked.Where(id => Quality(id) >= floor).ToList();
        _controllerVoice = voices[0];
        _pilotVoices = voices.Count > 1 ? voices.Skip(1).ToArray() : voices.ToArray();
        _system = true;
        Log($"system voice: controller {_controllerVoice}, pilots {string.Join(" ", _pilotVoices)}");
        _callbackOwner = this;
        DisplayServer.TtsSetUtteranceCallback(DisplayServer.TtsUtteranceEvent.Ended, Callable.From<long>(OnEnded));
        DisplayServer.TtsSetUtteranceCallback(DisplayServer.TtsUtteranceEvent.Canceled, Callable.From<long>(id => _utterances.Remove(id)));
    }

    public override void _ExitTree()
    {
        StopNeural();
        if (_callbackOwner != this)
        {
            return;
        }

        _callbackOwner = null;
        DisplayServer.TtsStop();
        DisplayServer.TtsSetUtteranceCallback(DisplayServer.TtsUtteranceEvent.Ended, new Callable());
        DisplayServer.TtsSetUtteranceCallback(DisplayServer.TtsUtteranceEvent.Canceled, new Callable());
    }

    public override void _Process(double delta)
    {
        if (!_system && _neural is null)
        {
            return;
        }

        bool enabled = AssistSettings.RadioVoice;
        if (enabled != _enabled)
        {
            _enabled = enabled;
            if (!enabled)
            {
                StopNeural();
                if (_system)
                {
                    DisplayServer.TtsStop();
                }
            }
        }

        bool paused = Clock.Scale == 0;
        if (paused != _paused)
        {
            _paused = paused;
            PauseNeural(paused);
            if (_system && paused)
            {
                DisplayServer.TtsPause();
                foreach (var u in _utterances.Values)
                {
                    u.Paused = true; // 念的時間含暫停，不能拿來校準語速
                }
            }
            else if (_system)
            {
                DisplayServer.TtsResume();
            }
        }

        bool tooFast = Clock.Scale > MaxVoicedScale;
        if (tooFast != _tooFast)
        {
            _tooFast = tooFast;
            if (tooFast)
            {
                DropQueuedNeural();
            }
        }

        ProcessNeural();
        var message = World.OnFrequency;
        if (paused || message is null || ReferenceEquals(message, _last))
        {
            return;
        }

        _last = message;
        if (!enabled || tooFast)
        {
            return;
        }

        // 模型還在載入（開局頭一秒）或載入失敗，就用系統語音。
        if (Neural is { } neural)
        {
            SpeakNeural(neural, message);
        }
        else if (_system)
        {
            Speak(message);
        }
    }

    private void Speak(RadioMessage message)
    {
        string text = RadioSpeech.Spoken(message.Text);
        int words = text.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries).Length;
        double seconds = message.DurationTicks * World.TickSeconds / Clock.Scale;
        uint hash = Hash(message.Callsign);
        bool pilot = message.Speaker == Speaker.Pilot;
        string voice = pilot ? _pilotVoices[hash % _pilotVoices.Length] : _controllerVoice;
        float pitch = pilot ? 0.9f + (hash / 7 % 21) / 100f : 1f;

        // 需要的時間是 rate 1.5 時的幾倍，查實測曲線換回 rate。
        double needed = words == 0 ? 0 : (seconds - FixedSec) / (words * _secPerWord.GetValueOrDefault(voice, DefaultSecPerWord));
        if (needed * Overrun < RateCurve[^1].Time)
        {
            Log($"skip {message.Callsign}: {seconds:F1}s is too short for {words} words");
            return;
        }

        // 一句在念、一句在等，再來的就不念：聲音已經落後字幕一整句。
        if (_utterances.Count >= 2)
        {
            Log($"skip {message.Callsign}: two lines are still being read");
            return;
        }

        float rate = RateFor(needed);
        long id = _nextId++;
        // 排在別句後面的，念的時間含等待，不能拿來校準語速（和暫停過的一樣）。
        _utterances[id] = new Utterance(voice, words, rate, seconds, Time.GetTicksMsec()) { Paused = _utterances.Count > 0 };
        DisplayServer.TtsSpeak(text, voice, volume: Math.Min(100, VoiceSettings.Volume), pitch: pitch, rate: rate, utteranceId: id, interrupt: false);
        Log($"speak #{id} {message.Callsign} {voice} rate {rate:F2} pitch {pitch:F2} target {seconds:F1}s: {text}");
    }

    /// <summary>念完的句子用實際時間修正這個語音的語速估計，下一句就更準。</summary>
    private void OnEnded(long id)
    {
        if (!_utterances.Remove(id, out var u))
        {
            return;
        }

        double actual = (Time.GetTicksMsec() - u.StartedMsec) / 1000.0;
        Log($"ended #{id} {actual:F1}s (target {u.TargetSeconds:F1}s)");
        if (!u.Paused)
        {
            double measured = Math.Max(0.05, actual - FixedSec) / (u.Words * Interpolate(u.Rate));
            _secPerWord[u.Voice] = (_secPerWord.GetValueOrDefault(u.Voice, DefaultSecPerWord) + measured) / 2;
        }
    }

    /// <summary>macOS 語音 id 裡的品質等級；其他平台沒有，一律同級。</summary>
    private static int Quality(string id) =>
        id.Contains(".premium.", StringComparison.Ordinal) ? 3
        : id.Contains(".enhanced.", StringComparison.Ordinal) || id.Contains("siri", StringComparison.OrdinalIgnoreCase) ? 2
        : id.Contains(".super-compact.", StringComparison.Ordinal) ? 0
        : 1;

    /// <summary>曲線上時間為 time 的 rate；比最慢還慢就用最慢，比最快還快就用最快。</summary>
    private static float RateFor(double time)
    {
        if (time >= RateCurve[0].Time)
        {
            return RateCurve[0].Rate;
        }

        for (int i = 1; i < RateCurve.Length; i++)
        {
            var (r0, t0) = RateCurve[i - 1];
            var (r1, t1) = RateCurve[i];
            if (time >= t1)
            {
                return (float)(r0 + (r1 - r0) * (t0 - time) / (t0 - t1));
            }
        }

        return RateCurve[^1].Rate;
    }

    /// <summary>rate 對應的時間（RateFor 的反函數）。</summary>
    private static double Interpolate(float rate)
    {
        for (int i = 1; i < RateCurve.Length; i++)
        {
            var (r0, t0) = RateCurve[i - 1];
            var (r1, t1) = RateCurve[i];
            if (rate <= r1)
            {
                return t0 + (t1 - t0) * (rate - r0) / (r1 - r0);
            }
        }

        return RateCurve[^1].Time;
    }

    /// <summary>固定的字串雜湊（FNV-1a）：string.GetHashCode 每次啟動都不同，同一架飛機的聲音不能變。</summary>
    private static uint Hash(string s)
    {
        uint h = 2166136261;
        foreach (char c in s)
        {
            h = (h ^ c) * 16777619;
        }

        return h;
    }

    private static void Log(string text)
    {
        if (OS.IsStdOutVerbose())
        {
            GD.Print("voice: " + text);
        }
    }

    private sealed class Utterance(string voice, int words, float rate, double targetSeconds, ulong startedMsec)
    {
        public string Voice { get; } = voice;
        public int Words { get; } = words;
        public float Rate { get; } = rate;
        public double TargetSeconds { get; } = targetSeconds;
        public ulong StartedMsec { get; } = startedMsec;
        public bool Paused { get; set; }
    }
}
