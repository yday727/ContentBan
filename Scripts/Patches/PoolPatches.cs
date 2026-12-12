using ContentBan.Core;
using HarmonyLib;
using MegaCrit.Sts2.Core.Models;

namespace ContentBan.Patches;

/// <summary>
/// 卡池过滤的唯一出口。
///
/// 依据（0.111.0 源码 + 0.114.0 运行日志）：GetUnlockedCards 是"进局内池子"的统一入口，
/// 商店（MerchantInventory）、卡牌奖励（CardFactory）、以及所有"获得其他职业的牌"的效果
/// （Splash / Discovery / Distraction / JackOfAllTrades / 药水 / CharacterCards 修饰符等）
/// 都从这里取候选集。因此在这一个点上剔除被禁角色的牌，就能覆盖：
/// - 卡牌奖励 / 商店 / 宝箱 / 事件奖励
/// - 遗物与药水触发的"从某职业牌池里挑一张"
///
/// 关键细节：当整个池子属于被禁角色时，过滤结果天然为空。
/// 「空池就回退原始列表」的保底会把被禁角色的牌又放回去，
/// 所以这里区分两种情况：池子本身被禁 -> 允许为空；只是被单卡禁到空 -> 回退。
/// </summary>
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
                // 本来就没有内容（例如空池），不必过滤也不用报警。
                return;
            }

            var filtered = original.Where(static c => !BanFilter.IsCardBanned(c)).ToList();
            if (filtered.Count == original.Count)
            {
                return;
            }

            if (filtered.Count == 0)
            {
                // 整池禁用（含 Mock/临时池里只装了被禁角色的牌）：空是正确结果，
                // 跨池效果会自然跳过这个池子，不能回退。
                if (BanState.IsBannedCardPool(__instance) || BanFilter.AllFromBannedCharacterPools(original))
                {
                    __result = filtered;
                    return;
                }

                // 单卡禁用导致空池会让奖励生成抛异常，回退。
                Entry.Logger.Info($"[Cards] Pool {__instance.Title} is empty after filtering; falling back to the original pool.");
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

/// <summary>
/// 遗物池的同类过滤（接口已接好，当前 UI 未开放）。
/// </summary>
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
                    return;
                }

                Entry.Logger.Info("[Relics] Pool is empty after filtering; falling back to the original relic pool.");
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

/// <summary>
/// 药水池的同类过滤（接口已接好，当前 UI 未开放）。
/// </summary>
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
                    return;
                }

                Entry.Logger.Info("[Potions] Pool is empty after filtering; falling back to the original potion pool.");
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
