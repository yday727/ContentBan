using ContentBan.Core;
using Godot;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;

namespace ContentBan.Net;

/// <summary>名单的网络同步：房主广播快照，客户端接收并确认。</summary>
public static class BanSync
{
    private const int ProtocolVersion = 3;
    private const int MaxRequestAttempts = 8;
    private const double RequestRetrySeconds = 1.5;

    private sealed class Attachment
    {
        public MessageHandlerDelegate<BanListSyncMessage>? Sync;
        public MessageHandlerDelegate<BanListRequestMessage>? Request;
        public MessageHandlerDelegate<BanListAckMessage>? Ack;
    }

    private static readonly Dictionary<INetGameService, Attachment> Attachments = new();

    private static bool _awaitingSnapshot;
    private static int _requestAttempts;
    private static double _lastRequestAt;
    private static INetGameService? _awaitingService;
    private static SceneTree? _pump;

    public static void Attach(StartRunLobby? lobby) => Attach(lobby?.NetService);

    public static void Attach(INetGameService? service)
    {
        if (service == null)
        {
            return;
        }

        if (Attachments.ContainsKey(service))
        {
            EnsureStarted(service);
            return;
        }

        DropOtherServices(service);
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

        if (service.Type == NetGameType.Host)
        {
            Send(service, BuildSnapshot());
        }
    }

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
            // 主循环正在退出。
        }
    }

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
                // 连接已断开。
            }
        }

        RunScope.ResetLobbyAuthority();
        _awaitingSnapshot = false;
        StopPump();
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

    public static bool IsHost(StartRunLobby? lobby) => IsHost(lobby?.NetService);

    public static bool IsHost(INetGameService? service) => service != null && service.Type != NetGameType.Client;

    public static void Broadcast(StartRunLobby? lobby) => Broadcast(lobby?.NetService);

    public static void Broadcast(INetGameService? service)
    {
        if (service == null || service.Type != NetGameType.Host || !service.IsConnected)
        {
            return;
        }

        Send(service, BuildSnapshot());
    }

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

    private static string SnapshotFingerprint(BanListSyncMessage message)
        => Fingerprint(
            (message.characters ?? []).Select(static e => "c:" + e)
            .Concat((message.ancients ?? []).Select(static e => "a:" + e)));

    private static void Apply(BanListSyncMessage message, INetGameService service, ulong senderId)
    {
        if (message.version != ProtocolVersion)
        {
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

        BanState.ApplyRemote(snapshot, message.filterCards);

        var fingerprint = SnapshotFingerprint(message);

        if (service.Type == NetGameType.Client)
        {
            SendAck(service, fingerprint);
        }

        RunScope.MarkLobbyAuthorityReady(service);
        _awaitingSnapshot = false;
        StopPump();
    }

    private static void SendAck(INetGameService service, string fingerprint)
    {
        try
        {
            service.SendMessage(new BanListAckMessage
            {
                version = ProtocolVersion,
                fingerprint = fingerprint,
            });
        }
        catch (Exception ex)
        {
            Entry.Logger.Error($"[BanSync] Failed to send ban-list ack: {ex}");
        }
    }

    private static void OnAck(INetGameService service, BanListAckMessage message, ulong senderId)
    {
        if (service.Type != NetGameType.Host)
        {
            return;
        }

        if (message.version != ProtocolVersion)
        {
            Entry.Logger.Error(
                $"[BanSync] Rejected ban-list ack from client {senderId}: message version {message.version}, expected {ProtocolVersion}. Bans are inactive this run.");
            return;
        }

        var local = SnapshotFingerprint(BuildSnapshot());
        if (!string.Equals(message.fingerprint, local, StringComparison.Ordinal))
        {
            Entry.Logger.Error(
                $"[BanSync] Client {senderId} reported fingerprint {message.fingerprint}, local fingerprint is {local}: Bans are inactive this run.");
            return;
        }

        RunScope.MarkHostPeerAcked(service, senderId);
    }
}
