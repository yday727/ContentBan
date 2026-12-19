using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Characters;

namespace ContentBan.Core;

/// <summary>
/// 把"禁用名单"翻译成各内容系统实际需要的过滤操作。
/// 所有方法都只读 <see cref="BanState"/>，不持有模型引用，便于后续接入其它类别。
/// </summary>
public static class BanFilter
{
    // ------------------------------------------------------------ 角色

    /// <summary>只保留可玩角色（排除 RandomCharacter 等非可玩占位）。</summary>
    public static List<CharacterModel> GetPlayableCharacters()
    {
        try
        {
            return ModelDb.AllCharacters
                .Where(static c => c != null && c.IsPlayable && c is not RandomCharacter)
                .ToList();
        }
        catch (Exception ex)
        {
            Entry.Logger.Info($"[BanFilter] Failed to read character list: {ex.Message}");
            return [];
        }
    }

    /// <summary>
    /// 供随机角色抽取与界面使用的可选角色集合。
    /// 若玩家把全部角色都禁掉，则退回到完整列表并留日志——宁可违背禁选，也不能让开局崩溃。
    /// </summary>
    public static IEnumerable<CharacterModel> GetSelectableCharacters()
    {
        // 选人界面这条路径不经过卡池过滤，所以下限裁剪也在这里补一次。
        // 未待办时是空操作；ModelDb 未就绪时留到下次。
        BanState.TryEnforceCharacterFloor();

        var all = GetPlayableCharacters();
        if (all.Count == 0 || BanState.Count(BanCategory.Character) == 0)
        {
            return all;
        }

        var allowed = all.Where(static c => !BanState.IsBannedCharacter(c)).ToList();
        if (allowed.Count == 0)
        {
            Entry.Logger.Info("[BanFilter] All characters are banned; random pick falls back to the full character list.");
            return all;
        }

        return allowed;
    }

    public static bool HasSelectableCharacter() => GetSelectableCharacters().Any();

    /// <summary>
    /// 为"随机角色"或越权选择确定一个替代角色。
    /// 必须只依赖 (seed, playerId, 名单)，主机与客户端算出的结果才会一致。
    /// </summary>
    public static CharacterModel? PickDeterministicCharacter(string? seed, ulong playerId, CharacterModel? exclude = null)
    {
        var candidates = GetSelectableCharacters()
            .Where(c => exclude == null || c.Id.Entry != exclude.Id.Entry)
            .OrderBy(static c => c.Id.Entry, StringComparer.Ordinal)
            .ToList();

        if (candidates.Count == 0)
        {
            candidates = GetPlayableCharacters()
                .OrderBy(static c => c.Id.Entry, StringComparer.Ordinal)
                .ToList();
        }

        if (candidates.Count == 0)
        {
            return null;
        }

        var hash = StableHash($"{seed ?? string.Empty}|{playerId}");
        return candidates[(int)(hash % (uint)candidates.Count)];
    }

    /// <summary>
    /// 随机抽取落到被禁角色后，用它换成一个可用角色。
    /// 只依赖「被抽中的角色 ID + 玩家 ID」，主机与客户端在同样名单下必然算出同一个结果，
    /// 不需要访问共享随机数状态，也不会破坏原版 rng 的推进顺序。
    /// </summary>
    public static CharacterModel? PickReplacementFor(string bannedEntry, ulong playerId)
    {
        var candidates = GetSelectableCharacters()
            .OrderBy(static c => c.Id.Entry, StringComparer.Ordinal)
            .ToList();

        if (candidates.Count == 0)
        {
            return null;
        }

        var hash = StableHash($"{bannedEntry}|{playerId}");
        return candidates[(int)(hash % (uint)candidates.Count)];
    }

    private static uint StableHash(string text)
    {
        // FNV-1a：跨进程稳定，不受 string.GetHashCode 随机化影响。
        var hash = 2166136261u;
        foreach (var ch in text)
        {
            hash ^= ch;
            hash *= 16777619u;
        }

        return hash;
    }

    // ------------------------------------------------------------ 先古之民

    public static bool IsAncientBanned(AncientEventModel? ancient)
        => ancient != null
           && RunScope.IsAuthorityReady
           && BanState.IsBanned(BanCategory.Ancient, ancient.Id.Entry);

