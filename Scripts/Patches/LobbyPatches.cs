using System.Reflection;
using ContentBan.Core;
using HarmonyLib;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Unlocks;

namespace ContentBan.Patches;

/// <summary>
/// 角色落定的唯一收口。
///
/// 依据（v0.114.0 IL）：`StartRunLobby.BeginRunLocally` 里随机角色走
///   rng.NextItem(ModelDb.AllCharacters) -> ChangeCharacter(playerId, character, isRotatingDread)
/// 而 v0.111.0 的候选集过滤（transpiler 替换 AllCharacters）在 v0.114.0 已经匹配失败，
/// 所以改成在 ChangeCharacter 前置替换：无论角色来自随机还是玩家点选，
/// 只要目标是被禁角色，就换成 (被禁角色 ID + playerId) 的确定性替代。
/// 两端输入相同 -> 结果相同，不会造成开局角色不同步。
/// </summary>
[HarmonyPatch(typeof(StartRunLobby), "ChangeCharacter")]
internal static class ChangeCharacterPatch
{
    // 第三个参数在两个版本里名字不同（0.111: isRandomCharacterResolution；0.114: isRotatingDread），
    // Harmony 按参数名绑定，写死任何一个名字都会在另一版报“参数找不到”。
    // 我们只需要前两个参数，直接不声明第三个即可两版通用。
    private static void Prefix(StartRunLobby __instance, ulong playerId, ref CharacterModel character)
    {
        try
        {
            // 每日挑战使用固定种子与角色，任何替换都会破坏它，直接跳过。
            if (__instance.GameMode == GameMode.Daily)
            {
                return;
            }

            if (character == null || character is RandomCharacter)
            {
                return;
            }

            if (!BanState.IsBannedCharacter(character))
            {
                return;
            }

            var bannedEntry = character.Id.Entry;
            var replacement = BanFilter.PickReplacementFor(bannedEntry, playerId);
            if (replacement == null)
            {
                Entry.Logger.Info("[Lobby] No available replacement character; keeping the original.");
                return;
            }

            character = replacement;
            Entry.Logger.Info($"[Lobby] Player {playerId}: banned character {bannedEntry} replaced with {replacement.Id.Entry}");
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[Lobby] ChangeCharacter prefix replacement failed: {ex}");
        }
    }
}

/// <summary>
/// 开局前的兜底：玩家名单里若还残留被禁角色（例如远端状态异常），按 seed 确定性替换。
/// 正常路径下 ChangeCharacter 已经处理，这里只防名单与玩家状态不一致时把非法角色带进 run。
/// </summary>
[HarmonyPatch(typeof(StartRunLobby), "BeginRunLocally")]
internal static class BeginRunLocallyPatch
{
    private static void Prefix(StartRunLobby __instance, string seed)
    {
        if (__instance.GameMode == GameMode.Daily)
        {
            return;
        }

        try
        {
            EnforceConcretePicks(__instance, seed);
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[Lobby] Character-ban prefix failed: {ex}");
        }
    }

    private static void Postfix(StartRunLobby __instance)
    {
        if (__instance.GameMode == GameMode.Daily)
        {
            return;
        }

        try
        {
            if (BanState.Count(BanCategory.Character) > 0)
            {
                // 诊断：记录开局最终角色，用来判断"随机"是否被替换成固定第一个。
                var roster = string.Join(", ", __instance.Players.Select(p => $"{p.id}={p.character?.Id.Entry ?? "null"}"));
                Entry.Logger.Info($"[Lobby] Run roster: {roster}");
            }

            foreach (var player in __instance.Players)
            {
                if (player.character != null && BanState.IsBannedCharacter(player.character))
                {
                    Entry.Logger.Info($"[Lobby] WARNING: player {player.id} still holds banned character {player.character.Id.Entry}; check that every patch applied.");
                }
            }
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[Lobby] Character-ban postfix failed: {ex}");
        }
    }

    private static void EnforceConcretePicks(StartRunLobby lobby, string? seed)
    {
        if (BanState.Count(BanCategory.Character) == 0)
        {
            return;
        }

        var players = lobby.Players;
        for (var i = 0; i < players.Count; i++)
        {
            var player = players[i];
            var character = player.character;

            if (character == null || character is RandomCharacter)
            {
                continue;
            }

            if (!BanState.IsBannedCharacter(character))
            {
                continue;
            }

            var replacement = BanFilter.PickDeterministicCharacter(seed, player.id, character);
            if (replacement == null)
            {
                continue;
            }

            player.character = replacement;
            players[i] = player;
            Entry.Logger.Info($"[Lobby] Player {player.id}: banned character {character.Id.Entry} replaced with {replacement.Id.Entry}");
        }
    }
}

