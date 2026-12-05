using System.Globalization;

namespace AtcSim.Sim;

/// <summary>
/// 機場天氣：ATIS 每 30 分鐘發一份新的（代號往下一個字母），風向風速、QNH 小幅變動。
/// 只用在通話和畫面上（落地、起飛許可帶風，報到帶 ATIS 代號，radar contact 帶 QNH），不影響飛行：
/// 風不會讓飛機偏流或改變地速，也不會換跑道（那是「之後的方向」裡的「風向改變換跑道」）。
/// 風向一律落在使用中跑道的逆風那一側（±60°），不會出現順風落地。
/// 天氣只由種子和時間決定，和飛行員的亂數分開：玩家點了什麼不會改變風，同一個種子的飛行員失誤也不會因為有風而改變。
/// </summary>
public sealed class Weather
{
    public const double AtisPeriodSec = 1800;

    private readonly int _seed;
    private readonly double _runwayCourseDeg;
    private readonly List<Report> _reports = new();

    /// <summary>一份 ATIS：平均風向（10° 的倍數）、風速、陣風（沒有是 null）、QNH、代號。</summary>
    public sealed record Report(int WindDirDeg, int WindKt, int? GustKt, int Qnh, char Letter);

    /// <summary>塔台當下看到的風：平均風加上一點擺動。</summary>
    public sealed record Wind(int DirDeg, int Kt, int? GustKt)
    {
        public bool Calm => Kt < 3;

        /// <summary>無線電上的說法：「wind 040 degrees 8 knots」「wind 040 degrees 12 knots gusting 22」「wind calm」。</summary>
        public string Spoken => Calm ? "wind calm"
            : $"wind {Dir()} degrees {Kt} knots" + (GustKt is { } g ? $" gusting {g}" : "");

        /// <summary>畫面上的寫法：「040° 8 kt」「040° 12G22 kt」「靜風」。</summary>
        public string Display => Calm ? "靜風" : $"{Dir()}° {Kt}{(GustKt is { } g ? $"G{g}" : "")} kt";

        private string Dir() => (DirDeg == 0 ? 360 : DirDeg).ToString("000", CultureInfo.InvariantCulture);
    }

    public Weather(int seed, double runwayCourseDeg)
    {
        _seed = seed;
        _runwayCourseDeg = runwayCourseDeg;
    }

    /// <summary>這個時間生效的 ATIS。</summary>
    public Report Atis(double timeSec)
    {
        int period = (int)Math.Floor(Math.Max(0, timeSec) / AtisPeriodSec);
        while (_reports.Count <= period)
        {
            _reports.Add(Next(_reports.Count == 0 ? null : _reports[^1], _reports.Count));
        }

        return _reports[period];
    }

    /// <summary>塔台這一刻報的風：每 10 秒換一次擺動，風向 ±10°、風速 ±2 節。</summary>
    public Wind WindNow(double timeSec)
    {
        var atis = Atis(timeSec);
        var rng = new Random(Hash(_seed, 7919, (int)Math.Floor(Math.Max(0, timeSec) / 10)));
        int dir = Normalize10(atis.WindDirDeg + rng.Next(-1, 2) * 10);
        int kt = Math.Max(0, atis.WindKt + rng.Next(-2, 3));
        int? gust = atis.GustKt is { } g && kt >= 3 ? Math.Max(kt + 5, g + rng.Next(-2, 3)) : null;
        return new Wind(dir, kt, gust);
    }

    private Report Next(Report? previous, int period)
    {
        var rng = new Random(Hash(_seed, 104729, period));
        int dir;
        int kt;
        int qnh;
        char letter;
        if (previous is null)
        {
            dir = (int)Math.Round(_runwayCourseDeg + rng.Next(-50, 51));
            kt = rng.Next(2, 15);
            qnh = rng.Next(1005, 1023);
            letter = (char)('A' + rng.Next(26));
        }
        else
        {
            dir = previous.WindDirDeg + rng.Next(-2, 3) * 10;
            kt = Math.Clamp(previous.WindKt + rng.Next(-3, 4), 2, 18);
            qnh = previous.Qnh + rng.Next(-1, 2);
            letter = previous.Letter == 'Z' ? 'A' : (char)(previous.Letter + 1);
        }

        // 留在跑道逆風那一側：偏離跑道方向超過 60° 就拉回來。
        double off = Heading.ShortestDelta(_runwayCourseDeg, dir);
        if (Math.Abs(off) > 60)
        {
            dir = (int)Math.Round(_runwayCourseDeg + Math.Sign(off) * 60);
        }

        int? gust = kt >= 10 && rng.NextDouble() < 0.3 ? kt + rng.Next(8, 13) : null;
        return new Report(Normalize10(dir), kt, gust, qnh, letter);
    }

    private static int Normalize10(double deg)
    {
        int d = (int)(Math.Round(Heading.Normalize(deg) / 10) * 10) % 360;
        return d == 0 ? 360 : d;
    }

    private static int Hash(int a, int b, int c) => unchecked(((a * 397) ^ b) * 397 ^ c);

    /// <summary>ATIS 代號的念法：A → Alpha。</summary>
    public static string LetterName(char letter) => Phonetic.Of(letter);
}

internal static class Phonetic
{
    private static readonly string[] Names =
    {
        "Alpha", "Bravo", "Charlie", "Delta", "Echo", "Foxtrot", "Golf", "Hotel", "India", "Juliett", "Kilo", "Lima", "Mike",
        "November", "Oscar", "Papa", "Quebec", "Romeo", "Sierra", "Tango", "Uniform", "Victor", "Whiskey", "X-ray", "Yankee", "Zulu",
    };

    public static string Of(char letter) => Names[char.ToUpperInvariant(letter) - 'A'];
}
