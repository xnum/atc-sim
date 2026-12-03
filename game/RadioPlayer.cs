using System;
using System.Linq;
using Godot;

namespace AtcSim.Game;

/// <summary>
/// 把合成好的一句經過無線電效果播出來。遊戲裡的語音和設定頁的試聽共用這一個，聽到的才會一樣。
/// 效果照試聽時使用者選的「無線電」版（2026-12-02）：只留 300–3000 Hz、壓縮（-20 dB、4:1）。
/// 音量對準試聽檔（人聲平均約 -21.6 dB、峰值 -1 dB）：Godot 的壓縮器攻擊時間最長 2 ms（ffmpeg 20 ms），
/// 照搬 ffmpeg 的 +6 dB 會小 11 dB，所以補到 +13 dB 再限制在 -1 dB。
/// 講話時底下有一層同樣濾過的粉紅雜訊（不經過壓縮，免得跟著人聲忽大忽小）。
/// </summary>
public partial class RadioPlayer : Node
{
    public const string RadioBus = "Radio";
    private const string NoiseBus = "RadioNoise";

    /// <summary>雜訊的峰值振幅（試聽檔：ffmpeg anoisesrc 0.03，混音權重 0.6）。</summary>
    private const float NoiseAmplitude = 0.018f;

    /// <summary>每句先把峰值拉到這裡（-1 dBFS）再進無線電效果：Piper 每個說話者音量不一。</summary>
    private const float VoicePeak = 0.89f;

    private AudioStreamPlayer _voice = null!;
    private AudioStreamPlayer _noise = null!;

    /// <summary>一句播完（不含被 <see cref="Stop"/> 打斷的）。</summary>
    public event Action? Finished;

    public bool Paused
    {
        set
        {
            _voice.StreamPaused = value;
            _noise.StreamPaused = value;
        }
    }

    public override void _Ready()
    {
        EnsureBuses();
        _voice = new AudioStreamPlayer { Bus = RadioBus };
        _noise = new AudioStreamPlayer { Bus = NoiseBus, Stream = NoiseLoop() };
        AddChild(_voice);
        AddChild(_noise);
        _voice.Finished += () =>
        {
            _noise.Stop();
            Finished?.Invoke();
        };
    }

    public void Play(NeuralVoice.Pcm pcm)
    {
        ApplyVolume(VoiceSettings.Volume);
        _voice.Stream = ToWav(pcm, VoicePeak / Math.Max(1e-4f, pcm.Samples.Max(Math.Abs)));
        _voice.Play();
        _noise.Play();
    }

    public void Stop()
    {
        _voice.Stop();
        _noise.Stop();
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

    /// <summary>
    /// 套用音量（見 <see cref="VoiceSettings.Volume"/>）。每句播之前重新套，設定頁改了下一句就生效。
    /// 匯流排音量在效果之後才乘上，所以 100 以下照比例變小；100 以上加大壓縮器補償，限制器仍擋在 -1 dBFS。
    /// </summary>
    private static void ApplyVolume(int percent)
    {
        int radio = AudioServer.GetBusIndex(RadioBus);
        int noise = AudioServer.GetBusIndex(NoiseBus);
        float db = percent <= 0 ? -80 : (float)Mathf.LinearToDb(percent / 100.0);
        AudioServer.SetBusVolumeDb(radio, Math.Min(0, db));
        AudioServer.SetBusVolumeDb(noise, db);
        ((AudioEffectCompressor)AudioServer.GetBusEffect(radio, 2)).Gain = CompressorGainDb + Math.Max(0, db);
    }

    /// <summary>壓縮器補償：對準試聽檔的音量（見上方說明）。</summary>
    private const float CompressorGainDb = 13;

    private static void EnsureBuses()
    {
        if (AudioServer.GetBusIndex(RadioBus) >= 0)
        {
            return;
        }

        AddBus(RadioBus, new AudioEffectHighPassFilter { CutoffHz = 300 }, new AudioEffectLowPassFilter { CutoffHz = 3000 },
            new AudioEffectCompressor { Threshold = -20, Ratio = 4, Gain = CompressorGainDb, AttackUs = 2000 },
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
}
