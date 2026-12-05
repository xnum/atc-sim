using System.Text;

namespace AtcSim.Sim;

/// <summary>
/// 把一句通話的字幕文字改寫成給語音念的文字，照 ICAO 念法：數字一位一位念（230 = two three zero、9 = niner），
/// 整千的高度念「three thousand」。規則和 <see cref="Phraseology.SpokenWords"/> 一致，
/// 所以念出來的字數就是模擬用來算頻率占用的字數。
/// 全大寫的字（航點 PELAN、通話代號 EVA）改成只有字首大寫，免得語音一個字母一個字母拼；ILS、QNH 照拼。
/// </summary>
public static class RadioSpeech
{
    private static readonly string[] Digits = { "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "niner" };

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

            sb.Append(Word(text[start..i]));
        }

        return sb.ToString();
    }

    private static string Word(string token)
    {
        if (token.All(char.IsAsciiDigit))
        {
            string head = token.TrimEnd('0');
            bool thousands = token.Length >= 4 && token.Length - head.Length >= 3;
            string digits = thousands ? token[..^3] : token;
            string spoken = string.Join(' ', digits.Select(d => Digits[d - '0']));
            return thousands ? spoken + " thousand" : spoken;
        }

        if (token.Length > 1 && token is not ("ILS" or "QNH") && token.All(char.IsAsciiLetterUpper))
        {
            return token[0] + token[1..].ToLowerInvariant();
        }

        return token;
    }
}
