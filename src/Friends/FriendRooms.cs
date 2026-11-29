using OlympusPlus.Protocol;
using Plus.Communication.Attributes;
using Plus.Communication.Packets;
using Plus.HabboHotel.GameClients;
using Plus.HabboHotel.Rooms;

namespace OlympusPlus.Friends;

/// <summary>
/// The rooms the user's friends are in right now, for the friends dock. It shows where friends are and gives no access,
/// so room rights do not filter it.
/// </summary>
public sealed class FriendRoomsComposer(IReadOnlyList<(Room Room, List<int> FriendIds)> rooms) : IServerPacket
{
    public uint MessageId => Outgoing.FriendRooms;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(rooms.Count);

        foreach (var (room, friendIds) in rooms) {
            packet.WriteUInteger(room.RoomId);
            packet.WriteString(room.Name);
            packet.WriteString(room.OwnerName);
            packet.WriteInteger(room.UserCount);
            packet.WriteInteger(room.UsersMax);
            packet.WriteInteger(friendIds.Count);

            foreach (var friendId in friendIds) {
                packet.WriteInteger(friendId);
            }
        }
    }
}

[PacketId(Incoming.RequestFriendRooms)]
public sealed class RequestFriendRoomsEvent(IGameClientManager clients) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        if (session.GetHabbo()?.Messenger is not { } messenger) {
            return Task.CompletedTask;
        }

        var rooms = messenger.Friends.Keys
            .Select(friendId => clients.GetClientByUserId(friendId)?.GetHabbo())
            .Where(friend => friend?.CurrentRoom is not null)
            .GroupBy(friend => friend!.CurrentRoom!)
            .Select(group => (group.Key, group.Select(friend => friend!.Id).ToList()))
            .ToList();

        session.Send(new FriendRoomsComposer(rooms));

        return Task.CompletedTask;
    }
}
