using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AtcSim.Sim;
using AtcSim.Sim.Data;
using Godot;

namespace AtcSim.Game;

/// <summary>
/// 設定頁：從開始畫面進來，或在遊戲中從上方資訊列打開（<see cref="Overlay"/>，蓋住整個畫面，開著時遊戲暫停）。管制輔助、飛行員失誤、介面大小與面板位置還原、語音開關，以及神經網路語音的聲音：
/// 挑管制員（你）的聲音，試聽飛行員的聲音、不喜歡的排除掉。試聽和遊戲裡走同一個 <see cref="RadioPlayer"/>，聽到的就是遊戲裡的樣子。
/// 改了立刻存進設定檔，沒有「套用」。
/// </summary>
public partial class SettingsScreen : Node2D
{
    private static readonly Color Text = new("9fb4c9");
    private static readonly Color Dim = new("5f7690");
    private static readonly Color Warn = new("ffcf6b");

    private readonly Font _font = Fonts.Sans;
    private readonly List<(UiButton Button, Action OnClick)> _buttons = new();
    private Task<NeuralVoice?>? _neural;
    private RadioPlayer? _player;
    private Task<NeuralVoice.Pcm?>? _pending;
    private string _status = "";
    private (string Spoken, int Speaker)? _lastPilot;

    public DisplaySettings Display { get; init; } = null!;
    public IReadOnlyList<Airline> Airlines { get; init; } = Array.Empty<Airline>();
    public Action? OnBack { get; init; }

    /// <summary>在遊戲中打開：畫不透明底蓋住雷達，滑鼠和觸控板的操作都不往下傳。</summary>
    public bool Overlay { get; init; }

    private NeuralVoice? Neural => _neural is { IsCompletedSuccessfully: true, Result: { } voice } ? voice : null;

    public override void _Ready()
    {
        if (DisplayServer.GetName() != "headless")
        {
            _neural = NeuralVoice.Load();
            _player = new RadioPlayer();
            AddChild(_player);
            _player.Finished += () =>
            {
                _status = "";
                Redraw.Request();
            };
        }
    }

    public override void _Process(double delta)
    {
        if (_pending is { IsCompleted: true } done)
        {
            _pending = null;
            Redraw.Request();
            if (done.IsCompletedSuccessfully && done.Result is { } pcm)
            {
                _player!.Play(pcm);
                _status = "播放中";
            }
            else
            {
                _status = "這句合成失敗";
            }
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventKey { Pressed: true, Keycode: Key.Escape })
        {
            GetViewport().SetInputAsHandled();
            OnBack?.Invoke();
        }
        else if (@event is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click
            && _buttons.FirstOrDefault(b => b.Button.Rect.HasPoint(click.Position)) is { OnClick: { } act })
        {
            GetViewport().SetInputAsHandled();
            act();
        }
        else if (Overlay && @event is InputEventMouse or InputEventGesture)
        {
            GetViewport().SetInputAsHandled(); // 不然點空白處會落到底下的雷達，拖曳會平移地圖
        }
    }

