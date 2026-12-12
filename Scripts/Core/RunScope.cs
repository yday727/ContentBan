using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Runs;

namespace ContentBan.Core;

/// <summary>
/// 判断当前是否处在"一局进行中"，以及这一局是否属于不适合应用禁用名单的模式。
///
/// 用途：局内禁用被禁角色时，很多效果会自己从"所有角色 / 已解锁角色"里挑牌池
/// （万花筒、海玻璃、色彩哲学家等）。这些调用必须在局内被收紧，
/// 而角色选择界面本身也在用同一份数据判断解锁/锁定状态，那里不能收紧，
/// 否则被禁角色会被误画成"未解锁"，还可能触发解锁动画。
///
/// 每日挑战（Daily）使用固定种子与角色，任何禁用替换都会破坏它的定义，
/// 因此 Daily 一律不应用禁用。
/// </summary>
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

    /// <summary>当前进行中的是每日挑战。取不到运行状态时按 false 处理。</summary>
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

    /// <summary>禁用名单是否应在此刻的局内生效。</summary>
    public static bool BansApplyInRun => IsRunActive && !IsDailyRun;

    // ------------------------------------------------------------ 联机一致性

    /// <summary>房主等待所有客户端确认名单的最长时间（秒），超过只在日志里告警一次。</summary>
    private const double HostAckTimeoutSeconds = 20;

    /// <summary>客户端：已经拿到过房主快照的那个连接实例。</summary>
    private static INetGameService? _authorityService;

    /// <summary>房主：当前正在协调"等客户端确认"的那个连接实例。</summary>
    private static INetGameService? _hostService;

    /// <summary>房主：已经回过 ACK 的客户端 peerId。按 peerId 而不是人数记，重连换 peerId 不会误判。</summary>
    private static readonly HashSet<ulong> _ackedPeers = new();

    private static double _hostWaitSince;
    private static double _hostWaitWarnedAt;

    /// <summary>
    /// 当前局「两端是否已经用同一份名单」。
    ///
    /// 游戏本体是"两端各自模拟 + 共享随机数"，同一个随机值落在不同候选集上必然解析出不同的牌，
    /// 直接表现是 checksum 分叉、房间以 StateDivergence 断开。所以能不能应用禁用，
    /// 取决于两端是否**对齐**，而不是取决于本地存档里写了什么。
    ///
    /// - 单机 / 回放：本地就是权威，恒就绪；
    /// - 客户端：收到房主全量快照后就绪；
    /// - 房主：所有已连接客户端都回过 ACK 后才就绪。
    ///
    /// 房主这一条不能省。只让客户端"未就绪不过滤"，一旦同步失败就变成
    /// "房主按本地名单过滤 / 客户端不过滤"，那是比两端各按本地名单**更必然**的不对称。
    /// 任一侧没对齐就两端都不生效——宁可禁用不生效，也不能两端算得不一样。
    ///
    /// 判定按**连接实例**而不是 NetId：同一个玩家换房时 NetId 可能相同，
    /// 用 NetId 会把上一局的"已就绪"带进新局。
    /// </summary>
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

    /// <summary>指定连接是否已经拿到了房主的权威名单（大厅阶段 RunManager 还没有 NetService 时也能问）。</summary>
    public static bool IsAuthorityService(INetGameService? service)
        => service != null && ReferenceEquals(_authorityService, service);

    /// <summary>客户端收到房主全量快照后调用。</summary>
    public static void MarkLobbyAuthorityReady(INetGameService? service)
    {
        _authorityService = service;
    }

    /// <summary>房主收到某个客户端的 ACK 后调用。返回 true 表示这个 peer 是新确认的。</summary>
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

    /// <summary>还剩几个已连接客户端没确认；单人、取不到连接或已全部确认时返回 0。</summary>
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
            // 不用 INetHostGameService.ConnectedPeers：0.111.1 没有这个成员，
            // 而两个版本的 NetHost.ConnectedPeerIds 都在，取到的也是同一批 SteamID64。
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
            // 连接正在拆除时枚举可能抛异常；此时按"没有远程玩家"处理，
            // 反正下一局 ResetLobbyAuthority 会把状态清干净。
            return 0;
        }
    }

    /// <summary>离开大厅 / 断开连接时调用，避免把上一局的状态带到下一局。</summary>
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

        // 一直没确认（对端是旧版本、报文丢失、或客户端提前走了）时只告警一次：
        // 这时禁用整体不生效，但两端算法一致，不会分叉。
        var now = NowSeconds();
        if (_hostWaitWarnedAt <= 0 && now - _hostWaitSince > HostAckTimeoutSeconds)
        {
            _hostWaitWarnedAt = now;
            Entry.Logger.Warn(
                $"[BanSync] Waited over {HostAckTimeoutSeconds:0}s for {pending} client(s) to confirm the ban list: bans stay inactive this run (both sides remain consistent, no divergence).");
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

    /// <summary>禁用是否应作用于**会改变共享随机候选集**的计算（卡池、跨角色取牌等）。</summary>
    public static bool BansAffectSharedState => BansApplyInRun && IsAuthorityReady;
}
