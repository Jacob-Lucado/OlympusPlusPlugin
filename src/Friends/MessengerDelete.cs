using Dapper;
using OlympusPlus.Protocol;
using Plus.Communication.Attributes;
using Plus.Communication.Packets;
using Plus.Database;
using Plus.HabboHotel.GameClients;

namespace OlympusPlus.Friends;

public sealed class MessengerMessageDeletedComposer(int messageId) : IServerPacket
{
    public uint MessageId => Outgoing.MessengerMessageDeleted;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(0);
        packet.WriteInteger(messageId);
    }
}

/// <summary>
/// The sender takes a message back: it leaves both players' chats. The moderation log keeps it.
/// </summary>
[PacketId(Incoming.DeleteMessenger)]
public sealed class DeleteMessengerMessageEvent(IDatabase database, IGameClientManager clients) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var messageId = packet.ReadInt();

        if (session.GetHabbo() is not { } habbo) return Task.CompletedTask;

        using var connection = database.Connection();
        var recipient = connection.ExecuteScalar<int?>("SELECT to_id FROM chatlogs_console WHERE id = @messageId AND from_id = @userId", new { messageId, userId = habbo.Id });

        if (recipient is not { } recipientId) return Task.CompletedTask;

        session.Send(new MessengerMessageDeletedComposer(messageId));
        clients.GetClientByUserId(recipientId)?.Send(new MessengerMessageDeletedComposer(messageId));

        return Task.CompletedTask;
    }
}
