using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Platform;

namespace ContentBan.Localization;

/// <summary>
/// 四语文案（简繁中文 / 英文 / 日文 / 韩文）。
///
/// 纯 DLL 模组不带 PCK，无法自带本地化 JSON 表，所以文案直接写进代码。
/// 语言以游戏内设置为准（<see cref="LocManager.Language"/> 的三位码 zhs/zht/jpn/kor），
/// 取不到时回退到平台语言，再取不到就用英文。
/// </summary>
public static class L
{
    public enum Lang
    {
        English,
        Chinese,
        Japanese,
        Korean,
    }

    /// <summary>
    /// 每次现读游戏语言，玩家在设置里切换语言后新打开的界面即可生效。
    /// </summary>
    public static Lang Current => Detect();

    public static bool IsChinese => Current == Lang.Chinese;

    private static Lang Detect()
    {
        var code = GameLanguageCode();

        if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
        {
            // 简体与繁体都用同一套中文文案。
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

    /// <summary>按当前语言取文案：中文、英文、日文、韩文各一份。</summary>
    public static string T(string zh, string en, string ja, string ko)
        => Current switch
        {
            Lang.Chinese => zh,
            Lang.Japanese => ja,
            Lang.Korean => ko,
            _ => en,
        };

    /// <summary>列表分隔符：中文与日文用顿号，英文与韩文用逗号。</summary>
    public static string ListSeparator
        => Current is Lang.Chinese or Lang.Japanese ? "、" : ", ";
}
