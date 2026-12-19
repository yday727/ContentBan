using ContentBan.Core;
using Godot;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;

namespace ContentBan.Net;

/// <summary>
/// 名单的网络同步。
/// 房主是唯一写入方：本地改动后广播全量快照；有新玩家连入时单独补发一次。
/// 客户端只注册接收器，收到后整体替换本地名单（只读展示），并通过 <see cref="BanState.Changed"/> 驱动 UI。
///
/// 联机一致性：客户端在收到房主快照之前，用本地存档参与过滤会让两端算出不同的候选集，
/// 而游戏本体是"各自模拟 + 共享随机数"，同一个随机值落到不同候选集上就必然分叉。
/// 因此这里除了同步名单，还负责告诉 <see cref="RunScope"/>「权威名单是否已就绪」。
///
/// 挂载点：
/// - 只挂 <c>NCharacterSelectScreen</c> 会漏掉"继续游戏/读档联机"——那条路走的是
///   <c>LoadRunLobby</c>，根本不经过选人界面，结果是两端零条 [BanSync] 日志、名单一直不同步；
/// - 也不能挂在 <c>RunManager.SetUpSavedMultiplayer</c> 的 Postfix 上：它是 async，
///   Postfix 在状态机第一个 await 处就返回，此时 <c>RunManager.NetService</c> 还是 null；
/// - 统一挂 <c>RunManager.InitializeShared(INetGameService, ...)</c> 的 Postfix 才能覆盖
///   新开局 / 读档联机 / 单人 / 回放全部入口（两个版本签名一致）。
/// </summary>
public static class BanSync
{
    /// <summary>报文协议版本。两端 ContentBan 版本不一致时用来拒绝解析，避免把旧报文读成新结构。</summary>
    private const int ProtocolVersion = 3;

    /// <summary>客户端请求快照的最大次数（首次 + 重试）。</summary>
    private const int MaxRequestAttempts = 8;

    /// <summary>两次请求的最小间隔（秒）。</summary>
    private const double RequestRetrySeconds = 1.5;

    private sealed class Attachment
    {
        public MessageHandlerDelegate<BanListSyncMessage>? Sync;
        public MessageHandlerDelegate<BanListRequestMessage>? Request;
        public MessageHandlerDelegate<BanListAckMessage>? Ack;
    }

    private static readonly Dictionary<INetGameService, Attachment> Attachments = new();

    /// <summary>客户端已发出请求、正在等房主快照。</summary>
    private static bool _awaitingSnapshot;

    private static int _requestAttempts;
    private static double _lastRequestAt;

    /// <summary>正在等快照的连接。不读 <c>RunManager.NetService</c>：大厅阶段它还是 null。</summary>
    private static INetGameService? _awaitingService;

    /// <summary>重试用的每帧回调，只有客户端等快照期间才挂。</summary>
    private static SceneTree? _pump;

    /// <summary>选人界面的薄重载（那里只有 lobby 引用）。</summary>
    public static void Attach(StartRunLobby? lobby) => Attach(lobby?.NetService);

    public static void Attach(INetGameService? service)
    {
        if (service == null)
        {
            return;
        }

        if (Attachments.ContainsKey(service))
        {
            // 同一局先在大厅挂过（选人界面），进局时走这里，只补一次"还没就绪就再要"。
            EnsureStarted(service);
            return;
        }

        // 新一局用新的网络服务，旧连接上的处理器没有意义，顺手清掉并复位权威状态。
        DropOtherServices(service);

        // 上一局如果是客户端，内存里还是房主的镜像名单；开新局前必须先换回自己的，
        // 否则单人开局会拿房主的名单过滤（而且这时是"本地存档"的身份，可能被写盘）。
        BanState.RestoreLocal();

        var attachment = new Attachment();

        attachment.Sync = (message, senderId) =>
        {
            try
            {
                Apply(message, service, senderId);
            }
            catch (Exception ex)
            {
                Entry.Logger.Error($"[BanSync] Failed to apply host ban list (from {senderId}): {ex}");
            }
        };

        attachment.Request = (_, senderId) =>
        {
            try
            {
                if (service.Type != NetGameType.Client)
                {
                    SendSnapshotTo(service, senderId);
                }
            }
            catch (Exception ex)
            {
                Entry.Logger.Error($"[BanSync] Failed to answer ban-list request: {ex}");
            }
        };

        attachment.Ack = (message, senderId) =>
        {
            try
            {
                OnAck(service, message, senderId);
            }
            catch (Exception ex)
            {
                Entry.Logger.Error($"[BanSync] Failed to handle ban-list ack (from {senderId}): {ex}");
            }
        };

        try
        {
            service.RegisterMessageHandler(attachment.Sync);
            service.RegisterMessageHandler(attachment.Request);
            service.RegisterMessageHandler(attachment.Ack);
            Attachments[service] = attachment;
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[BanSync] Failed to register ban-list message handlers: {ex}");
            return;
        }

        Entry.Logger.Info($"[BanSync] Ban-list sync attached: type={service.Type}, netId={service.NetId}{DescribeMessageIds()}.");
        EnsureStarted(service);
    }

