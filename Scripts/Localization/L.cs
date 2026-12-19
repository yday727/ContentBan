using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Platform;

namespace ContentBan.Localization;

/// <summary>内置四语文案（中简繁 / 英 / 日 / 韩）。</summary>
public static class L
{
    public enum Lang
    {
        English,
        Chinese,
        Japanese,
        Korean,
    }

    public static Lang Current => Detect();

    public static bool IsChinese => Current == Lang.Chinese;

    private static Lang Detect()
    {
        var code = GameLanguageCode();

        if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
        {
            return Lang.Chinese;
        }

        if (code.StartsWith("jpn", StringComparison.OrdinalIgnoreCase)
            || code.StartsWith("ja", StringComparison.OrdinalIgnoreCase))
        {
            return Lang.Japanese;
        }

        if (code.StartsWith("kor", StringComparison.OrdinalIgnoreCase)
            || code.StartsWith("ko", StringComparison.OrdinalIgnoreCase))
        {
            return Lang.Korean;
        }

        return Lang.English;
    }

    private static string GameLanguageCode()
    {
        try
        {
            var code = LocManager.Instance?.Language;
            if (!string.IsNullOrEmpty(code))
            {
                return code;
            }
        }
        catch
        {
            // LocManager 尚未初始化时回退到平台语言。
        }

        try
        {
            return PlatformUtil.GetThreeLetterLanguageCode() ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    public static string T(string zh, string en, string ja, string ko)
        => Current switch
        {
            Lang.Chinese => zh,
            Lang.Japanese => ja,
            Lang.Korean => ko,
            _ => en,
        };

    public static string ListSeparator
        => Current is Lang.Chinese or Lang.Japanese ? "、" : ", ";
}
