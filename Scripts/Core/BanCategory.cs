namespace ContentBan.Core;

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
    /// <summary>存档与网络同步使用的键名，勿改。</summary>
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
