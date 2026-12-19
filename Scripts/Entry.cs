using System.Reflection;
using ContentBan.Core;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;

namespace ContentBan;

/// <summary>模组入口。在 ModelDb 初始化前运行，只加载配置并打补丁。</summary>
[ModInitializer(nameof(Initialize))]
public static class Entry
{
    public const string ModId = "ContentBan";

    public static Logger Logger { get; } = new(ModId, LogType.Generic);

    public static Harmony Harmony { get; } = new($"sts2.mod.{ModId}");

    public static void Initialize()
    {
        try
        {
            BanState.Load();
            ApplyPatches();
        }
        catch (Exception ex)
        {
            Logger.Error($"[{ModId}] Initialization failed: {ex}");
        }
    }

    /// <summary>逐类型应用补丁，单个补丁类型失败不影响其余类型。</summary>
    private static void ApplyPatches()
    {
        var assembly = Assembly.GetExecutingAssembly();
        foreach (var type in assembly.GetTypes())
        {
            if (type.GetCustomAttributes(typeof(HarmonyPatch), inherit: true).Length == 0)
            {
                continue;
            }

            try
            {
                Harmony.CreateClassProcessor(type).Patch();
            }
            catch (Exception ex)
            {
                var inner = ex.InnerException ?? ex;
                Logger.Error($"[Harmony] Failed to patch {type.FullName}: {inner.Message}");
            }
        }
    }
}
