using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Runs;

namespace ContentBan.Core;

/// <summary>判断当前是否处于局内，以及禁用是否应在此模式生效。</summary>
public static class RunScope
{
    public static bool IsRunActive
    {
        get
        {
            try
            {
                return NRun.Instance != null;
            }
            catch
            {
                return false;
            }
        }
    }

    public static bool IsDailyRun
    {
        get
        {
            try
            {
                return RunManager.Instance?.DebugOnlyGetState()?.GameMode == GameMode.Daily;
            }
            catch
            {
                return false;
            }
        }
    }

    public static bool BansApplyInRun => IsRunActive && !IsDailyRun;

    private const double HostAckTimeoutSeconds = 20;

    private static INetGameService? _authorityService;
    private static INetGameService? _hostService;
    private static readonly HashSet<ulong> _ackedPeers = new();
    private static double _hostWaitSince;
    private static double _hostWaitWarnedAt;

    /// <summary>当前局两端是否已对齐同一份名单；未对齐时两端都不应用禁用。</summary>
    public static bool IsAuthorityReady
    {
        get
        {
            try
            {
                if (!IsRunActive)
                {
                    return true;
                }

                var service = RunManager.Instance?.NetService;
                if (service == null)
                {
                    return true;
                }

                if (service.Type == NetGameType.Client)
                {
                    return ReferenceEquals(_authorityService, service);
                }

                if (service.Type == NetGameType.Host)
                {
                    return AreAllClientsAcked(service);
                }

                return true;
            }
            catch
            {
                return true;
            }
        }
    }

    public static bool IsAuthorityService(INetGameService? service)
        => service != null && ReferenceEquals(_authorityService, service);

    public static void MarkLobbyAuthorityReady(INetGameService? service)
    {
        _authorityService = service;
    }

    public static bool MarkHostPeerAcked(INetGameService? service, ulong peerId)
    {
        if (service == null)
        {
            return false;
        }

        if (!ReferenceEquals(_hostService, service))
        {
            BeginHostSession(service);
        }

        return _ackedPeers.Add(peerId);
    }

    public static int CountPendingPeers(INetGameService? service)
    {
        if (service == null || service.Type != NetGameType.Host || service is not INetHostGameService host)
        {
            return 0;
        }

        if (!ReferenceEquals(_hostService, service))
        {
            BeginHostSession(service);
        }

        try
        {
            var netHost = host.NetHost;
            if (netHost == null)
            {
                return 0;
            }

            var pending = 0;
            foreach (var peerId in netHost.ConnectedPeerIds)
            {
                if (!_ackedPeers.Contains(peerId))
                {
                    pending++;
                }
            }

            return pending;
        }
        catch
        {
            return 0;
        }
    }

    public static void ResetLobbyAuthority()
    {
        _authorityService = null;
        _hostService = null;
        _ackedPeers.Clear();
        _hostWaitSince = 0;
        _hostWaitWarnedAt = 0;
    }

    private static bool AreAllClientsAcked(INetGameService service)
    {
        if (!ReferenceEquals(_hostService, service))
        {
            BeginHostSession(service);
        }

        var pending = CountPendingPeers(service);
        if (pending == 0)
        {
            return true;
        }

        var now = NowSeconds();
        if (_hostWaitWarnedAt <= 0 && now - _hostWaitSince > HostAckTimeoutSeconds)
        {
            _hostWaitWarnedAt = now;
            Entry.Logger.Warn(
                $"[BanSync] Waited over {HostAckTimeoutSeconds:0}s for {pending} client(s) to confirm the ban list: bans stay inactive this run.");
        }

        return false;
    }

    private static void BeginHostSession(INetGameService service)
    {
        _hostService = service;
        _ackedPeers.Clear();
        _hostWaitSince = NowSeconds();
        _hostWaitWarnedAt = 0;
    }

    private static double NowSeconds()
    {
        try
        {
            return Godot.Time.GetTicksMsec() / 1000.0;
        }
        catch
        {
            return 0;
        }
    }

    public static bool BansAffectSharedState => BansApplyInRun && IsAuthorityReady;
}
