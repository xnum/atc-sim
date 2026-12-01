namespace AtcSim.Game;

/// <summary>模擬時間的倍率：0 = 暫停。暫停時仍可打開面板準備指令，送出的通話等恢復後才被聽到。</summary>
public sealed class GameClock
{
    public static readonly double[] Speeds = { 1, 2, 4 };

    public double Scale { get; set; } = 1;
}
