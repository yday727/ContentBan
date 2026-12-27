using System.Reflection;
using ContentBan.Core;
using HarmonyLib;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Unlocks;

namespace ContentBan.Patches;

[HarmonyPatch(typeof(StartRunLobby), "ChangeCharacter")]
internal static class ChangeCharacterPatch
{
    private static void Prefix(StartRunLobby __instance, ulong playerId, ref CharacterModel character)
    {
        try
        {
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

            var replacement = BanFilter.PickReplacementFor(character.Id.Entry, playerId, BeginRunLocallyPatch.CurrentSeed);
            if (replacement != null)
            {
                character = replacement;
            }
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[Lobby] ChangeCharacter prefix replacement failed: {ex}");
        }
    }
}

[HarmonyPatch(typeof(StartRunLobby), "BeginRunLocally")]
internal static class BeginRunLocallyPatch
{
    internal static string? CurrentSeed { get; private set; }

    private static void Prefix(StartRunLobby __instance, string seed)
    {
        if (__instance.GameMode == GameMode.Daily)
        {
            return;
        }

        CurrentSeed = seed;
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
        CurrentSeed = null;
        if (__instance.GameMode == GameMode.Daily || BanState.Count(BanCategory.Character) == 0)
        {
            return;
        }

        try
        {
            foreach (var player in __instance.Players)
            {
                if (player.character != null && BanState.IsBannedCharacter(player.character))
                {
                    Entry.Logger.Warn($"[Lobby] Player {player.id} still holds banned character {player.character.Id.Entry}.");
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
        }
    }
}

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
                    FilterList(rooms.events, BanFilter.IsEventBanned);
                    FilterList(rooms.normalEncounters, BanFilter.IsEncounterBanned);
                    FilterList(rooms.eliteEncounters, BanFilter.IsEncounterBanned);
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

    private static void FilterAncient(ActModel act)
    {
        var rooms = GetRooms(act);
        if (rooms == null || !rooms.HasAncient)
        {
            return;
        }

        var chosen = rooms.Ancient;
        if (chosen == null || !BanFilter.IsAncientBanned(chosen))
        {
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
            return;
        }

        string seed = string.Empty;
        try
        {
            seed = RunManager.Instance?.DebugOnlyGetState()?.Rng.StringSeed ?? string.Empty;
        }
        catch
        {
            // 取不到种子时退回不依赖种子的哈希。
        }

        var replacement = BanFilter.PickReplacementAncient(chosen.Id.Entry, act.Id.Entry, seed, candidates);
        if (replacement != null)
        {
            rooms.Ancient = replacement;
        }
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

        List<AncientEventModel>? shared = null;
        try
        {
            var field = AccessTools.Field(typeof(ActModel), "_sharedAncientSubset");
            shared = field?.GetValue(act) as List<AncientEventModel>;
        }
        catch
        {
            // 取不到时只按专属先古处理。
        }

        return (unlocked ?? []).Concat(shared ?? []);
    }

    private static void FilterList<T>(List<T> list, Func<T, bool> isBanned) where T : class
    {
        if (list.Count == 0)
        {
            return;
        }

        var allowed = list.Where(item => item == null || !isBanned(item)).ToList();
        if (allowed.Count == list.Count || allowed.Count == 0)
        {
            return;
        }

        list.Clear();
        list.AddRange(allowed);
    }
}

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