    private static void EnsureStarted(INetGameService service)
    {
        if (service.Type == NetGameType.Client)
        {
            if (!RunScope.IsAuthorityService(service))
            {
                RequestSnapshot(service);
            }

            return;
        }

        // 房主 / 单机：本地存档即权威，但联机时还要等客户端确认——
        // 这条判断在 RunScope.IsAuthorityReady 里，这里只负责把快照主动送出去。
        if (service.Type == NetGameType.Host)
        {
            // 客户端可能已经在局内、处理器也注册好了，但还没发请求；主动推一次能省掉一个重试周期。
            // 反过来如果它还没注册好，报文会进缓冲队列，注册完成后自动投递。
            Send(service, BuildSnapshot());

            var pending = RunScope.CountPendingPeers(service);
            var snapshot = BuildSnapshot();
            Entry.Logger.Info(
                $"[BanSync] Host broadcast the ban list ({snapshot.characters.Count} character(s), {snapshot.ancients.Count} ancient(s)," +
                $" fingerprint={SnapshotFingerprint(snapshot)}), waiting for {pending} client(s) to confirm.");
        }
    }

    /// <summary>
    /// 客户端请求一次全量快照。
    /// 网络服务可能刚连上、消息通道尚未就绪，失败要留日志并允许后续重试，
    /// 不能静默失败——那会让客户端一直用本地存档过滤，最终变成 checksum 分叉。
    /// </summary>
    public static void RequestSnapshot(INetGameService? service)
    {
        if (service == null || service.Type != NetGameType.Client || !service.IsConnected)
        {
            return;
        }

        _awaitingSnapshot = true;
        _awaitingService = service;
        _requestAttempts = 0;
        _lastRequestAt = 0;

        SendRequest(service);
        StartPump();
    }

    private static void SendRequest(INetGameService service)
    {
        try
        {
            service.SendMessage(default(BanListRequestMessage));
            _requestAttempts++;
            _lastRequestAt = Time.GetTicksMsec() / 1000.0;
            Entry.Logger.Info($"[BanSync] Requested ban-list snapshot from host (netId={service.NetId}, attempt {_requestAttempts}).");
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[BanSync] Failed to send ban-list request: {ex}");
        }
    }

    private static void StartPump()
    {
        if (_pump != null)
        {
            return;
        }

        try
        {
            if (Engine.GetMainLoop() is not SceneTree tree)
            {
                return;
            }

            _pump = tree;
            tree.ProcessFrame += OnProcessFrame;
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[BanSync] Failed to start the ban-list retry loop: {ex}");
        }
    }

    private static void StopPump()
    {
        _awaitingService = null;

        var tree = _pump;
        _pump = null;
        if (tree == null)
        {
            return;
        }

        try
        {
            if (GodotObject.IsInstanceValid(tree))
            {
                tree.ProcessFrame -= OnProcessFrame;
            }
        }
        catch
        {
            // 主循环正在退出时无所谓。
        }
    }

    /// <summary>
    /// 等快照期间每帧检查一次：没收到就按间隔补发请求。
    /// 用帧回调而不是计时器，保证发送发生在主线程、且能随游戏主循环一起停。
    /// </summary>
    private static void OnProcessFrame()
    {
        try
        {
            if (!_awaitingSnapshot)
            {
                StopPump();
                return;
            }

            var service = _awaitingService;
            if (service == null || service.Type != NetGameType.Client || !service.IsConnected)
            {
                _awaitingSnapshot = false;
                StopPump();
                return;
            }

            if (RunScope.IsAuthorityService(service))
            {
                _awaitingSnapshot = false;
                StopPump();
                return;
            }

            var now = Time.GetTicksMsec() / 1000.0;
            if (now - _lastRequestAt < RequestRetrySeconds)
            {
                return;
            }

            if (_requestAttempts >= MaxRequestAttempts)
            {
                // 宁可不生效也不分叉，但必须让用户能从日志看出"禁用这局没生效"。
                Entry.Logger.Error($"[BanSync] No ban list received after {MaxRequestAttempts} requests: bans are inactive this run.");
                _awaitingSnapshot = false;
                StopPump();
                return;
            }

            SendRequest(service);
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[BanSync] Ban-list retry failed: {ex}");
            StopPump();
        }
    }

