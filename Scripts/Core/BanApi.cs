using MegaCrit.Sts2.Core.Models;

namespace ContentBan.Core;

/// <summary>
/// 给本模组后续页面和其它模组使用的稳定入口。
/// 目前只有角色页在用它；卡牌/事件/怪物等类别已经可用，只是还没有对应界面。
/// </summary>
public static class BanApi
{
    /// <summary>名单变化（本地操作或远端同步）时触发。</summary>
    public static event Action? Changed
    {
        add => BanState.Changed += value;
        remove => BanState.Changed -= value;
    }

    public static bool IsBanned(BanCategory category, ModelId id)
        => id != null && BanState.IsBanned(category, id.Entry);

    /// <summary>设置一条禁用项；返回是否发生变化。数据在下次游戏启动时才会读回，调用方负责持久化。</summary>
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

    /// <summary>手动把当前名单写盘（例如其它模组批量修改后）。</summary>
    public static void Persist() => BanState.Save();
}
