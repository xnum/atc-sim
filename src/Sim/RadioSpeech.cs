using System.Text;

namespace AtcSim.Sim;

/// <summary>
/// 把一句通話的字幕文字改寫成給語音念的文字，照 ICAO 念法：數字一位一位念（230 = two three zero、9 = niner），
/// 後面接 feet 的高度把千、百念出來（3000 = three thousand、3500 = three thousand five hundred、10900 = one zero thousand niner hundred；
/// ICAO Annex 10：高度的整千整百念 THOUSAND / HUNDRED）。QNH 1000 這種不是高度的照樣一位一位念。
/// <see cref="Phraseology.SpokenWords"/> 數的就是這裡念出來的字，所以頻率占用和念出來的長度一致。
/// 全大寫的字（航點 PELAN、通話代號 EVA）改成只有字首大寫，免得語音一個字母一個字母拼；ILS、QNH 照拼。
/// </summary>
public static class RadioSpeech
{
    private static readonly string[] DigitNames = { "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "niner" };

    public static string Spoken(string text)
    {
        var sb = new StringBuilder(text.Length * 2);
        int i = 0;
        while (i < text.Length)
        {
            if (text[i] is ' ' or ',')
            {
                sb.Append(text[i++]);
                continue;
            }

            int start = i;
            while (i < text.Length && text[i] is not (' ' or ','))
            {
                i++;
            }

            bool feet = string.CompareOrdinal(text, i, " feet", 0, 5) == 0;
            sb.Append(Word(text[start..i], feet));
        }

        return sb.ToString();
    }

    private static string Word(string token, bool feet)
    {
        if (token.All(char.IsAsciiDigit))
        {
            if (feet && token.Length >= 3 && token.EndsWith("00", StringComparison.Ordinal))
            {
                string thousands = token[..^3];
                char hundreds = token[^3];
                var words = new List<string>();
                if (thousands.Length > 0)
                {
                    words.Add(Digits(thousands) + " thousand");
                }

                if (hundreds != '0')
                {
                    words.Add(Digits(hundreds.ToString()) + " hundred");
                }

                return string.Join(' ', words);
            }

            return Digits(token);
        }

        if (token.Length > 1 && token is not ("ILS" or "QNH") && token.All(char.IsAsciiLetterUpper))
        {
            return token[0] + token[1..].ToLowerInvariant();
        }

        return token;
    }

    private static string Digits(string digits) => string.Join(' ', digits.Select(d => DigitNames[d - '0']));
}