    public override void _Draw()
    {
        Vector2 size = GetViewportRect().Size;
        float left = Math.Max(40, size.X / 2 - 460);
        float y = Math.Max(40, size.Y / 2 - 360); // 1280×800 要放得下最下面試聽的狀態列
        _buttons.Clear();
        if (Overlay)
        {
            DrawRect(new Rect2(Vector2.Zero, size), new Color(0.035f, 0.06f, 0.1f, 0.98f)); // 和開始畫面的底色一樣
        }

        DrawString(_font, new Vector2(left, y), "設定", fontSize: 32, modulate: Colors.White);
        Button(new Rect2(left + 840, y - 30, 80, 40), "返回", false, () => OnBack?.Invoke());
        y += 50;

        Heading(ref y, left, "管制輔助");
        float x = left;
        Toggle(ref x, y, "高度輔助", AssistSettings.AltitudeAssist, v => AssistSettings.AltitudeAssist = v, 96);
        Toggle(ref x, y, "高度圈", AssistSettings.AltitudeRings, v => AssistSettings.AltitudeRings = v, 80);
        Toggle(ref x, y, "截獲區", AssistSettings.LocalizerSector, v => AssistSettings.LocalizerSector = v, 80);
        DrawString(_font, new Vector2(x + 12, y + 25), "遊戲中上方資訊列也能切換；教學時一律顯示", fontSize: 14, modulate: Dim);
        y += 70;

        Heading(ref y, left, "飛行員失誤");
        x = left;
        string[] levels = { "不會", "偶爾", "常常" };
        for (int i = 0; i < levels.Length; i++)
        {
            int level = i;
            Toggle(ref x, y, levels[i], AssistSettings.PilotMistakes == level, _ => AssistSettings.PilotMistakes = level, 72);
        }

        DrawString(_font, new Vector2(x + 12, y + 25), "複誦錯誤（講越長越容易錯）、Say again、沒反應；下一局生效，教學一律不會", fontSize: 14, modulate: Dim);
        y += 70;

        // 正式遊戲第一次碰到 MAYDAY、複誦錯……時的說明只講一次；忘了講什麼，在這裡清掉重看。都沒看過時只寫一行字，和面板位置還原一樣。
        Heading(ref y, left, "第一次碰到的說明");
        int seen = AssistSettings.SeenTips.Count;
        if (seen > 0)
        {
            Button(new Rect2(left, y, 110, 36), "重看提示", false, AssistSettings.ForgetSeenTips);
            DrawString(_font, new Vector2(left + 126, y + 25), $"已看過 {seen} 則，共 {Enum.GetValues<Tip>().Length} 則", fontSize: 15, modulate: Text);
            DrawString(_font, new Vector2(left + 276, y + 25), "按了之後，下一局再碰到時會重新暫停說明", fontSize: 14, modulate: Dim);
        }
        else
        {
            DrawString(_font, new Vector2(left, y + 25), "都還沒看過", fontSize: 15, modulate: Text);
            DrawString(_font, new Vector2(left + 126, y + 25), "正式遊戲第一次碰到 MAYDAY、複誦錯、重型機等狀況時，會暫停用兩三句說明，每種只講一次", fontSize: 14, modulate: Dim);
        }

        y += 70;

        Heading(ref y, left, "介面大小");
        Button(new Rect2(left, y, 40, 36), "−", false, () => Display.Step(-1));
        DrawString(_font, new Vector2(left + 52, y + 25), $"{Display.UiScale:0.##}×", fontSize: 17, modulate: Colors.White);
        Button(new Rect2(left + 110, y, 40, 36), "+", false, () => Display.Step(1));
        // 面板拖到別處後（拖標題列），這裡一次放回原位；都在原位時只寫一行字，按了有沒有效一看就知道。
        if (PanelDrag.AnyMoved)
        {
            Button(new Rect2(left + 166, y, 130, 36), "面板位置還原", false, PanelDrag.ResetAll);
        }
        else
        {
            DrawString(_font, new Vector2(left + 166, y + 25), "面板在預設位置", fontSize: 15, modulate: Text);
        }

        DrawString(_font, new Vector2(left + 312, y + 25), "遊戲中按 ⌘= 放大、⌘- 縮小、⌘0 還原；進度條架和剖面拖標題列移動", fontSize: 14, modulate: Dim);
        y += 70;

        Heading(ref y, left, "語音");
        x = left;
        Toggle(ref x, y, "念出無線電", AssistSettings.RadioVoice, v => AssistSettings.RadioVoice = v, 110);
        DrawString(_font, new Vector2(x + 12, y + 25), "關掉後只看字幕，遊戲照常；遊戲中上方的「語音」也能切換", fontSize: 14, modulate: Dim);
        y += 50;
        // 音量：改了念一句給你聽（有模型用管制員的聲音，沒有就用系統語音的音量，最大 100）。
        int volume = VoiceSettings.Volume;
        DrawString(_font, new Vector2(left, y + 25), "音量", fontSize: 16, modulate: Colors.White);
        Button(new Rect2(left + 52, y, 40, 36), "−", false, () => SetVolume(volume - VoiceSettings.VolumeStep));
        DrawString(_font, new Vector2(left + 104, y + 25), $"{volume}%", fontSize: 17, modulate: Colors.White);
        Button(new Rect2(left + 170, y, 40, 36), "+", false, () => SetVolume(volume + VoiceSettings.VolumeStep));
        Button(new Rect2(left + 224, y, 80, 36), "回預設", false, () => SetVolume(100));
        DrawString(_font, new Vector2(left + 320, y + 25), "超過 100% 更大聲但聲音較扁；還是聽不到，檢查系統的輸出裝置和音量", fontSize: 14, modulate: Dim);
        DrawVoices(left, y + 56);

        foreach (var (button, _) in _buttons)
        {
            button.Draw(this, _font, 15);
        }
    }

