using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Transport;

namespace ContentBan.Net;

/// <summary>
/// 客户端 -> 房主 的「名单已收到并生效」确认。
///
/// 为什么需要它：客户端在没拿到房主名单前不做任何过滤，否则两端候选集不同，
/// 卡池随机取牌必然分叉。但只做这一半会变成「房主过滤 / 客户端不过滤」——
/// 那是比两端各按本地名单更必然的不对称。
///
/// 所以房主在**所有已连接客户端都回 ACK** 之前也不过滤。任一侧没对齐就两端都不生效，
/// 宁可禁用不生效，也不能两端算得不一样。
///
/// 只做单向（ShouldBroadcast = false）：客户端不推送名单，只是应答。
/// </summary>
public struct BanListAckMessage : INetMessage, IPacketSerializable
{
    public int version;

    /// <summary>客户端实际应用的角色名单指纹。房主用它核对「对方应用的就是我发的那份」。</summary>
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
