using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AtcSim.Sim;
using Godot;

namespace AtcSim.Game;

/// <summary>
/// 神經網路語音的播放：在背景合成，對上占用時間後經過無線電效果播出。
/// 效果照試聽時使用者選的「無線電」版（2026-12-02）：只留 300–3000 Hz、壓縮（-20 dB、4:1）。
/// 音量對準試聽檔（人聲平均約 -21.6 dB、峰值 -1 dB）：Godot 的壓縮器攻擊時間最長 2 ms（ffmpeg 20 ms），
/// 照搬 ffmpeg 的 +6 dB 會小 11 dB，所以補到 +13 dB 再限制在 -1 dB。
/// 講話時底下有一層同樣濾過的粉紅雜訊（不經過壓縮，免得跟著人聲忽大忽小）。
/// </summary>
public partial class RadioVoice
{
    private const string RadioBus = "Radio";
    private const string NoiseBus = "RadioNoise";

    /// <summary>雜訊的峰值振幅（試聽檔：ffmpeg anoisesrc 0.03，混音權重 0.6）。</summary>
    private const float NoiseAmplitude = 0.018f;

    /// <summary>每句先把峰值拉到這裡（-1 dBFS）再進無線電效果：Piper 每個說話者音量不一。</summary>
    private const float VoicePeak = 0.89f;

    private readonly ConcurrentQueue<Synthesized> _synthesized = new();
    private Task<NeuralVoice?>? _neural;
    private AudioStreamPlayer? _voicePlayer;
    private AudioStreamPlayer? _noisePlayer;
    private long _generation;
    private Playing? _playing;

    private NeuralVoice? Neural => _neural is { IsCompletedSuccessfully: true, Result: { } voice } ? voice : null;

    private void ReadyNeural()
    {
        if (DisplayServer.GetName() == "headless")
        {
            return;
        }

        _neural = NeuralVoice.Load();
        EnsureBuses();
        _voicePlayer = new AudioStreamPlayer { Bus = RadioBus };
        _noisePlayer = new AudioStreamPlayer { Bus = NoiseBus, Stream = NoiseLoop() };
        AddChild(_voicePlayer);
        AddChild(_noisePlayer);
        _voicePlayer.Finished += OnNeuralFinished;
    }

    private void SpeakNeural(NeuralVoice neural, RadioMessage message)
    {
        StopNeural(); // 同時只念一句：上一句還沒念完就打斷，還在合成的也作廢
        if (_system)
        {
            DisplayServer.TtsStop(); // 模型載入前用系統語音開始念的那句
        }

        long generation = Interlocked.Read(ref _generation);
        string text = RadioSpeech.Spoken(message.Text);
        double target = message.DurationTicks * World.TickSeconds / Clock.Scale;
        int speaker = message.Speaker == Speaker.Pilot ? RadioVoicePlan.PilotSpeaker(message.Callsign) : RadioVoicePlan.ControllerSpeaker;
        string label = $"{message.Callsign} speaker {speaker}";
        ulong saidMsec = Time.GetTicksMsec();

        // 先用自然語速合成量出長度，再照占用時間換算倍數重合成一次（一句約 0.1 秒）。
        Task.Run(() =>
        {
            var natural = neural.Synthesize(text, speaker, 1.0);
            if (natural is null || Interlocked.Read(ref _generation) != generation)
            {
                _synthesized.Enqueue(new Synthesized(generation, label, text, target, natural?.Seconds ?? 0, null, null, saidMsec));
                return;
            }

            double? scale = RadioVoicePlan.LengthScale(natural.Seconds, target);
            var pcm = scale is not { } s ? null : Math.Abs(s - 1) < 0.03 ? natural : neural.Synthesize(text, speaker, s);
            _synthesized.Enqueue(new Synthesized(generation, label, text, target, natural.Seconds, scale, pcm, saidMsec));
        });
    }

    private void ProcessNeural()
    {
        while (_synthesized.TryDequeue(out var s))
        {
            if (s.Generation != Interlocked.Read(ref _generation))
            {
                continue; // 合成完時已經換下一句、暫停關掉或關了語音
            }

            if (s.Pcm is not { } pcm || !RadioVoicePlan.Fits(pcm.Seconds + (Time.GetTicksMsec() - s.SaidMsec) / 1000.0, s.Target))
            {
                Log($"skip {s.Label}: natural {s.NaturalSec:F1}s does not fit {s.Target:F1}s: {s.Text}");
                continue;
            }

            _voicePlayer!.Stream = ToWav(pcm, VoicePeak / Math.Max(1e-4f, pcm.Samples.Max(Math.Abs)));
            _voicePlayer.Play();
            _noisePlayer!.Play();
            _voicePlayer.StreamPaused = _paused;
            _noisePlayer.StreamPaused = _paused;
            _playing = new Playing(s.Label, pcm.Seconds, s.Target, Time.GetTicksMsec());
            Log($"speak {s.Label} scale {s.Scale:F2} natural {s.NaturalSec:F1}s → {pcm.Seconds:F1}s, target {s.Target:F1}s, "
                + $"ready after {(Time.GetTicksMsec() - s.SaidMsec) / 1000.0:F2}s: {s.Text}");
        }

        if (_playing is { } p && !_paused)
        {
            int bus = AudioServer.GetBusIndex(RadioBus);
            p.PeakDb = Math.Max(p.PeakDb, AudioServer.GetBusPeakVolumeLeftDb(bus, 0));
        }
    }