    private void DrawVoices(float left, float y)
    {
        if (_neural is null || _neural is { IsCompleted: true } && Neural is null)
        {
            DrawString(_font, new Vector2(left, y + 20), "沒有安裝無線電語音模型，現在用系統語音（沒有無線電效果，不能選聲音）。", fontSize: 15, modulate: Warn);
            DrawString(_font, new Vector2(left, y + 46), "在專案目錄執行 tools/fetch-voice.sh 下載（約 100 MB），重新開遊戲。", fontSize: 15, modulate: Text);
            return;
        }

        if (Neural is not { } neural)
        {
            DrawString(_font, new Vector2(left, y + 20), "載入語音模型中…", fontSize: 15, modulate: Text);
            Redraw.Request(); // 載好時沒有別的事會叫重畫
            return;
        }

        DrawString(_font, new Vector2(left, y + 20), "管制員（你）的聲音", fontSize: 16, modulate: Colors.White);
        y += 34;
        int controller = VoiceSettings.ControllerSpeaker;
        Button(new Rect2(left, y, 40, 36), "◀", false, () => SetController(neural, (controller + RadioVoicePlan.Speakers - 1) % RadioVoicePlan.Speakers));
        string label = $"聲音 {controller}{(controller == RadioVoicePlan.DefaultControllerSpeaker ? "（預設）" : "")}";
        DrawString(_font, new Vector2(left + 52, y + 25), label, fontSize: 17, modulate: Colors.White);
        Button(new Rect2(left + 190, y, 40, 36), "▶", false, () => SetController(neural, (controller + 1) % RadioVoicePlan.Speakers));
        Button(new Rect2(left + 244, y, 64, 36), "隨機", false, () => SetController(neural, Random.Shared.Next(RadioVoicePlan.Speakers)));
        Button(new Rect2(left + 316, y, 64, 36), "試聽", false, () => PreviewController(neural));
        Button(new Rect2(left + 388, y, 80, 36), "回預設", false, () => SetController(neural, RadioVoicePlan.DefaultControllerSpeaker));
        DrawString(_font, new Vector2(left + 484, y + 25), "共 904 個聲音，換了直接念一句", fontSize: 14, modulate: Dim);
        y += 84;

        DrawString(_font, new Vector2(left, y), "飛行員的聲音", fontSize: 16, modulate: Colors.White);
        DrawString(_font, new Vector2(left + 112, y), "依呼號分配，同一架每次一樣；聽到不像無線電上的人就排除，用到它的飛機會換一個", fontSize: 14, modulate: Dim);
        y += 14;
        Button(new Rect2(left, y, 120, 36), "試聽一架", false, () => PreviewPilot(neural));
        if (_lastPilot is { } last)
        {
            bool excluded = VoiceSettings.ExcludedSpeakers.Contains(last.Speaker);
            DrawString(_font, new Vector2(left + 136, y + 25), $"{last.Spoken}（聲音 {last.Speaker}）", fontSize: 15, modulate: Text);
            if (!excluded)
            {
                Button(new Rect2(left + 420, y, 130, 36), "不要這個聲音", false, () => VoiceSettings.Exclude(last.Speaker));
            }
            else
            {
                DrawString(_font, new Vector2(left + 420, y + 25), "已排除", fontSize: 15, modulate: Warn);
            }
        }

        y += 50;
        int count = VoiceSettings.ExcludedSpeakers.Count;
        DrawString(_font, new Vector2(left, y + 25), count == 0 ? "沒有排除任何聲音" : $"已排除 {count} 個聲音", fontSize: 15, modulate: Text);
        if (count > 0)
        {
            Button(new Rect2(left + 160, y, 100, 36), "全部恢復", false, VoiceSettings.ClearExcluded);
        }

        if (_status != "")
        {
            DrawString(_font, new Vector2(left, y + 70), _status, fontSize: 15, modulate: Dim);
        }
    }

    private void SetVolume(int percent)
    {
        VoiceSettings.Volume = percent;
        if (Neural is { } neural)
        {
            PreviewController(neural);
        }
    }

    private void SetController(NeuralVoice neural, int speaker)
    {
        VoiceSettings.ControllerSpeaker = speaker;
        PreviewController(neural);
    }

    private void PreviewController(NeuralVoice neural) =>
        Speak(neural, "Dynasty 123, descend to 3000 feet, reduce speed to 180 knots", VoiceSettings.ControllerSpeaker);

    private void PreviewPilot(NeuralVoice neural)
    {
        var airline = Airlines[Random.Shared.Next(Airlines.Count)];
        int number = Random.Shared.Next(100, 1000);
        int speaker = VoiceSettings.PilotSpeaker($"{airline.Icao}{number}");
        string callsign = $"{airline.Telephony} {number}";
        _lastPilot = ($"{airline.Icao}{number} {callsign}", speaker);
        Speak(neural, $"Descend to 3000 feet, speed 180 knots, {callsign}", speaker);
    }

    /// <summary>用自然語速念一句（遊戲裡會再對上占用時間，差不到兩成）。連按時只念最後一次：舊的合成完沒人接。</summary>
    private void Speak(NeuralVoice neural, string text, int speaker)
    {
        _player!.Stop();
        string spoken = RadioSpeech.Spoken(text);
        _status = "合成中…";
        _pending = Task.Run(() => neural.Synthesize(spoken, speaker));
    }

    private void Heading(ref float y, float left, string text)
    {
        DrawString(_font, new Vector2(left, y), text, fontSize: 17, modulate: Colors.White);
        y += 14;
    }

    private void Toggle(ref float x, float y, string label, bool on, Action<bool> set, float width)
    {
        Button(new Rect2(x, y, width, 36), label, on, () => set(!on));
        x += width + 8;
    }

    private void Button(Rect2 rect, string label, bool active, Action onClick) => _buttons.Add((new UiButton(rect, label, active), onClick));
}
