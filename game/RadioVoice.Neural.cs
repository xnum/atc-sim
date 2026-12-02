using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using AtcSim.Sim;
using Godot;

namespace AtcSim.Game;

/// <summary>
/// 神經網路語音：在背景合成，對上占用時間後交給 <see cref="RadioPlayer"/> 經過無線電效果播出。
/// 聲音照設定頁的選擇（<see cref="VoiceSettings"/>）。
/// </summary>
public partial class RadioVoice
{
    private readonly ConcurrentQueue<Synthesized> _synthesized = new();
    private Task<NeuralVoice?>? _neural;
    private RadioPlayer? _player;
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
        _player = new RadioPlayer();
        AddChild(_player);
        _player.Finished += OnNeuralFinished;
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
        int speaker = message.Speaker == Speaker.Pilot ? VoiceSettings.PilotSpeaker(message.Callsign) : VoiceSettings.ControllerSpeaker;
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

            _player!.Play(pcm);
            _player.Paused = _paused;
            _playing = new Playing(s.Label, pcm.Seconds, s.Target, Time.GetTicksMsec());
            Log($"speak {s.Label} scale {s.Scale:F2} natural {s.NaturalSec:F1}s → {pcm.Seconds:F1}s, target {s.Target:F1}s, "
                + $"ready after {(Time.GetTicksMsec() - s.SaidMsec) / 1000.0:F2}s: {s.Text}");
        }

        if (_playing is { } p && !_paused)
        {
            int bus = AudioServer.GetBusIndex(RadioPlayer.RadioBus);
            p.PeakDb = Math.Max(p.PeakDb, AudioServer.GetBusPeakVolumeLeftDb(bus, 0));
        }
    }

    private void OnNeuralFinished()
    {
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
        _player?.Stop();
    }

    private void PauseNeural(bool paused)
    {
        if (_player is null)
        {
            return;
        }

        _player.Paused = paused;
        if (_playing is { } p && paused)
        {
            p.WasPaused = true;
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
