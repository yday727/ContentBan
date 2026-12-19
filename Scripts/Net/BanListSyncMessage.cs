using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Transport;

namespace ContentBan.Net;

/// <summary>房主发给客户端的完整名单快照。</summary>
public struct BanListSyncMessage : INetMessage, IPacketSerializable
{
    public int version;

    /// <summary>局内是否屏蔽被禁角色的卡牌。</summary>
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
