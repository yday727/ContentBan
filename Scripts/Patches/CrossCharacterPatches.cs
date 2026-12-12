using ContentBan.Core;
using HarmonyLib;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Unlocks;

namespace ContentBan.Patches;

/// <summary>
/// 跨角色取牌类效果的角色来源收紧。
///
/// 问题（v0.114.0 源码取证）：
/// - 万花筒 `Kaleidoscope.AfterObtained` 用 `Owner.UnlockState.CharacterCardPools` 取"其他角色"的池，
///   `.Take(3)` 后对每个池 `CardFactory.CreateForReward(...).First()`；若池子属于被禁角色，
///   我们的卡池过滤会让它为空，`.First()` 会抛异常。
/// - 色彩哲学家 `ColorfulPhilosophers` 用同一个 `CharacterCardPools` 决定哪几种颜色可选。
/// - 海玻璃 `SeaGlass` 由 `Orobas` 的两个入口生成，一个用 `Owner.UnlockState.Characters`，
///   另一个（`SeaGlassOptions`）直接遍历 `ModelDb.AllCharacters`；选中被禁角色时，
///   后续选牌界面会拿到空列表，表现为"界面发暗但顶栏正常、点不动"。
///
/// 修法：局内把 `UnlockState.Characters` 收紧为"未被禁用"的角色。
/// `UnlockState.CharacterCardPools` 本身就由 `Characters` 派生，所以万花筒/色彩哲学家一并修复。
/// 局外（角色选择界面）不改，禁用表现仍由我们自己的 UI 负责。
/// </summary>
[HarmonyPatch(typeof(UnlockState), "get_Characters")]
internal static class UnlockStateCharactersPatch
{
    private static void Postfix(ref IEnumerable<CharacterModel> __result)
    {
        // 这里同时决定了"哪些角色牌池能进奖励"，所以必须跟页面上的卡牌屏蔽开关联动：
        // 关掉开关 = 只禁选角色，跨角色效果与奖励池都回到原版。
        if (__result == null || BanState.Count(BanCategory.Character) == 0 || RunScope.IsDailyRun
            || !BanState.FilterCharacterCards || !RunScope.IsRunActive)
        {
            return;
        }

        try
        {
            var filtered = __result.Where(static c => c != null && !BanState.IsBannedCharacter(c)).ToList();
            if (filtered.Count == 0)
            {
                // 极端情况（全部被禁）宁可返回原集合，也不要把上层带进空集/除零。
                return;
            }

            __result = filtered;
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[CrossCharacter] Failed to tighten the character set: {ex}");
        }
    }
}

/// <summary>
/// 海玻璃：`Orobas.SeaGlassOptions` 直接遍历 `ModelDb.AllCharacters`，
/// 不经过 UnlockState，所以单独过滤掉"绑定被禁角色"的选项。
/// </summary>
[HarmonyPatch(typeof(Orobas), "get_AllPossibleOptions")]
internal static class OrobasAllOptionsPatch
{
    private static void Postfix(ref IEnumerable<EventOption> __result)
    {
        if (BanState.Count(BanCategory.Character) > 0)
        {
            SeaGlassDiagnostics.Log("全部候选", __result);
        }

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

/// <summary>
/// 海玻璃：真正生成初始选项的方法也做一次，防止 1/3 分支直接塞进被禁角色的版本。
/// </summary>
[HarmonyPatch(typeof(Orobas), "GenerateInitialOptions")]
internal static class OrobasInitialOptionsPatch
{
    private static void Postfix(ref IReadOnlyList<EventOption> __result)
    {
        // 诊断日志放在所有判断之前：无论开关与名单状态如何，都要能观察到选项实际绑定了谁。
        SeaGlassDiagnostics.Log("初始选项", __result);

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
            else
            {
                Entry.Logger.Info("[CrossCharacter] All Orobas initial options map to banned characters; keeping the original options so the event has content.");
            }
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[CrossCharacter] Failed to filter Orobas initial options: {ex}");
        }
    }
}

/// <summary>
/// 海玻璃的兜底：万一还有别的路径把"绑定被禁角色"的海玻璃发给玩家，
/// 直接把绑定角色换成一名可用角色，避免出现空的选牌界面。
/// </summary>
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
            Entry.Logger.Info($"[CrossCharacter] Sea Glass obtained: bound={id?.Entry ?? "null"}, owner={OwnerEntry(__instance) ?? "null"}");

