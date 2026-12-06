namespace AtcSim.Sim.Tests;

public class SpeechStretchTests
{
    private const int Rate = 22050;

    /// <summary>像人聲的週期訊號：基頻加兩個泛音。</summary>
    private static float[] Voice(double f0, double seconds) =>
        Enumerable.Range(0, (int)(Rate * seconds)).Select(i =>
        {
            double t = i / (double)Rate;
            return (float)(0.5 * Math.Sin(2 * Math.PI * f0 * t) + 0.25 * Math.Sin(2 * Math.PI * 2 * f0 * t + 1) + 0.1 * Math.Sin(2 * Math.PI * 3 * f0 * t + 2));
        }).ToArray();

    /// <summary>自相關最高的週期換回頻率（找 60–400 Hz）。</summary>
    private static double Pitch(float[] x)
    {
        int from = x.Length / 4, n = Rate / 10, bestLag = 0;
        double best = double.NegativeInfinity;
        for (int lag = Rate / 400; lag <= Rate / 60; lag++)
        {
            double s = 0;
            for (int i = 0; i < n; i++)
            {
                s += x[from + i] * x[from + i + lag];
            }

            if (s > best)
            {
                best = s;
                bestLag = lag;
            }
        }

        return Rate / (double)bestLag;
    }

    private static double Rms(float[] x, int from, int n) => Math.Sqrt(Enumerable.Range(from, n).Average(i => (double)x[i] * x[i]));

    [Theory]
    [InlineData(120, 1.5)]
    [InlineData(220, 2.22)]
    public void Speech_gets_shorter_without_sounding_higher(double f0, double tempo)
    {
        // 2× 時一句要壓到自然長度的 0.45 倍（使用者試聽選的）。直接跳著取樣也會變短，但聲音會高 tempo 倍、像花栗鼠。
        var input = Voice(f0, 2);
        var output = SpeechStretch.Faster(input, Rate, tempo);
        Assert.InRange(output.Length, input.Length / tempo - 1, input.Length / tempo + 1);
        Assert.InRange(Pitch(output), f0 * 0.97, f0 * 1.03);
    }

    [Fact]
    public void The_pieces_are_lined_up_so_the_voice_does_not_flutter()
    {
        // 一段段疊起來時沒對齊波形，相位相消，音量會一下大一下小（聽起來像抖音）。每 10 毫秒的音量都要和原本差不多。
        var input = Voice(173, 2);
        var output = SpeechStretch.Faster(input, Rate, 2.22);
        double original = Rms(input, 0, input.Length);
        int block = Rate / 100;
        for (int from = block * 2; from + block <= output.Length - block * 2; from += block)
        {
            Assert.InRange(Rms(output, from, block), original * 0.85, original * 1.15);
        }
    }

    [Fact]
    public void A_line_that_already_fits_is_left_as_synthesized()
    {
        var input = Voice(150, 1);
        Assert.Same(input, SpeechStretch.Faster(input, Rate, 1));
    }
}
