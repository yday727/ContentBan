using MegaCrit.Sts2.Core.Modding;
using System;
using System.Reflection;

namespace ContentBan.Core;

/// <summary>通过反射接入 0.115.0 的官方 ModStorage；旧版本回退到旧存档路径。</summary>
internal static class ModStorageBridge
{
    public const string DataName = "bans.json";

    private const string TypeName = "MegaCrit.Sts2.Core.Modding.ModStorage";
    private const BindingFlags StaticFlags = BindingFlags.Public | BindingFlags.Static;
    private const BindingFlags InstanceFlags = BindingFlags.Public | BindingFlags.Instance;

    private static bool _resolved;
    private static bool _failureLogged;
    private static object? _instance;
    private static MethodInfo? _readText;
    private static MethodInfo? _writeText;

    public static bool IsOfficial => Resolve() != null;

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

    private static object? Resolve()
    {
        if (_resolved)
        {
            return _instance;
        }

        try
        {
            var type = typeof(ModManager).Assembly.GetType(TypeName, throwOnError: false);
            if (type == null)
            {
                _resolved = true;
                return null;
            }

            var forMethod = type.GetMethod("For", StaticFlags, null, new[] { typeof(string) }, null);
            var readMethod = type.GetMethod("ReadText", InstanceFlags, null, new[] { typeof(string) }, null);
            var writeMethod = type.GetMethod("WriteText", InstanceFlags, null, new[] { typeof(string), typeof(string) }, null);
            if (forMethod == null || readMethod == null || writeMethod == null)
            {
                _resolved = true;
                Entry.Logger.Warn("[BanState] Storage: ModStorage signatures do not match; falling back to the legacy path.");
                return null;
            }

            var instance = forMethod.Invoke(null, new object[] { Entry.ModId });
            if (instance == null)
            {
                LogFailureOnce("ModStorage.For returned null");
                return null;
            }

            _readText = readMethod;
            _writeText = writeMethod;
            _instance = instance;
            _resolved = true;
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
        Entry.Logger.Warn($"[BanState] Storage: failed to bind ModStorage; falling back to the legacy path (will retry): {reason}");
    }

    private static Exception Unwrap(Exception ex) => ex is TargetInvocationException { InnerException: not null } inner
        ? inner.InnerException!
        : ex;
}