    /// <summary>
    /// 被禁先古的确定性替代：只依赖「被选中的先古 ID + 幕 ID」，
    /// 房主与客户端在同一份名单下必然算出同一个结果，不会额外推进 rand。
    /// </summary>
    /// <summary>
    /// 先古被禁时的替换：按「种子 + 被禁先古 ID + 幕 ID」算稳定哈希选一位候选。
    /// 同一局两端结果一致（联机同步），不同种子会换到不同先古。
    /// </summary>
    public static AncientEventModel? PickReplacementAncient(string bannedEntry, string actEntry, string seed, IReadOnlyList<AncientEventModel> candidates)
    {
        if (candidates.Count == 0)
        {
            return null;
        }

        var hash = StableHash($"{seed}|{bannedEntry}|{actEntry}");
        return candidates[(int)(hash % (uint)candidates.Count)];
    }

    // ------------------------------------------------------------ 卡牌

    public static bool IsCardBanned(CardModel? card)
    {
        if (card == null || !RunScope.IsAuthorityReady)
        {
            return false;
        }

        if (BanState.IsBanned(BanCategory.Card, card.Id.Entry))
        {
            return true;
        }

        try
        {
            return BanState.IsBannedCardPool(card.Pool);
        }
        catch
        {
            // 少数伪卡池（Mock/Token）没有稳定 Pool，按不拦处理。
            return false;
        }
    }

    public static IEnumerable<CardModel> FilterCards(IEnumerable<CardModel> cards)
        => cards.Where(static c => !IsCardBanned(c));

    /// <summary>
    /// 这批牌是否全部来自被禁角色的卡池。
    /// 用于区分"池子被整职业禁空（空是正确的）"和"单卡禁到空（必须回退，否则奖励生成会抛异常）"。
    /// </summary>
    public static bool AllFromBannedCharacterPools(IEnumerable<CardModel> cards)
    {
        var any = false;
        foreach (var card in cards)
        {
            any = true;
            try
            {
                if (!BanState.IsBannedCardPool(card.Pool))
                {
                    return false;
                }
            }
            catch
            {
                return false;
            }
        }

        return any;
    }

    // ------------------------------------------------------------ 遗物 / 药水

    public static bool IsRelicBanned(RelicModel? relic)
    {
        if (relic == null || !RunScope.IsAuthorityReady)
        {
            return false;
        }

        if (BanState.IsBanned(BanCategory.Relic, relic.Id.Entry))
        {
            return true;
        }

        try
        {
            return BanState.IsBannedRelicPool(relic.Pool);
        }
        catch
        {
            return false;
        }
    }

    public static IEnumerable<RelicModel> FilterRelics(IEnumerable<RelicModel> relics)
        => relics.Where(static r => !IsRelicBanned(r));

    public static bool IsPotionBanned(PotionModel? potion)
    {
        if (potion == null || !RunScope.IsAuthorityReady)
        {
            return false;
        }

        if (BanState.IsBanned(BanCategory.Potion, potion.Id.Entry))
        {
            return true;
        }

        try
        {
            return BanState.IsBannedPotionPool(potion.Pool);
        }
        catch
        {
            return false;
        }
    }

    public static IEnumerable<PotionModel> FilterPotions(IEnumerable<PotionModel> potions)
        => potions.Where(static p => !IsPotionBanned(p));

    // ------------------------------------------------------------ 事件 / 遭遇 / 怪物

    public static bool IsEventBanned(EventModel? ev)
        => ev != null && BanState.IsBanned(BanCategory.Event, ev.Id.Entry);

    /// <summary>
    /// 遭遇被禁的条件：遭遇本身被点名，或者它可能刷出的怪物里有被禁的。
    /// 怪物是遭遇的组成部分，只能通过整场遭遇来回避。
    /// </summary>
    public static bool IsEncounterBanned(EncounterModel? encounter)
    {
        if (encounter == null)
        {
            return false;
        }

        if (BanState.IsBanned(BanCategory.Encounter, encounter.Id.Entry))
        {
            return true;
        }

        if (BanState.Count(BanCategory.Monster) == 0)
        {
            return false;
        }

        try
        {
            foreach (var monster in encounter.AllPossibleMonsters)
            {
                if (monster != null && BanState.IsBanned(BanCategory.Monster, monster.Id.Entry))
                {
                    return true;
                }
            }
        }
        catch
        {
            return false;
        }

        return false;
    }
}
