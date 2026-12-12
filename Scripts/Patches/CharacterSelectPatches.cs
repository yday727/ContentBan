using System.Reflection;
using ContentBan.Core;
using ContentBan.Net;
using ContentBan.UI;
using HarmonyLib;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;

namespace ContentBan.Patches;

/// <summary>
/// 选人界面相关补丁。
/// 时序依据（0.111.0 反编译源码）：
/// - _Ready 内调用 InitCharacterButtons()，此时按钮已全部创建；
/// - OnSubmenuOpened 会把所有"已解锁"按钮重新 Enable，所以禁用状态必须在这之后再投影一次；
/// - 选中角色走 FocusEntered -> NCharacterSelectButton.Select() -> 代理.SelectCharacter()。
/// </summary>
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

/// <summary>每次打开选人界面都会重设按钮状态，这里再投影一次禁用。</summary>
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

/// <summary>
/// 拦截“选中被禁用角色”。
///
/// 两个游戏版本的签名不同，不能用属性把签名写死：
/// - v0.111.x：<c>SelectCharacter(NCharacterSelectButton charSelectButton, CharacterModel characterModel)</c>
/// - v0.114.x：<c>SelectCharacter(NCharacterSelectButton charSelectButton)</c>
/// 写死任何一边都会在另一边绑定失败（补丁被静默跳过、拦截完全无效）。
/// 这里在运行时按参数个数选目标，Prefix 用 <c>object[] __args</c> 取第一个参数，
/// 角色统一从按钮的 Character 属性读，两种签名都成立。
/// </summary>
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

        Entry.Logger.Info($"[CharacterSelect] SelectCharacter target signature: {picked.GetParameters().Length} parameter(s)");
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
                // 全部角色都被禁时，随机按钮也必须失效，否则开局会落到空列表。
                return BanFilter.HasSelectableCharacter();
            }

            var character = charSelectButton.Character;
            if (character == null || !BanState.IsBannedCharacter(character))
            {
                return true;
            }

            Entry.Logger.Info($"[CharacterSelect] Blocked selection of banned character {character.Id.Entry}");
            return false;
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[CharacterSelect] SelectCharacter interception failed: {ex}");
            return true;
        }
    }
}

/// <summary>
/// 大厅初始化完成后挂上网络接收器。
///
/// 注意：这里**不**在 <c>OnSubmenuClosed</c> 里摘掉接收器。选人界面关闭往往就是"开一局"的瞬间，
/// 一摘会把刚拿到的权威名单标记一起复位，局内又退回本地存档；真正的清理交给
/// <see cref="ContentBan.Net.BanSync.Attach(INetGameService?)"/>（换新连接时丢掉旧连接）。
/// </summary>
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

/// <summary>新玩家连入时，房主主动补发一份当前名单。</summary>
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

/// <summary>把"名单变化"接到当前选人界面的按钮刷新上，界面销毁时自动解绑。</summary>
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