/// <summary>
/// 事件/遭遇生成阶段的禁用过滤（当前 UI 未开放，接口与数据已就位）。
/// 两个版本的 GenerateRooms 重载不同，写死参数列表必然在另一边绑定失败：
/// - v0.111.x：<c>GenerateRooms(Rng, UnlockState, bool isMultiplayer = false)</c>
/// - v0.114.x：<c>GenerateRooms(RunState)</c> + <c>GenerateRooms(Rng, UnlockState, bool, bool isBlitz)</c>
/// 这里把 ActModel 上所有同名重载都挂上；Postfix 只依赖 __instance，与参数无关。
/// </summary>
[HarmonyPatch]
internal static class GenerateRoomsPatch
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        var methods = AccessTools.GetDeclaredMethods(typeof(ActModel))
            .Where(m => m.Name == "GenerateRooms" && !m.IsGenericMethodDefinition)
            .ToList();

        if (methods.Count == 0)
        {
            throw new MissingMethodException($"{nameof(ActModel)}.GenerateRooms");
        }

        Entry.Logger.Info($"[Rooms] GenerateRooms overloads bound: {methods.Count}");
        return methods;
    }

    private static void Postfix(ActModel __instance)
    {
        if (BanState.AnyRoomFilterActive)
        {
            try
            {
                var rooms = GetRooms(__instance);
                if (rooms != null)
                {
                    FilterList(rooms.events, BanFilter.IsEventBanned, "事件");
                    FilterList(rooms.normalEncounters, BanFilter.IsEncounterBanned, "普通遭遇");
                    FilterList(rooms.eliteEncounters, BanFilter.IsEncounterBanned, "精英遭遇");
                }
            }
            catch (Exception ex)
            {
                Entry.Logger.Error($"[Rooms] Event/encounter ban failed: {ex}");
            }
        }

        if (BanState.AnyAncientBanActive)
        {
            try
            {
                FilterAncient(__instance);
            }
            catch (Exception ex)
            {
                Entry.Logger.Error($"[Rooms] Ancient ban failed: {ex}");
            }
        }
    }

    private static RoomSet? GetRooms(ActModel act)
    {
        var field = AccessTools.Field(typeof(ActModel), "_rooms");
        return field?.GetValue(act) as RoomSet;
    }

    /// <summary>
    /// 该幕最终的先古被禁时，从「该幕已解锁的专属先古 ∪ 该幕分到的共享先古」里挑一个未禁的替换。
    /// 候选为空（手改存档禁光了整幕）时保留原版结果，宁可漏禁也不能让开局缺先古而崩溃。
    /// </summary>
    private static void FilterAncient(ActModel act)
    {
        var rooms = GetRooms(act);
        if (rooms == null || !rooms.HasAncient)
        {
            return;
        }

        var chosen = rooms.Ancient;
        if (chosen == null)
        {
            return;
        }

        if (!BanFilter.IsAncientBanned(chosen))
        {
            Entry.Logger.Info($"[Rooms] Act {act.Id.Entry}: ancient {chosen.Id.Entry} allowed.");
            return;
        }

        var candidates = GetAncientCandidates(act)
            .Where(a => a != null
                        && !string.Equals(a.Id.Entry, chosen.Id.Entry, StringComparison.Ordinal)
                        && !BanState.IsBanned(BanCategory.Ancient, a.Id.Entry))
            .GroupBy(a => a.Id.Entry, StringComparer.Ordinal)
            .Select(g => g.First())
            .OrderBy(a => a.Id.Entry, StringComparer.Ordinal)
            .ToList();

        if (candidates.Count == 0)
        {
            Entry.Logger.Info($"[Rooms] Ancient {chosen.Id.Entry} is banned but act {act.Id.Entry} has no allowed alternative; keeping the original.");
            return;
        }

        string seed = string.Empty;
        try
        {
            seed = RunManager.Instance?.DebugOnlyGetState()?.Rng.StringSeed ?? string.Empty;
        }
        catch
        {
            // 取不到种子时退回仅按先古/幕哈希，仍然保持两端一致。
        }

        var replacement = BanFilter.PickReplacementAncient(chosen.Id.Entry, act.Id.Entry, seed, candidates);
        if (replacement == null)
        {
            return;
        }

        rooms.Ancient = replacement;
        Entry.Logger.Info($"[Rooms] Act {act.Id.Entry}: banned ancient {chosen.Id.Entry} replaced with {replacement.Id.Entry}.");
    }

    private static IEnumerable<AncientEventModel> GetAncientCandidates(ActModel act)
    {
        IEnumerable<AncientEventModel> unlocked;
        try
        {
            var unlockState = RunManager.Instance?.DebugOnlyGetState()?.UnlockState;
            unlocked = unlockState != null ? act.GetUnlockedAncients(unlockState) : act.AllAncients;
        }
        catch
        {
            unlocked = act.AllAncients;
        }

        // 共享先古（达弗等）由 RunManager 通过 SetSharedAncientSubset 分给第 2 幕及以后。
        List<AncientEventModel>? shared = null;
        try
        {
            var field = AccessTools.Field(typeof(ActModel), "_sharedAncientSubset");
            shared = field?.GetValue(act) as List<AncientEventModel>;
        }
        catch
        {
            // 取不到就只按专属先古处理。
        }

        return (unlocked ?? []).Concat(shared ?? []);
    }

    private static void FilterList<T>(List<T> list, Func<T, bool> isBanned, string label) where T : class
    {
        if (list.Count == 0)
        {
            return;
        }

        var allowed = list.Where(item => item == null || !isBanned(item)).ToList();
        if (allowed.Count == list.Count)
        {
            return;
        }

        if (allowed.Count == 0)
        {
            Entry.Logger.Info($"[Rooms] All {label} entries are banned; keeping the original list as a fallback.");
            return;
        }

        var removed = list.Count - allowed.Count;
        list.Clear();
        list.AddRange(allowed);
        Entry.Logger.Info($"[Rooms] {label}: removed {removed} entry/entries.");
    }
}

