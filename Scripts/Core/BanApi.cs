using MegaCrit.Sts2.Core.Models;

namespace ContentBan.Core;

/// <summary>供其它模组调用的禁用接口。</summary>
public static class BanApi
{
    public static event Action? Changed
    {
        add => BanState.Changed += value;
        remove => BanState.Changed -= value;
    }

    public static bool IsBanned(BanCategory category, ModelId id)
        => id != null && BanState.IsBanned(category, id.Entry);

    public static bool SetBanned(BanCategory category, ModelId id, bool banned)
    {
        if (id == null)
        {
            return false;
        }

        var changed = BanState.SetBanned(category, id.Entry, banned);
        if (changed)
        {
            BanState.Save();
        }

        return changed;
    }

    public static bool Toggle(BanCategory category, ModelId id)
        => SetBanned(category, id, !IsBanned(category, id));

    public static IReadOnlyCollection<string> GetBanned(BanCategory category)
        => BanState.GetBanned(category);

    public static void Persist() => BanState.Save();
}
