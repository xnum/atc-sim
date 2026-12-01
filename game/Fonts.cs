using Godot;

namespace AtcSim.Game;

/// <summary>共用字型。雷達用等寬字；中文字形 Menlo 沒有，明確指定後備字型，不靠系統自動補字。
/// PingFang 在部分 macOS 上是按需下載的字型，Godot 找不到檔案，所以用系統內建的黑體。</summary>
public static class Fonts
{
    private static readonly SystemFont Cjk = new() { FontNames = new[] { "Heiti TC", "Hiragino Sans GB", "Arial Unicode MS" } };

    public static readonly Font Mono = new SystemFont
    {
        FontNames = new[] { "Menlo", "Monaco", "Courier New" },
        Fallbacks = new Godot.Collections.Array<Font> { Cjk },
    };

    public static readonly Font Sans = new SystemFont { FontNames = new[] { "Heiti TC", "Hiragino Sans GB", "Arial Unicode MS" } };
}
