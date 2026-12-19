using System.Reflection;
using ContentBan.Core;
using ContentBan.Net;
using ContentBan.UI;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;

namespace ContentBan.Patches;

[HarmonyPatch(typeof(NCharacterSelectScreen), nameof(NCharacterSelectScreen._Ready))]
internal static class CharacterSelectReadyPatch
{
    private static void Postfix(NCharacterSelectScreen __instance)
    {
        try
        {
            PoolPageUi.EnsureEntryButton(__instance);
            PoolPageUi.RefreshCharacterButtons(__instance);
            ScreenBinding.Bind(__instance);
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[CharacterSelect] Post-_Ready processing failed: {ex}");
        }
    }
}

[HarmonyPatch(typeof(NCharacterSelectScreen), nameof(NCharacterSelectScreen.OnSubmenuOpened))]
internal static class CharacterSelectOpenedPatch
{
    private static void Postfix(NCharacterSelectScreen __instance)
    {
        try
        {
            PoolPageUi.EnsureEntryButton(__instance);
            PoolPageUi.RefreshCharacterButtons(__instance);
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[CharacterSelect] Post-OnSubmenuOpened processing failed: {ex}");
        }
    }
}

/// <summary>拦截选中被禁角色。SelectCharacter 的签名随游戏版本变化，运行时按参数个数定位。</summary>
[HarmonyPatch]
internal static class CharacterSelectSelectPatch
{
    private static MethodBase TargetMethod()
    {
        var candidates = AccessTools.GetDeclaredMethods(typeof(NCharacterSelectScreen))
            .Where(m => m.Name == "SelectCharacter" && !m.IsAbstract && !m.IsGenericMethodDefinition)
            .ToList();

        var picked = candidates.FirstOrDefault(m => m.GetParameters().Length == 2)
                     ?? candidates.FirstOrDefault(m => m.GetParameters().Length == 1);

        if (picked == null)
        {
            throw new MissingMethodException($"{nameof(NCharacterSelectScreen)}.SelectCharacter");
        }

        return picked;
    }

    private static bool Prefix(object[] __args)
    {
        try
        {
            var charSelectButton = __args is { Length: > 0 } ? __args[0] as NCharacterSelectButton : null;
            if (charSelectButton == null)
            {
                return true;
            }

            if (charSelectButton.IsRandom)
            {
                return BanFilter.HasSelectableCharacter();
            }

            var character = charSelectButton.Character;
            return character == null || !BanState.IsBannedCharacter(character);
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[CharacterSelect] SelectCharacter interception failed: {ex}");
            return true;
        }
    }
}

[HarmonyPatch(typeof(NCharacterSelectScreen), "AfterInitialized")]
internal static class CharacterSelectInitializedPatch
{
    private static void Postfix(NCharacterSelectScreen __instance)
    {
        try
        {
            BanSync.Attach(__instance.Lobby);
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[CharacterSelect] Failed to attach ban-list sync: {ex}");
        }
    }
}

[HarmonyPatch(typeof(NCharacterSelectScreen), nameof(NCharacterSelectScreen.PlayerConnected))]
internal static class CharacterSelectPlayerConnectedPatch
{
    private static void Postfix(NCharacterSelectScreen __instance, MegaCrit.Sts2.Core.Entities.Multiplayer.StartRunLobbyPlayer player)
    {
        try
        {
            if (BanSync.IsHost(__instance.Lobby))
            {
                BanSync.SendSnapshotTo(__instance.Lobby, player.id);
            }
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[CharacterSelect] Failed to sync on player join: {ex}");
        }
    }
}

internal static class ScreenBinding
{
    private static readonly Dictionary<NCharacterSelectScreen, Action> Subscribers = new();

    public static void Bind(NCharacterSelectScreen screen)
    {
        if (Subscribers.ContainsKey(screen))
        {
            return;
        }

        Action handler = () =>
        {
            try
            {
                if (Godot.GodotObject.IsInstanceValid(screen))
                {
                    PoolPageUi.RefreshCharacterButtons(screen);
                }
            }
            catch (Exception ex)
            {
                Entry.Logger.Error($"[CharacterSelect] Failed to refresh buttons: {ex}");
            }
        };

        BanState.Changed += handler;
        Subscribers[screen] = handler;

        screen.TreeExiting += () =>
        {
            BanState.Changed -= handler;
            Subscribers.Remove(screen);
        };
    }
}