            if (id == null || !BanState.IsBanned(BanCategory.Character, id.Entry))
            {
                return;
            }

            var ownerEntry = OwnerEntry(__instance);
            var replacement = BanFilter.GetSelectableCharacters()
                .FirstOrDefault(c => ownerEntry == null || c.Id.Entry != ownerEntry)
                ?? BanFilter.GetSelectableCharacters().FirstOrDefault();
            if (replacement == null)
            {
                return;
            }

            __instance.CharacterId = replacement.Id;
            Entry.Logger.Info($"[CrossCharacter] Sea Glass bound to banned character {id.Entry}; rebinding to {replacement.Id.Entry}.");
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

/// <summary>
/// 万花筒的先古出现条件里写着"必须解锁全部角色"（`UnlockState.CharacterCardPools.Count() ==
/// ModelDb.AllCharacters.Count()`）。局内收紧角色集合后这个条件恒为假，万花筒就不再出现。
/// 有禁用名单时改用"可用角色不少于四名"作为等价前提，其余限制仍走原 `IsAllowed`。
/// </summary>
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
            Entry.Logger.Info("[CrossCharacter] Kaleidoscope: bans present, ignoring the \"unlock all characters\" prerequisite.");
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[CrossCharacter] Failed to adjust Kaleidoscope eligibility: {ex}");
        }
    }
}

/// <summary>
/// 色彩哲学家的安全阀。
///
/// 该事件只认内置职业池（0.111 五个、0.114 六个），且 `GenerateInitialOptions` 按
/// “颜色池 ∩ 可用池 - 自己”生成选项，没有任何“离开”选项。若可用角色里内置职业太少
/// （例如只剩玩家自己那一个颜色），选项会变成 0 个，事件就会卡在一个没有可点内容的界面。
/// 这里只在“确实会算出 0 个选项”时不让该事件出现，不改变常态下的选项数量策略。
/// </summary>
[HarmonyPatch(typeof(ColorfulPhilosophers), nameof(ColorfulPhilosophers.IsAllowed))]
internal static class ColorfulPhilosophersAllowedPatch
{
    /// <summary>内置职业池的类型名。0.111 无 FoolCardPool，按名字筛可自动适配两个版本。</summary>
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
            // 内置职业池只能按类型名筛，不能写 ModelDb.CardPool<FoolCardPool>()：
            // Fool 是 0.114 新增的第 6 个角色，0.111 里根本没有 FoolCardPool 类型，写死会编译失败。
            // AllCharacterCardPools 两个版本都有，按名字过滤后 0.111 自然只剩 5 个、0.114 是 6 个。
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
                if (usable > 0)
                {
                    continue;
                }

                __result = false;
                Entry.Logger.Info($"[CrossCharacter] Colorful Philosophers: player {player.NetId} has no available colors; event suppressed.");
                return;
            }
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[CrossCharacter] Failed to adjust Colorful Philosophers eligibility: {ex}");
        }
    }
}


internal static class SeaGlassDiagnostics
{
    public static void Log(string label, IEnumerable<EventOption>? options)
    {
        if (options == null)
        {
            return;
        }

        try
        {
            var bindings = options
                .Select(o => o.Relic as SeaGlass)
                .Where(sg => sg != null)
                .Select(sg => sg!.CharacterId?.Entry ?? "null")
                .ToList();

            if (bindings.Count > 0)
            {
                Entry.Logger.Info($"[CrossCharacter] Sea Glass {label}: {bindings.Count} option(s), bound=[{string.Join(", ", bindings)}]");
            }
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[CrossCharacter] Failed to log Sea Glass diagnostics: {ex}");
        }
    }
}
