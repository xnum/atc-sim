namespace AtcSim.Sim;

/// <summary>
/// 神經網路語音（Piper libritts_r，904 個說話者）的兩個決定：每句用誰的聲音、念多快。
/// 和 <see cref="RadioSpeech"/> 一樣放在核心只是為了能測，不影響模擬。
/// </summary>
public static class RadioVoicePlan
{
    public const int Speakers = 904;

    /// <summary>管制員預設的聲音：試聽檔裡第一個（libritts_r 說話者 3，低沉男聲，2026-12-02 使用者聽過）。設定頁可以換。</summary>
    public const int DefaultControllerSpeaker = 3;

    /// <summary>念的時間目標是占用時間的這個比例，念完再換下一句。</summary>
    public const double Fill = 0.95;

    /// <summary>決定倍數到聲音出來的時間（把整句加速一次，一句約幾十毫秒）。自然語速的合成時間已經算在「晚了多久」裡。</summary>
    public const double LatencySec = 0.05;

    /// <summary>
    /// 最多念快到這個倍數（長度剩 0.45）。2026-12-06 使用者試聽五種語速，選了這個：2× 時一般的句子剛好念得完。
    /// 加速是合成後做的（<see cref="SpeechStretch"/>），Piper 自己壓不到這麼短：要求 0.4 倍實際只到 0.58。
    /// </summary>
    public const double MaxTempo = 1 / 0.45;

    /// <summary>
    /// 一句最多比它占頻率的時間晚這麼多秒念完；再晚就不念，免得聲音越拖越落後字幕。
    /// 一句不會被下一句打斷（2026-12-06 使用者回報：到場機報到念到一半，就變成管制員對另一架講話）：
    /// 念得比占用時間長，下一句等它念完再開始，並念快一點追回來。
    /// 實測（2026-12-06，遊戲 1×，報到一開始就排一句給另一架）：改之前 4 次報到 4 次被切，改之後沒有，念完最晚超過占用時間 0.32 秒。
    /// 4× 整個不念（game/RadioVoice.cs）。
    /// </summary>
    public const double MaxLagSec = 3;

    /// <summary>
    /// 自然語速念完要 naturalSec 秒，這句占頻率 targetSec 秒（已除以模擬倍速），現在離它開始已經 elapsedSec 秒
    /// （合成的時間，加上等前一句念完的時間）：回傳要念快幾倍，讓它盡量在占用時間內念完。
    /// 只加快不放慢：比占用時間短的句子照自然語速念，念完頻率還占著沒關係。
    /// 最快也要晚超過 <see cref="MaxLagSec"/> 才念完，就回 null，這句不念。
    /// </summary>
    public static double? Tempo(double naturalSec, double targetSec, double elapsedSec = 0)
    {
        if (naturalSec <= 0 || targetSec <= 0 || elapsedSec + LatencySec + naturalSec / MaxTempo > targetSec + MaxLagSec)
        {
            return null;
        }

        double left = targetSec * Fill - elapsedSec - LatencySec;
        return left <= 0 ? MaxTempo : Math.Clamp(naturalSec / left, 1, MaxTempo);
    }

    /// <summary>
    /// 飛行員的聲音：依呼號固定挑一個，同一架每次都一樣，不同飛機多半不同。
    /// 不會和管制員同一個聲音，也不用玩家在設定頁排除的聲音；全部排除了就只避開管制員。
    /// </summary>
    public static int PilotSpeaker(string callsign, int controller, IReadOnlySet<int> excluded)
    {
        uint h = 2166136261; // FNV-1a：string.GetHashCode 每次啟動都不同
        foreach (char c in callsign)
        {
            h = (h ^ c) * 16777619;
        }

        int Pick(Func<int, bool> usable)
        {
            for (uint i = 0; i < Speakers; i++)
            {
                int sid = (int)((h + i) % Speakers);
                if (usable(sid))
                {
                    return sid;
                }
            }

            return -1;
        }

        int sid = Pick(s => s != controller && !excluded.Contains(s));
        return sid >= 0 ? sid : Pick(s => s != controller);
    }
}
