using ContentBan.Core;
using HarmonyLib;
using MegaCrit.Sts2.Core.Models;

namespace ContentBan.Patches;

[HarmonyPatch(typeof(CardPoolModel), nameof(CardPoolModel.GetUnlockedCards))]
internal static class CardPoolUnlockedPatch
{
    private static void Postfix(CardPoolModel __instance, ref IEnumerable<CardModel> __result)
    {
        if (__result == null || !BanState.AnyCardFilterActive)
        {
            return;
        }

        try
        {
            var original = __result.ToList();
            if (original.Count == 0)
            {
                return;
            }

            var filtered = original.Where(static c => !BanFilter.IsCardBanned(c)).ToList();
            if (filtered.Count == original.Count)
            {
                return;
            }

            if (filtered.Count == 0)
            {
                if (BanState.IsBannedCardPool(__instance) || BanFilter.AllFromBannedCharacterPools(original))
                {
                    __result = filtered;
                }

                // 单卡禁到空池时保留原列表，避免奖励生成异常。
                return;
            }

            __result = filtered;
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[Cards] Card pool filtering failed: {ex}");
        }
    }
}

[HarmonyPatch(typeof(RelicPoolModel), nameof(RelicPoolModel.GetUnlockedRelics))]
internal static class RelicPoolUnlockedPatch
{
    private static void Postfix(RelicPoolModel __instance, ref IEnumerable<RelicModel> __result)
    {
        if (__result == null || !BanState.AnyRelicFilterActive)
        {
            return;
        }

        try
        {
            var original = __result.ToList();
            if (original.Count == 0)
            {
                return;
            }

            var filtered = original.Where(static r => !BanFilter.IsRelicBanned(r)).ToList();
            if (filtered.Count == original.Count)
            {
                return;
            }

            if (filtered.Count == 0)
            {
                if (BanState.IsBannedRelicPool(__instance))
                {
                    __result = filtered;
                }

                return;
            }

            __result = filtered;
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[Relics] Relic pool filtering failed: {ex}");
        }
    }
}

[HarmonyPatch(typeof(PotionPoolModel), nameof(PotionPoolModel.GetUnlockedPotions))]
internal static class PotionPoolUnlockedPatch
{
    private static void Postfix(PotionPoolModel __instance, ref IEnumerable<PotionModel> __result)
    {
        if (__result == null || !BanState.AnyPotionFilterActive)
        {
            return;
        }

        try
        {
            var original = __result.ToList();
            if (original.Count == 0)
            {
                return;
            }

            var filtered = original.Where(static p => !BanFilter.IsPotionBanned(p)).ToList();
            if (filtered.Count == original.Count)
            {
                return;
            }

            if (filtered.Count == 0)
            {
                if (BanState.IsBannedPotionPool(__instance))
                {
                    __result = filtered;
                }

                return;
            }

            __result = filtered;
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[Potions] Potion pool filtering failed: {ex}");
        }
    }
}
