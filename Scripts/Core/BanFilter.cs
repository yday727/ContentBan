using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Characters;

namespace ContentBan.Core;

/// <summary>把禁用名单转换成各内容系统使用的过滤判断。</summary>
public static class BanFilter
{
    public static List<CharacterModel> GetPlayableCharacters()
    {
        try
        {
            return ModelDb.AllCharacters
                .Where(static c => c != null && c.IsPlayable && c is not RandomCharacter)
                .ToList();
        }
        catch
        {
            return [];
        }
    }

    public static IEnumerable<CharacterModel> GetSelectableCharacters()
    {
        BanState.TryEnforceCharacterFloor();

        var all = GetPlayableCharacters();
        if (all.Count == 0 || BanState.Count(BanCategory.Character) == 0)
        {
            return all;
        }

        var allowed = all.Where(static c => !BanState.IsBannedCharacter(c)).ToList();
        return allowed.Count == 0 ? all : allowed;
    }

    public static bool HasSelectableCharacter() => GetSelectableCharacters().Any();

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

    public static CharacterModel? PickReplacementFor(string bannedEntry, ulong playerId, string? seed = null)
    {
        var candidates = GetSelectableCharacters()
            .OrderBy(static c => c.Id.Entry, StringComparer.Ordinal)
            .ToList();

        if (candidates.Count == 0)
        {
            return null;
        }

        var hash = StableHash($"{seed ?? string.Empty}|{bannedEntry}|{playerId}");
        return candidates[(int)(hash % (uint)candidates.Count)];
    }

    private static uint StableHash(string text)
    {
        var hash = 2166136261u;
        foreach (var ch in text)
        {
            hash ^= ch;
            hash *= 16777619u;
        }

        return hash;
    }

    public static bool IsAncientBanned(AncientEventModel? ancient)
        => ancient != null
           && RunScope.IsAuthorityReady
           && BanState.IsBanned(BanCategory.Ancient, ancient.Id.Entry);

    public static AncientEventModel? PickReplacementAncient(string bannedEntry, string actEntry, string seed, IReadOnlyList<AncientEventModel> candidates)
    {
        if (candidates.Count == 0)
        {
            return null;
        }

        var hash = StableHash($"{seed}|{bannedEntry}|{actEntry}");
        return candidates[(int)(hash % (uint)candidates.Count)];
    }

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
            return false;
        }
    }

    public static IEnumerable<CardModel> FilterCards(IEnumerable<CardModel> cards)
        => cards.Where(static c => !IsCardBanned(c));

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

    public static bool IsEventBanned(EventModel? ev)
        => ev != null && BanState.IsBanned(BanCategory.Event, ev.Id.Entry);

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
