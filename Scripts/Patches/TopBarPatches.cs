using ContentBan.UI;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Runs;

namespace ContentBan.Patches;

[HarmonyPatch(typeof(NTopBar), nameof(NTopBar.Initialize))]
internal static class TopBarInitializePatch
{
    private static void Postfix(NTopBar __instance, IRunState runState)
    {
        try
        {
            if (runState?.GameMode == GameMode.Daily)
            {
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