    private void OnNeuralFinished()
    {
        _noisePlayer?.Stop();
        if (_playing is { } p)
        {
            Log($"ended {p.Label} after {(Time.GetTicksMsec() - p.StartedMsec) / 1000.0:F1}s{(p.WasPaused ? " (paused meanwhile)" : "")}, "
                + $"audio {p.AudioSec:F1}s, target {p.Target:F1}s, radio bus peak {p.PeakDb:F0} dB");
        }

        _playing = null;
    }

    private void StopNeural()
    {
        Interlocked.Increment(ref _generation);
        _playing = null;
        _voicePlayer?.Stop();
        _noisePlayer?.Stop();
    }

    private void PauseNeural(bool paused)
    {
        if (_voicePlayer is null)
        {
            return;
        }

        _voicePlayer.StreamPaused = paused;
        _noisePlayer!.StreamPaused = paused;
        if (_playing is { } p && paused)
        {
            p.WasPaused = true;
        }
    }

    private static AudioStreamWav ToWav(NeuralVoice.Pcm pcm, float gain = 1)
    {
        var data = new byte[pcm.Samples.Length * 2];
        for (int i = 0; i < pcm.Samples.Length; i++)
        {
            short v = (short)Math.Clamp(pcm.Samples[i] * gain * 32767f, -32768f, 32767f);
            data[2 * i] = (byte)v;
            data[2 * i + 1] = (byte)(v >> 8);
        }

        return new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = pcm.Rate, Stereo = false, Data = data };
    }

    /// <summary>兩秒循環的粉紅雜訊（Paul Kellet 的近似濾波），固定種子。</summary>
    private static AudioStreamWav NoiseLoop()
    {
        const int rate = 22050;
        var rng = new Random(1);
        var samples = new float[rate * 2];
        double b0 = 0, b1 = 0, b2 = 0, b3 = 0, b4 = 0, b5 = 0, b6 = 0, peak = 0;
        for (int i = 0; i < samples.Length; i++)
        {
            double white = rng.NextDouble() * 2 - 1;
            b0 = 0.99886 * b0 + white * 0.0555179;
            b1 = 0.99332 * b1 + white * 0.0750759;
            b2 = 0.96900 * b2 + white * 0.1538520;
            b3 = 0.86650 * b3 + white * 0.3104856;
            b4 = 0.55000 * b4 + white * 0.5329522;
            b5 = -0.7616 * b5 - white * 0.0168980;
            double pink = b0 + b1 + b2 + b3 + b4 + b5 + b6 + white * 0.5362;
            b6 = white * 0.115926;
            samples[i] = (float)pink;
            peak = Math.Max(peak, Math.Abs(pink));
        }

        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = (float)(samples[i] / peak * NoiseAmplitude);
        }

        var wav = ToWav(new NeuralVoice.Pcm(samples, rate));
        wav.LoopMode = AudioStreamWav.LoopModeEnum.Forward;
        wav.LoopEnd = samples.Length;
        return wav;
    }

    private static void EnsureBuses()
    {
        if (AudioServer.GetBusIndex(RadioBus) >= 0)
        {
            return;
        }

        AddBus(RadioBus, new AudioEffectHighPassFilter { CutoffHz = 300 }, new AudioEffectLowPassFilter { CutoffHz = 3000 },
            new AudioEffectCompressor { Threshold = -20, Ratio = 4, Gain = 13, AttackUs = 2000 },
            new AudioEffectHardLimiter { CeilingDb = -1 });
        AddBus(NoiseBus, new AudioEffectHighPassFilter { CutoffHz = 300 }, new AudioEffectLowPassFilter { CutoffHz = 3000 });
    }

    private static void AddBus(string name, params AudioEffect[] effects)
    {
        int index = AudioServer.BusCount;
        AudioServer.AddBus(index);
        AudioServer.SetBusName(index, name);
        AudioServer.SetBusSend(index, "Master");
        foreach (var effect in effects)
        {
            AudioServer.AddBusEffect(index, effect);
        }
    }

    private sealed record Synthesized(long Generation, string Label, string Text, double Target, double NaturalSec, double? Scale,
        NeuralVoice.Pcm? Pcm, ulong SaidMsec);

    private sealed class Playing(string label, double audioSec, double target, ulong startedMsec)
    {
        public string Label { get; } = label;
        public double AudioSec { get; } = audioSec;
        public double Target { get; } = target;
        public ulong StartedMsec { get; } = startedMsec;
        public float PeakDb { get; set; } = -200;
        public bool WasPaused { get; set; }
    }
}
