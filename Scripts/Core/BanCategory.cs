namespace ContentBan.Core;

/// <summary>
/// 可禁用的内容类别。当前 UI 开放 Character 与 Ancient，
/// 其余类别已经接好过滤层，后续做对应页面或让其它模组调用 API 即可生效。
/// </summary>
public enum BanCategory
{
    Character = 0,
    Card = 1,
    Relic = 2,
    Potion = 3,
    Event = 4,
    Encounter = 5,
    Monster = 6,
    Ancient = 7,
}

public static class BanCategoryNames
{
    /// <summary>存档与网络同步使用的稳定键名，改动等于破坏旧存档兼容。</summary>
    public static string Key(this BanCategory category) => category switch
    {
        BanCategory.Character => "characters",
        BanCategory.Card => "cards",
        BanCategory.Relic => "relics",
        BanCategory.Potion => "potions",
        BanCategory.Event => "events",
        BanCategory.Encounter => "encounters",
        BanCategory.Monster => "monsters",
        BanCategory.Ancient => "ancients",
        _ => "unknown",
    };
}