    public static void Detach(INetGameService? service)
    {
        if (service == null)
        {
            return;
        }

        if (Attachments.Remove(service, out var attachment))
        {
            try
            {
                if (attachment.Sync != null)
                {
                    service.UnregisterMessageHandler(attachment.Sync);
                }

                if (attachment.Request != null)
                {
                    service.UnregisterMessageHandler(attachment.Request);
                }

                if (attachment.Ack != null)
                {
                    service.UnregisterMessageHandler(attachment.Ack);
                }
            }
            catch
            {
                // 连接已断开时注销失败无所谓。
            }
        }

        // 断开后下一局要重新对齐：客户端重新要快照，房主重新等 ACK。
        // 这里无条件复位（不按 IsAuthorityService 判断）：房主侧从来不设 _authorityService，
        // 按那个条件会漏掉房主，把上一局的 ACK 带进下一局。
        RunScope.ResetLobbyAuthority();
        _awaitingSnapshot = false;
        StopPump();

        // 离开联机后内存里不该再留着房主的名单。
        BanState.RestoreLocal();
    }

    private static void DropOtherServices(INetGameService keep)
    {
        List<INetGameService>? stale = null;
        foreach (var service in Attachments.Keys)
        {
            if (!ReferenceEquals(service, keep))
            {
                (stale ??= []).Add(service);
            }
        }

        if (stale == null)
        {
            return;
        }

        foreach (var service in stale)
        {
            Detach(service);
        }
    }

    /// <summary>当前连接是否由本机作为房主（含单人）。</summary>
    public static bool IsHost(StartRunLobby? lobby) => IsHost(lobby?.NetService);

    public static bool IsHost(INetGameService? service) => service != null && service.Type != NetGameType.Client;

    /// <summary>房主本地改动后调用；客户端调用无效。</summary>
    public static void Broadcast(StartRunLobby? lobby) => Broadcast(lobby?.NetService);

    public static void Broadcast(INetGameService? service)
    {
        if (service == null || service.Type != NetGameType.Host || !service.IsConnected)
        {
            return;
        }

        Send(service, BuildSnapshot());
    }

    /// <summary>新玩家连入时补发当前名单。</summary>
    public static void SendSnapshotTo(StartRunLobby? lobby, ulong peerId) => SendSnapshotTo(lobby?.NetService, peerId);

    public static void SendSnapshotTo(INetGameService? service, ulong peerId)
    {
        if (service == null || service.Type != NetGameType.Host || !service.IsConnected)
        {
            return;
        }

        if (peerId == service.NetId)
        {
            return;
        }

        Send(service, BuildSnapshot(), peerId);
    }

    private static void Send(INetGameService service, BanListSyncMessage message, ulong? peerId = null)
    {
        try
        {
            if (peerId.HasValue)
            {
                service.SendMessage(message, peerId.Value);
            }
            else
            {
                service.SendMessage(message);
            }
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[BanSync] Failed to send ban list: {ex}");
        }
    }

    /// <summary>
    /// 名单指纹：角色名排序后用 FNV-1a 折成一个短哈希。
    /// 两端日志里的指纹一致，就说明过滤结果是同一个，排查联机分叉时不必再去翻整份诊断包。
    /// </summary>
    public static string Fingerprint(IEnumerable<string> entries)
    {
        var ordered = entries.Where(static s => !string.IsNullOrEmpty(s)).OrderBy(static s => s, StringComparer.Ordinal).ToList();
        var hash = 2166136261u;
        foreach (var entry in ordered)
        {
            foreach (var ch in entry)
            {
                hash = (hash ^ ch) * 16777619u;
            }

            hash = (hash ^ '\u0001') * 16777619u;
        }

        return $"{ordered.Count}:{hash:x8}";
    }

    private static BanListSyncMessage BuildSnapshot()
    {
        return new BanListSyncMessage
        {
            version = ProtocolVersion,
            filterCards = BanState.FilterCharacterCards,
            characters = BanState.GetBanned(BanCategory.Character).ToList(),
            cards = BanState.GetBanned(BanCategory.Card).ToList(),
            relics = BanState.GetBanned(BanCategory.Relic).ToList(),
            potions = BanState.GetBanned(BanCategory.Potion).ToList(),
            events = BanState.GetBanned(BanCategory.Event).ToList(),
            encounters = BanState.GetBanned(BanCategory.Encounter).ToList(),
            monsters = BanState.GetBanned(BanCategory.Monster).ToList(),
            ancients = BanState.GetBanned(BanCategory.Ancient).ToList(),
        };
    }

    /// <summary>
    /// 整份名单的指纹：角色与先古分别加前缀后一起折成短哈希。
    /// 两端日志一致，说明双方应用的是同一份名单。
    /// </summary>
    private static string SnapshotFingerprint(BanListSyncMessage message)
        => Fingerprint(
            (message.characters ?? []).Select(static e => "c:" + e)
            .Concat((message.ancients ?? []).Select(static e => "a:" + e)));