/// <summary>
/// 局内入口的「名单同步」挂载。
///
/// 只能挂 <c>RunManager.InitializeShared(INetGameService, ...)</c>：新开局、读档联机、
/// 单人、回放全部经过它，两个版本签名一致，Postfix 里 <c>NetService</c> 一定已经赋值。
///
/// 选人界面（<c>NCharacterSelectScreen</c>）覆盖不到读档联机：那条路走 <c>LoadRunLobby</c>，
/// 根本不经过选人界面；<c>RunManager.SetUpSavedMultiplayer</c> 返回 Task，Postfix 在状态机
/// 第一个 await 处就返回，此时 <c>NetService</c> 还是 null。
/// </summary>
[HarmonyPatch]
internal static class BanSyncAttachPatch
{
    private static MethodBase TargetMethod()
    {
        var method = AccessTools.Method(typeof(RunManager), "InitializeShared");
        if (method == null)
        {
            throw new MissingMethodException($"{nameof(RunManager)}.InitializeShared");
        }

        return method;
    }

    // 只取 __instance 读 NetService，不按参数名绑参：两个版本的参数名虽然一致，
    // 但按名绑定一旦对不上就是整条补丁静默失效，没必要冒这个风险。
    private static void Postfix(RunManager __instance)
    {
        try
        {
            ContentBan.Net.BanSync.Attach(__instance.NetService);
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[BanSync] Failed to attach ban-list sync for the run: {ex}");
        }
    }
}

/// <summary>
/// 一局结束（通关、放弃、被 StateDivergence 踢回主菜单、退回菜单）时收尾。
///
/// 挂在 <c>RunManager.CleanUp</c>：摘掉网络处理器、复位权威状态、把客户端内存里的
/// 「房主镜像名单」恢复成本地名单。不在这里收尾的话，处理器会跟着旧连接留着，
/// 本次会话接着玩单人就会用上房主的设置。两个版本都有这个方法。
/// </summary>
[HarmonyPatch]
internal static class RunCleanUpPatch
{
    private static MethodBase TargetMethod()
    {
        var method = AccessTools.Method(typeof(RunManager), "CleanUp");
        if (method == null)
        {
            throw new MissingMethodException($"{nameof(RunManager)}.CleanUp");
        }

        return method;
    }

    private static void Postfix(RunManager __instance)
    {
        try
        {
            // NetService 这时可能已经断开，Detach 内部对注销失败是容忍的。
            ContentBan.Net.BanSync.Detach(__instance.NetService);
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[BanSync] Failed to detach ban-list sync after the run: {ex}");
        }

        try
        {
            ContentBan.Core.BanState.RestoreLocal();
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[BanSync] Failed to restore the local list after the run: {ex}");
        }
    }
}
