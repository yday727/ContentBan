using ContentBan.Core;
using HarmonyLib;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Unlocks;

namespace ContentBan.Patches;

[HarmonyPatch(typeof(UnlockState), "get_Characters")]
internal static class UnlockStateCharactersPatch
{
    private static void Postfix(ref IEnumerable<CharacterModel> __result)
    {
        if (__result == null || BanState.Count(BanCategory.Character) == 0 || RunScope.IsDailyRun
            || !BanState.FilterCharacterCards || !RunScope.IsRunActive)
        {
            return;
        }

        try
        {
            var filtered = __result.Where(static c => c != null && !BanState.IsBannedCharacter(c)).ToList();
            if (filtered.Count > 0)
            {
                __result = filtered;
            }
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[CrossCharacter] Failed to tighten the character set: {ex}");
        }
    }
}

[HarmonyPatch(typeof(Orobas), "get_AllPossibleOptions")]
internal static class OrobasAllOptionsPatch
{
    private static void Postfix(ref IEnumerable<EventOption> __result)
    {
        if (__result == null || BanState.Count(BanCategory.Character) == 0 || RunScope.IsDailyRun || !BanState.FilterCharacterCards)
        {
            return;
        }

        try
        {
            var filtered = __result.Where(static option => !IsBannedSeaGlass(option)).ToList();
            if (filtered.Count > 0)
            {
                __result = filtered;
            }
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[CrossCharacter] Failed to filter Orobas options: {ex}");
        }
    }

    internal static bool IsBannedSeaGlass(EventOption? option)
    {
        try
        {
            if (option?.Relic is not SeaGlass seaGlass)
            {
                return false;
            }

            var id = seaGlass.CharacterId;
            return id != null && BanState.IsBanned(BanCategory.Character, id.Entry);
        }
        catch
        {
            return false;
        }
    }
}

[HarmonyPatch(typeof(Orobas), "GenerateInitialOptions")]
internal static class OrobasInitialOptionsPatch
{
    private static void Postfix(ref IReadOnlyList<EventOption> __result)
    {
        if (__result == null || BanState.Count(BanCategory.Character) == 0 || RunScope.IsDailyRun || !BanState.FilterCharacterCards)
        {
            return;
        }

        try
        {
            var filtered = __result.Where(static option => !OrobasAllOptionsPatch.IsBannedSeaGlass(option)).ToList();
            if (filtered.Count > 0)
            {
                __result = filtered;
            }
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[CrossCharacter] Failed to filter Orobas initial options: {ex}");
        }
    }
}

[HarmonyPatch(typeof(SeaGlass), "AfterObtained")]
internal static class SeaGlassGuardPatch
{
    private static void Prefix(SeaGlass? __instance)
    {
        if (__instance == null || BanState.Count(BanCategory.Character) == 0 || RunScope.IsDailyRun || !BanState.FilterCharacterCards)
        {
            return;
        }

        try
        {
            var id = __instance.CharacterId;
            if (id == null || !BanState.IsBanned(BanCategory.Character, id.Entry))
            {
                return;
            }

            var ownerEntry = OwnerEntry(__instance);
            var replacement = BanFilter.GetSelectableCharacters()
                .FirstOrDefault(c => ownerEntry == null || c.Id.Entry != ownerEntry)
                ?? BanFilter.GetSelectableCharacters().FirstOrDefault();
            if (replacement != null)
            {
                __instance.CharacterId = replacement.Id;
            }
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[CrossCharacter] Sea Glass fallback failed: {ex}");
        }
    }

    private static string? OwnerEntry(SeaGlass relic)
    {
        try
        {
            return relic.Owner?.Character?.Id.Entry;
        }
        catch
        {
            return null;
        }
    }
}

[HarmonyPatch(typeof(Kaleidoscope), nameof(Kaleidoscope.IsAllowedAtNeow))]
internal static class KaleidoscopeAllowedAtNeowPatch
{
    private static void Postfix(Kaleidoscope __instance, MegaCrit.Sts2.Core.Entities.Players.Player player, ref bool __result)
    {
        if (__result || BanState.Count(BanCategory.Character) == 0 || RunScope.IsDailyRun || !BanState.FilterCharacterCards)
        {
            return;
        }

        try
        {
            if (BanFilter.GetSelectableCharacters().Count() < 4)
            {
                return;
            }

            if (!__instance.IsAllowed(player.RunState))
            {
                return;
            }

            __result = true;
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[CrossCharacter] Failed to adjust Kaleidoscope eligibility: {ex}");
        }
    }
}

[HarmonyPatch(typeof(ColorfulPhilosophers), nameof(ColorfulPhilosophers.IsAllowed))]
internal static class ColorfulPhilosophersAllowedPatch
{
    private static readonly HashSet<string> BuiltInCharacterPoolNames = new(StringComparer.Ordinal)
    {
        "NecrobinderCardPool",
        "IroncladCardPool",
        "RegentCardPool",
        "FoolCardPool",
        "SilentCardPool",
        "DefectCardPool",
    };

    private static void Postfix(ColorfulPhilosophers __instance, IRunState runState, ref bool __result)
    {
        if (!__result || BanState.Count(BanCategory.Character) == 0 || RunScope.IsDailyRun || !BanState.FilterCharacterCards)
        {
            return;
        }

        try
        {
            var colors = ModelDb.AllCharacterCardPools
                .Where(pool => pool != null && BuiltInCharacterPoolNames.Contains(pool.GetType().Name))
                .ToList();

            if (colors.Count == 0)
            {
                return;
            }

            foreach (var player in runState.Players)
            {
                var own = player.Character?.CardPool;
                var enabled = player.UnlockState.CharacterCardPools.ToList();
                var usable = colors.Count(c => c != own && enabled.Contains(c));
                if (usable == 0)
                {
                    __result = false;
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[CrossCharacter] Failed to adjust Colorful Philosophers eligibility: {ex}");
        }
    }
}
