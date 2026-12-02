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

    /// <summary>頻率上開始講到聲音出來的時間（合成兩次，實測 0.13–0.27 秒）：念的長度要扣掉，才不會拖過占用時間。</summary>
    public const double LatencySec = 0.25;

    /// <summary>最快只能壓到自然長度的這個倍數，再快就含糊不清。</summary>
    public const double MinLengthScale = 0.6;

    /// <summary>最慢拉到自然長度的這個倍數，再慢就拖腔；短句念完頻率還占著沒關係。</summary>
    public const double MaxLengthScale = 1.4;

    /// <summary>
    /// 最快的語速念完仍超過占用時間這個倍數，就不念：念到一半一定被下一句打斷，只剩雜音。
    /// 1.5 讓 2× 時多數句子照樣念（壓到 0.6 倍，很快但聽得懂，和原本系統語音在 2× 一樣），4× 幾乎全不念。
    /// 超過的部分落在複誦前的延遲裡（2× 時 0.5–1 秒），很少真的被打斷（2026-12-02 實測：1.25 時 2× 八成的句子不念）。
    /// </summary>
    public const double Overrun = 1.5;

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

    /// <summary>
    /// 自然語速念完要 naturalSec 秒，這句占頻率 targetSec 秒（已除以模擬倍速）：回傳合成的長度倍數。
    /// 最快也念不完就回 null，這句不念。
    /// </summary>
    public static double? LengthScale(double naturalSec, double targetSec)
    {
        if (naturalSec <= 0 || targetSec <= 0 || !Fits(naturalSec * MinLengthScale + LatencySec, targetSec))
        {
            return null;
        }

        return Math.Clamp((targetSec * Fill - LatencySec) / naturalSec, MinLengthScale, MaxLengthScale);
    }

    /// <summary>從頻率上開始講算起，這麼長的聲音還在容許範圍內（合成的長度有隨機性，照倍數算也不一定剛好）。傳入的長度要含延遲。</summary>
    public static bool Fits(double audioSec, double targetSec) => audioSec <= targetSec * Overrun;
}
