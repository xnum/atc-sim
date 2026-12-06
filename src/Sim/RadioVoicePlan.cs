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

    /// <summary>決定倍數到聲音出來的時間（照倍數第二次合成，一句約 0.1 秒）。第一次合成的時間已經算在「晚了多久」裡。</summary>
    public const double LatencySec = 0.15;

    /// <summary>
    /// 照倍數合成出來的長度，比自然長度乘上倍數還長這麼多（2026-12-06 遊戲裡 19 句實測中位數 1.09，0.89–1.17）：
    /// 句中的停頓不跟著壓。算倍數時先除掉，念完才對得上占用時間。
    /// </summary>
    public const double ScaledOvershoot = 1.1;

    /// <summary>最快只能壓到自然長度的這個倍數。再往下調幾乎沒用：Piper 實際長度在約 0.58 倍就到底（docs/design.md「語音」），而且 <see cref="ScaledOvershoot"/> 只在這以上成立。</summary>
    public const double MinLengthScale = 0.6;

    /// <summary>最慢拉到自然長度的這個倍數，再慢就拖腔；短句念完頻率還占著沒關係。</summary>
    public const double MaxLengthScale = 1.4;

    /// <summary>
    /// 一句最多比它占頻率的時間晚這麼多秒念完；再晚就不念，免得聲音越拖越落後字幕。
    /// 一句不會被下一句打斷（2026-12-06 使用者回報：到場機報到念到一半，就變成管制員對另一架講話）：
    /// 念得比占用時間長，下一句等它念完再開始，並壓快一點追回來。
    /// 實測（2026-12-06，遊戲 1×，報到一開始就排一句給另一架）：改之前 4 次報到 4 次被切，改之後沒有，念完最晚超過占用時間 0.32 秒。
    /// 2× 實測跳約四分之一（遊戲，重交通量）；4× 整個不念（game/RadioVoice.cs）。
    /// </summary>
    public const double MaxLagSec = 3;

    /// <summary>
    /// 自然語速念完要 naturalSec 秒，這句占頻率 targetSec 秒（已除以模擬倍速），現在離它開始已經 elapsedSec 秒
    /// （合成的時間，加上等前一句念完的時間）：回傳合成的長度倍數，讓它盡量在占用時間內念完。
    /// 最快也要晚超過 <see cref="MaxLagSec"/> 才念完，就回 null，這句不念。
    /// </summary>
    public static double? LengthScale(double naturalSec, double targetSec, double elapsedSec = 0)
    {
        if (naturalSec <= 0 || targetSec <= 0 || elapsedSec + LatencySec + naturalSec * ScaledOvershoot * MinLengthScale > targetSec + MaxLagSec)
        {
            return null;
        }

        return Math.Clamp((targetSec * Fill - elapsedSec - LatencySec) / (naturalSec * ScaledOvershoot), MinLengthScale, MaxLengthScale);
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