    private static void Apply(BanListSyncMessage message, INetGameService service, ulong senderId)
    {
        if (message.version != ProtocolVersion)
        {
            // 消息类型 ID 由"全部 INetMessage 类型名排序"决定，两端 gameplay 模组集合一致时才是同一个 ID。
            // 万一解出错位的报文，这里靠版本号挡住，不让它污染本地名单。
            Entry.Logger.Error($"[BanSync] Rejected host ban list (from {senderId}): message version {message.version}, expected {ProtocolVersion}. ContentBan versions may differ between peers.");
            return;
        }

        var snapshot = new Dictionary<BanCategory, IReadOnlyList<string>>
        {
            [BanCategory.Character] = message.characters ?? [],
            [BanCategory.Card] = message.cards ?? [],
            [BanCategory.Relic] = message.relics ?? [],
            [BanCategory.Potion] = message.potions ?? [],
            [BanCategory.Event] = message.events ?? [],
            [BanCategory.Encounter] = message.encounters ?? [],
            [BanCategory.Monster] = message.monsters ?? [],
            [BanCategory.Ancient] = message.ancients ?? [],
        };

        // 进镜像态：内存换成房主的名单，但绝不写盘；退出联机时由 RestoreLocal 恢复。
        BanState.ApplyRemote(snapshot, message.filterCards);

        var fingerprint = SnapshotFingerprint(message);

        // 先把 ACK 发出去、再标记就绪：房主收到 ACK 后才开始过滤，让客户端的生效时间
        // 落在房主之后，把"一端过滤、一端不过滤"的窗口压到最小。
        if (service.Type == NetGameType.Client)
        {
            SendAck(service, fingerprint);
        }

        // 拿到权威快照后，客户端才可以开始应用过滤。
        // 这里按"实际收到报文的连接"标记，不依赖 RunManager.NetService 是否已赋值：
        // 大厅阶段（选人界面）RunManager 还没有 NetService。
        RunScope.MarkLobbyAuthorityReady(service);
        _awaitingSnapshot = false;
        StopPump();

        Entry.Logger.Info(
            $"[BanSync] Received host ban list: {snapshot[BanCategory.Character].Count} character(s)," +
            $" {snapshot[BanCategory.Ancient].Count} ancient(s), card filter={message.filterCards}, fingerprint={fingerprint}.");
    }

    /// <summary>客户端回一个 ACK，让房主知道"这份名单我已经应用了"。</summary>
    private static void SendAck(INetGameService service, string fingerprint)
    {
        try
        {
            service.SendMessage(new BanListAckMessage
            {
                version = ProtocolVersion,
                fingerprint = fingerprint,
            });

            Entry.Logger.Info($"[BanSync] Confirmed ban list to host (fingerprint={fingerprint}).");
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[BanSync] Failed to send ban-list ack: {ex}");
        }
    }

    /// <summary>
    /// 房主处理客户端 ACK。指纹对得上才记为已对齐：
    /// 对不上说明对方应用的不是本机发的那份（报文错位、或中途有人改了设置），
    /// 这时不能放行，否则就退回到"一端过滤、一端不过滤"的必然分叉。
    /// </summary>
    private static void OnAck(INetGameService service, BanListAckMessage message, ulong senderId)
    {
        if (service.Type != NetGameType.Host)
        {
            return;
        }

        if (message.version != ProtocolVersion)
        {
            Entry.Logger.Error(
                $"[BanSync] Rejected ban-list ack from client {senderId}: message version {message.version}, expected {ProtocolVersion}." +
                "Bans are inactive this run.");
            return;
        }

        var local = SnapshotFingerprint(BuildSnapshot());
        if (!string.Equals(message.fingerprint, local, StringComparison.Ordinal))
        {
            Entry.Logger.Error(
                $"[BanSync] Client {senderId} reported fingerprint {message.fingerprint}, local fingerprint is {local}:" +
                "Bans are inactive this run.");
            return;
        }

        var added = RunScope.MarkHostPeerAcked(service, senderId);
        Entry.Logger.Info(
            $"[BanSync] Client {senderId} confirmed the ban list (fingerprint={message.fingerprint}){(added ? string.Empty : " (duplicate)")}," +
            $" {RunScope.CountPendingPeers(service)} still unconfirmed.");
    }

    /// <summary>把消息 ID 打进日志：两端 ID 不同就说明 gameplay 模组集合不一致，比猜"为什么没同步"快得多。</summary>
    private static string DescribeMessageIds()
    {
        try
        {
            return $"，消息 req={MessageTypes.TypeToId<BanListRequestMessage>()}/sync={MessageTypes.TypeToId<BanListSyncMessage>()}/ack={MessageTypes.TypeToId<BanListAckMessage>()}，类型总数={MessageTypes.Count}";
        }
        catch (Exception ex)
        {
            return $"，消息ID读取失败：{ex.GetType().Name}";
        }
    }
}
