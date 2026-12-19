using System.Reflection;
using ContentBan.Core;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;

namespace ContentBan;

/// <summary>
/// 模组入口。游戏会扫描带 [ModInitializer] 的程序集并调用指定静态方法。
/// 时序：本方法运行在 ModelDb.Init 之前，所以这里只加载本地配置、打补丁，
/// 任何依赖 ModelDb 的计算都要延迟到真正用到时再做（见 BanState.EnsureCharacterPools）。
/// </summary>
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
            Logger.Info($"[{ModId}] Initialized; {BanState.Count(BanCategory.Character)} character(s) and {BanState.Count(BanCategory.Ancient)} ancient(s) banned locally.");
        }
        catch (Exception ex)
        {
            // 初始化失败不拖垮游戏，但必须留下可排查的日志。
            Logger.Error($"[{ModId}] Initialization failed: {ex}");
        }
    }

    /// <summary>
    /// 逐类型应用 [HarmonyPatch]，而不是 PatchAll：
    /// 目标方法在当前游戏版本缺某个签名时只跳过那一类补丁，不会连带中断其余补丁。
    /// </summary>
    private static void ApplyPatches()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var applied = 0;

        foreach (var type in assembly.GetTypes())
        {
            if (type.GetCustomAttributes(typeof(HarmonyPatch), inherit: true).Length == 0)
            {
                continue;
            }

            try
            {
                if (Harmony.CreateClassProcessor(type).Patch() is { Count: > 0 })
                {
                    applied++;
                }
            }
            catch (Exception ex)
            {
                var inner = ex.InnerException ?? ex;
                Logger.Info($"[Harmony] Skipped {type.FullName}: {inner.Message}");
            }
        }

        Logger.Info($"[Harmony] Applied patches for {applied} class(es).");
    }
}
