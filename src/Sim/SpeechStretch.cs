namespace AtcSim.Sim;

/// <summary>
/// 把合成好的一句念快，音高不變（WSOLA：一小段一小段往前跳著取，每段對齊前一段的波形再疊起來）。
/// 2× 時 Piper 自己最多只壓到自然長度的約 0.58 倍，不夠；2026-12-06 使用者試聽後選「全部靠後製加速」的版本（壓到 0.45 倍仍聽得懂）。
/// 和 <see cref="RadioVoicePlan"/> 一樣放在核心只是為了能測，不影響模擬。
/// </summary>
public static class SpeechStretch
{
    /// <summary>每一段 30 毫秒，約兩三個聲音週期。</summary>
    private const double WindowSec = 0.03;

    /// <summary>每段往前後找這麼遠對齊波形，要涵蓋最低的人聲週期（約 80 Hz，12.5 毫秒）。</summary>
    private const double SearchSec = 0.0125;

    /// <summary>tempo 倍快（2 = 長度一半）。不快於 1 就原樣回傳。</summary>
    public static float[] Faster(float[] input, int rate, double tempo)
    {
        int window = (int)(rate * WindowSec);
        if (tempo <= 1.0001 || input.Length < window * 2)
        {
            return input;
        }

        int hop = window / 2;
        int search = (int)(rate * SearchSec);
        int outLength = (int)(input.Length / tempo);
        var hann = new float[window];
        for (int i = 0; i < window; i++)
        {
            hann[i] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / window)); // 週期型：半段重疊時加起來剛好是 1
        }

        var output = new float[outLength + window];
        var weight = new float[outLength + window];
        int last = input.Length - window;
        int previous = 0;
        for (int at = 0; at < outLength; at += hop)
        {
            int from = 0;
            if (at > 0)
            {
                // 照倍數該取的位置附近，找和「前一段自然接下去的那段」最像的地方，疊起來才不會相位相消、忽大忽小。
                int nominal = Math.Min(last, (int)Math.Round(at * tempo));
                int follow = Math.Min(last, previous + hop);
                from = Best(input, follow, Math.Max(0, nominal - search), Math.Min(last, nominal + search), window);
            }

            for (int i = 0; i < window; i++)
            {
                output[at + i] += input[from + i] * hann[i];
                weight[at + i] += hann[i];
            }

            previous = from;
        }

        var result = new float[outLength];
        for (int i = 0; i < outLength; i++)
        {
            result[i] = weight[i] > 1e-3f ? output[i] / weight[i] : output[i];
        }

        return result;
    }

    private static int Best(float[] x, int target, int lo, int hi, int length)
    {
        int best = lo;
        double bestScore = double.NegativeInfinity;
        for (int c = lo; c <= hi; c++)
        {
            double score = 0;
            for (int i = 0; i < length; i += 2)
            {
                score += x[c + i] * x[target + i];
            }

            if (score > bestScore)
            {
                bestScore = score;
                best = c;
            }
        }

        return best;
    }
}
