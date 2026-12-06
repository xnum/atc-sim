using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AtcSim.Sim;
using Godot;

namespace AtcSim.Game;

/// <summary>
/// 神經網路語音：在背景合成，對上占用時間後交給 <see cref="RadioPlayer"/> 經過無線電效果播出。
/// 聲音照設定頁的選擇（<see cref="VoiceSettings"/>）。
/// 一句念完才念下一句，不打斷（2026-12-06 使用者回報報到念到一半被切掉）：下一句排著等，輪到時依晚了多久念快一點追回來，
/// 晚太多就不念（<see cref="RadioVoicePlan.Tempo"/>）。念快是合成後加速、音高不變（<see cref="SpeechStretch"/>），只合成一次。
/// </summary>
public partial class RadioVoice
{
    private readonly Queue<Line> _lines = new();
    private Task<NeuralVoice?>? _neural;
    private RadioPlayer? _player;
    private Playing? _playing;
    private ulong _pausedMsec;
    private ulong? _pausedAt;

    private NeuralVoice? Neural => _neural is { IsCompletedSuccessfully: true, Result: { } voice } ? voice : null;

    /// <summary>語音用的時鐘（毫秒）：暫停的時間不算，暫停前排著的句子恢復後不會被當成晚了很久。</summary>
    private ulong VoiceMsec => Time.GetTicksMsec() - _pausedMsec - (_pausedAt is { } at ? Time.GetTicksMsec() - at : 0);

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
        if (_system)
        {
            DisplayServer.TtsStop(); // 模型載入前用系統語音開始念的那句
        }

        string text = RadioSpeech.Spoken(message.Text);
        int speaker = message.Speaker == Speaker.Pilot ? VoiceSettings.PilotSpeaker(message.Callsign) : VoiceSettings.ControllerSpeaker;
        // 先用自然語速合成量出長度（一句約 0.1 秒）；輪到它時才決定倍數，因為要看前一句念到哪裡。
        _lines.Enqueue(new Line($"{message.Callsign} speaker {speaker}", text, speaker,
            message.DurationTicks * World.TickSeconds / Clock.Scale, VoiceMsec, Task.Run(() => neural.Synthesize(text, speaker))));
    }

    private void ProcessNeural()
    {
        while (_playing is null && Neural is not null && _lines.TryPeek(out var line) && line.Natural.IsCompleted)
        {
            if (line.Scaled is null)
            {
                double elapsed = (VoiceMsec - line.SaidMsec) / 1000.0;
                if (Result(line.Natural) is not { } natural || RadioVoicePlan.Tempo(natural.Seconds, line.Target, elapsed) is not { } tempo)
                {
                    _lines.Dequeue();
                    Log($"skip {line.Label}: natural {Result(line.Natural)?.Seconds:F1}s, {elapsed:F1}s late, does not fit {line.Target:F1}s: {line.Text}");
                    continue;
                }

                line.Tempo = tempo;
                line.Scaled = tempo < 1.03 ? Task.FromResult<NeuralVoice.Pcm?>(natural)
                    : Task.Run(() => (NeuralVoice.Pcm?)new NeuralVoice.Pcm(SpeechStretch.Faster(natural.Samples, natural.Rate, tempo), natural.Rate));
            }

            if (!line.Scaled.IsCompleted)
            {
                return; // 加速中，下一幀再看；後面的句子照順序等
            }

            _lines.Dequeue();
            if (Result(line.Scaled) is not { } pcm)
            {
                continue;
            }

            _player!.Play(pcm);
            _player.Paused = _paused;
            _playing = new Playing(line.Label, pcm.Seconds, line.Target, Time.GetTicksMsec());
            Log($"speak {line.Label} tempo {line.Tempo:F2} natural {Result(line.Natural)!.Seconds:F1}s → {pcm.Seconds:F1}s, target {line.Target:F1}s, "
                + $"started {(VoiceMsec - line.SaidMsec) / 1000.0:F2}s after it was said: {line.Text}");
        }

        if (_playing is { } p && !_paused)
        {
            int bus = AudioServer.GetBusIndex(RadioPlayer.RadioBus);
            p.PeakDb = Math.Max(p.PeakDb, AudioServer.GetBusPeakVolumeLeftDb(bus, 0));
        }
    }

    /// <summary>合成失敗（例外）當成合成不出來：這句不念，不能讓遊戲當掉。</summary>
    private static NeuralVoice.Pcm? Result(Task<NeuralVoice.Pcm?> task) => task.IsCompletedSuccessfully ? task.Result : null;

    private void OnNeuralFinished()
    {
        if (_playing is { } p)
        {
            Log($"ended {p.Label} after {(Time.GetTicksMsec() - p.StartedMsec) / 1000.0:F1}s{(p.WasPaused ? " (paused meanwhile)" : "")}, "
                + $"audio {p.AudioSec:F1}s, target {p.Target:F1}s, radio bus peak {p.PeakDb:F0} dB");
        }

        _playing = null;
        ProcessNeural(); // 排著的下一句馬上接上，不等下一幀
    }

    /// <summary>排著還沒念的不念了；正在念的那句念完。</summary>
    private void DropQueuedNeural() => _lines.Clear();

    /// <summary>關掉語音、離開畫面：念到一半的停掉，排著的不念了（背景還在合成的結果沒人拿，丟掉就好）。</summary>
    private void StopNeural()
    {
        _lines.Clear();
        _playing = null;
        _player?.Stop();
    }

    private void PauseNeural(bool paused)
    {
        if (paused)
        {
            _pausedAt ??= Time.GetTicksMsec();
        }
        else if (_pausedAt is { } at)
        {
            _pausedMsec += Time.GetTicksMsec() - at;
            _pausedAt = null;
        }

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

    /// <summary>頻率上的一句，排著等念。SaidMsec 是它在頻率上開始的時間（語音時鐘）。</summary>
    private sealed class Line(string label, string text, int speaker, double target, ulong saidMsec, Task<NeuralVoice.Pcm?> natural)
    {
        public string Label { get; } = label;
        public string Text { get; } = text;
        public int Speaker { get; } = speaker;
        public double Target { get; } = target;
        public ulong SaidMsec { get; } = saidMsec;
        public Task<NeuralVoice.Pcm?> Natural { get; } = natural;
        public Task<NeuralVoice.Pcm?>? Scaled { get; set; }
        public double Tempo { get; set; }
    }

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
