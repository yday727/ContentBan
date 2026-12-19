using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Transport;

namespace ContentBan.Net;

/// <summary>客户端发给房主的名单确认报文。</summary>
public struct BanListAckMessage : INetMessage, IPacketSerializable
{
    public int version;

    /// <summary>客户端实际应用的名单指纹。</summary>
    public string fingerprint;

    public bool ShouldBroadcast => false;

    public NetTransferMode Mode => NetTransferMode.Reliable;

    public LogLevel LogLevel => LogLevel.VeryDebug;

    public bool ShouldBuffer => true;

    public void Serialize(PacketWriter writer)
    {
        writer.WriteInt(version);
        writer.WriteString(fingerprint ?? string.Empty);
    }

    public void Deserialize(PacketReader reader)
    {
        version = reader.ReadInt();
        fingerprint = reader.ReadString();
    }
}
