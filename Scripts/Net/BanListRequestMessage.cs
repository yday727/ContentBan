using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Transport;

namespace ContentBan.Net;

/// <summary>
/// 客户端 -> 房主 的名单请求。
///
/// 为什么需要它：房主在玩家连入时会主动推送一次快照，但那一瞬间客户端可能还没注册好消息处理器
/// （大厅界面尚未初始化完成）。客户端准备就绪后主动要一次，才能保证加入者一定看到当前设置。
/// </summary>
public struct BanListRequestMessage : INetMessage, IPacketSerializable
{
    public bool ShouldBroadcast => false;

    public NetTransferMode Mode => NetTransferMode.Reliable;

    public LogLevel LogLevel => LogLevel.VeryDebug;

    public bool ShouldBuffer => true;

    public void Serialize(PacketWriter writer)
    {
    }

    public void Deserialize(PacketReader reader)
    {
    }
}
