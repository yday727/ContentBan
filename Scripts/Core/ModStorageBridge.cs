using System;
using System.Reflection;
using MegaCrit.Sts2.Core.Modding;

namespace ContentBan.Core;

/// <summary>
/// 官方模组存储（0.115.0 起的 <c>MegaCrit.Sts2.Core.Modding.ModStorage</c>）接入层。
///
/// 为什么用反射而不是直接引用：本模组一份源码要分别对着 0.111.1 / 0.114.0 / 0.115.0
/// 三套参照程序集编译，而 ModStorage 只存在于 0.115.0。直接引用会让旧版本编译失败，
/// 所以这里按类型名取；运行时没有这个类型就退回旧路径（user://mods/&lt;id&gt;/bans.json）。
///
/// 只调用 0.115.0 反编译源码里确认过的三个公开成员：
/// <c>static ModStorage For(string modId)</c>、<c>string? ReadText(string name)</c>、
/// <c>bool WriteText(string name, string text)</c>。签名对不上时整体放弃官方路径并留下日志，
/// 不做"猜一个能调通的重载"这种兜底。
/// </summary>
internal static class ModStorageBridge
{
    /// <summary>数据名。官方会落在 mod_data/&lt;modId&gt;/data/bans.json。</summary>
    public const string DataName = "bans.json";

    private const string TypeName = "MegaCrit.Sts2.Core.Modding.ModStorage";
    private const BindingFlags StaticFlags = BindingFlags.Public | BindingFlags.Static;
    private const BindingFlags InstanceFlags = BindingFlags.Public | BindingFlags.Instance;

    private static bool _resolved;
    private static bool _failureLogged;
    private static object? _instance;
    private static MethodInfo? _readText;
    private static MethodInfo? _writeText;

    /// <summary>
    /// 官方 API 是否可用。第一次访问时解析并缓存结果，同时打一条说明走哪条存储路径的日志。
    /// </summary>
    public static bool IsOfficial => Resolve() != null;

    /// <summary>读官方存储里的名单；文件不存在或读取失败返回 null。</summary>
    public static string? ReadText()
    {
        var instance = Resolve();
        if (instance == null || _readText == null)
        {
            return null;
        }

        try
        {
            return _readText.Invoke(instance, new object[] { DataName }) as string;
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[BanState] Failed to read official storage: {Unwrap(ex).Message}");
            return null;
        }
    }

    /// <summary>写官方存储；失败返回 false（调用方负责打日志，不静默吞掉）。</summary>
    public static bool WriteText(string text)
    {
        var instance = Resolve();
        if (instance == null || _writeText == null)
        {
            return false;
        }

        try
        {
            return _writeText.Invoke(instance, new object[] { DataName, text }) is true;
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[BanState] Failed to write official storage: {Unwrap(ex).Message}");
            return false;
        }
    }

    /// <summary>
    /// 解析并缓存。永久性条件（没有这个类型 / 签名不符）才标记为已解析；
    /// <c>For()</c> 抛异常这类可能和调用时机有关的情况不缓存，留给下一次调用重试（日志只打一次），
    /// 否则一次早期失败会让整个会话都退回旧路径。
    /// </summary>
    private static object? Resolve()
    {
        if (_resolved)
        {
            return _instance;
        }

        try
        {
            // ModManager 三个目标版本都有，借它的程序集按名字找 ModStorage，
            // 避免在旧版本上写 typeof(ModStorage) 导致编译失败。
            var type = typeof(ModManager).Assembly.GetType(TypeName, throwOnError: false);
            if (type == null)
            {
                _resolved = true;
                Entry.Logger.Info(
                    $"[BanState] Storage: ModStorage is not present in this game version (pre-0.115.0); continuing with user://mods/{Entry.ModId}/bans.json.");
                return null;
            }

            var forMethod = type.GetMethod("For", StaticFlags, null, new[] { typeof(string) }, null);
            var readMethod = type.GetMethod("ReadText", InstanceFlags, null, new[] { typeof(string) }, null);
            var writeMethod = type.GetMethod("WriteText", InstanceFlags, null, new[] { typeof(string), typeof(string) }, null);
            if (forMethod == null || readMethod == null || writeMethod == null)
            {
                _resolved = true;
                Entry.Logger.Warn("[BanState] Storage: ModStorage exists but the For/ReadText/WriteText signatures do not match; falling back to the legacy path.");
                return null;
            }

            var instance = forMethod.Invoke(null, new object[] { Entry.ModId });
            if (instance == null)
            {
                LogFailureOnce("ModStorage.For 返回空");
                return null;
            }

            _readText = readMethod;
            _writeText = writeMethod;
            _instance = instance;
            _resolved = true;
            Entry.Logger.Info("[BanState] Storage: reading and writing bans.json via official ModStorage.");
            return instance;
        }
        catch (Exception ex)
        {
            LogFailureOnce(Unwrap(ex).Message);
            return null;
        }
    }

    private static void LogFailureOnce(string reason)
    {
        if (_failureLogged)
        {
            return;
        }

        _failureLogged = true;
        Entry.Logger.Warn($"[BanState] Storage: failed to bind ModStorage; falling back to the legacy path for now (will retry on next read/write): {reason}");
    }

    private static Exception Unwrap(Exception ex) => ex is TargetInvocationException { InnerException: not null } inner
        ? inner.InnerException!
        : ex;
}
