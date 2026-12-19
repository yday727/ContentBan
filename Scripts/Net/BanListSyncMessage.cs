using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Transport;

namespace ContentBan.Net;

/// <summary>
/// 房主 -> 客户端 的完整名单快照。
///
/// 说明：
/// - 模组程序集里的 INetMessage 实现会被 MessageTypes.Initialize 通过
///   ReflectionHelper.GetSubtypesInMods 自动注册，ID 按类型名排序分配，
///   所以联机双方必须装同一套模组（这也是当前联机的前提）。
/// - 只做单向（ShouldBroadcast = false）：客户端永远不推送名单，避免越权。
/// </summary>
public struct BanListSyncMessage : INetMessage, IPacketSerializable
{
    public int version;

    /// <summary>局内是否屏蔽被禁角色的卡牌（false = 只禁选角色）。</summary>
    public bool filterCards;

    public List<string> characters;
    public List<string> cards;
    public List<string> relics;
    public List<string> potions;
    public List<string> events;
    public List<string> encounters;
    public List<string> monsters;
    public List<string> ancients;

    public bool ShouldBroadcast => false;

    public NetTransferMode Mode => NetTransferMode.Reliable;

    public LogLevel LogLevel => LogLevel.VeryDebug;

    public bool ShouldBuffer => true;

    public void Serialize(PacketWriter writer)
    {
        writer.WriteInt(version);
        writer.WriteBool(filterCards);
        WriteStrings(writer, characters);
        WriteStrings(writer, cards);
        WriteStrings(writer, relics);
        WriteStrings(writer, potions);
        WriteStrings(writer, events);
        WriteStrings(writer, encounters);
        WriteStrings(writer, monsters);
        WriteStrings(writer, ancients);
    }

    public void Deserialize(PacketReader reader)
    {
        version = reader.ReadInt();
        filterCards = reader.ReadBool();
        characters = ReadStrings(reader);
        cards = ReadStrings(reader);
        relics = ReadStrings(reader);
        potions = ReadStrings(reader);
        events = ReadStrings(reader);
        encounters = ReadStrings(reader);
        monsters = ReadStrings(reader);
        ancients = ReadStrings(reader);
    }

    private static void WriteStrings(PacketWriter writer, List<string>? values)
    {
        var list = values ?? [];
        writer.WriteInt(list.Count);
        foreach (var value in list)
        {
            writer.WriteString(value ?? string.Empty);
        }
    }

    private static List<string> ReadStrings(PacketReader reader)
    {
        var count = reader.ReadInt();
        if (count < 0 || count > 20000)
        {
            // 异常报文不应把客户端带崩，直接当成空表。
            return [];
        }

        var result = new List<string>(count);
        for (var i = 0; i < count; i++)
        {
            result.Add(reader.ReadString());
        }

        return result;
    }
}
