using ContentBan.UI;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Runs;

namespace ContentBan.Patches;

/// <summary>
/// 每局开局时把“禁用中”指示图标挂到顶栏。
/// `NTopBar.Initialize(IRunState)` 在开局或读档时调用一次，顶栏本身在房间之间不重建。
/// </summary>
[HarmonyPatch(typeof(NTopBar), nameof(NTopBar.Initialize))]
internal static class TopBarInitializePatch
{
    private static void Postfix(NTopBar __instance, IRunState runState)
    {
        try
        {
            if (runState?.GameMode == GameMode.Daily)
            {
                // 每日挑战不应用禁用，也就不需要指示。
                return;
            }

            TopBarBanIcon.Attach(__instance);
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[TopBar] Post-Initialize processing failed: {ex}");
        }
    }
}
