using OlympusPlus.Protocol;
using Plus.Communication.Attributes;
using Plus.Communication.Packets;
using Plus.HabboHotel.Catalog.BuildersClub;
using Plus.HabboHotel.GameClients;

namespace OlympusPlus.Catalog;

/// <summary>The catalog asks how many Builders Club furni the player has placed; the emulator answers with its own count.</summary>
[PacketId(Incoming.BuildersClubQueryFurniCount)]
public sealed class BuildersClubQueryFurniCountEvent(IBuildersClubService buildersClub) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        if (session.GetHabbo() != null) buildersClub.SendFurniCount(session);

        return Task.CompletedTask;
    }
}
