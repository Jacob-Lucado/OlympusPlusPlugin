using OlympusPlus.Protocol;
using Plus.Communication.Attributes;
using Plus.Communication.Packets;
using Plus.HabboHotel.GameClients;

namespace OlympusPlus.HotelView;

public sealed class HotelViewLandingComposer(bool canEdit, LandingScene scene, IReadOnlyList<LandingSlot> slots, HotelClock clock) : IServerPacket
{
    public uint MessageId => Outgoing.HotelViewLanding;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteBoolean(canEdit);
        packet.WriteString(scene.BackgroundUrl);
        packet.WriteString(scene.LeftUrl);
        packet.WriteString(scene.RightUrl);
        packet.WriteString(scene.DrapeUrl);
        packet.WriteInteger(slots.Count);

        foreach (var slot in slots) {
            packet.WriteInteger(slot.Id);
            packet.WriteBoolean(slot.Enabled);
            packet.WriteString(slot.Type);
            packet.WriteString(slot.Title);
            packet.WriteString(slot.Body);
            packet.WriteString(slot.ImageUrl);
            packet.WriteString(slot.ButtonText);
            packet.WriteString(slot.Link);
            packet.WriteInteger(slot.Progress);
            packet.WriteString(slot.ProgressLabel);
            packet.WriteString(slot.ConfigJson);
        }

        packet.WriteBoolean(scene.HallOfFameEnabled);
        packet.WriteString(scene.HallOfFameMode);
        packet.WriteInteger(scene.HallOfFameCurrencyType);
        packet.WriteInteger(scene.HallOfFameUsers.Count);

        foreach (var user in scene.HallOfFameUsers) {
            packet.WriteInteger(user.Id);
            packet.WriteString(user.Username);
            packet.WriteString(user.Figure);
            packet.WriteString(user.Gender);
        }

        packet.WriteInteger(scene.LeftX);
        packet.WriteInteger(scene.LeftY);
        packet.WriteInteger(scene.RightX);
        packet.WriteInteger(scene.RightY);
        packet.WriteInteger(scene.DrapeX);
        packet.WriteInteger(scene.DrapeY);
        packet.WriteInteger(scene.HallOfFameX);
        packet.WriteInteger(scene.HallOfFameY);
        packet.WriteInteger(scene.LeftScale);
        packet.WriteInteger(scene.RightScale);
        packet.WriteInteger(scene.DrapeScale);
        packet.WriteInteger(scene.AvatarX);
        packet.WriteInteger(scene.AvatarY);
        packet.WriteInteger(scene.AvatarScale);
        packet.WriteInteger(scene.AvatarDirection);
        packet.WriteString(scene.AvatarAnimation);
        packet.WriteString(scene.HallOfFameLayout);
        packet.WriteString(scene.BackgroundSchedule);
        packet.WriteInteger(clock.NowSeconds());
        packet.WriteString(clock.TimeZone());
        packet.WriteInteger(scene.HallOfFameCount);
    }
}

[PacketId(Incoming.HotelViewLandingRequest)]
public sealed class HotelViewLandingRequestEvent(HotelViewLanding landing) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        landing.Send(session);

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.HotelViewLandingSave)]
public sealed class HotelViewLandingSaveEvent(HotelViewLanding landing) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        if (!HotelViewLanding.CanEdit(session)) {
            return Task.CompletedTask;
        }

        landing.SaveSlot(new(
            packet.ReadInt(),
            packet.ReadBool(),
            Limit(packet.ReadString(), 48),
            Limit(packet.ReadString(), 100),
            Limit(packet.ReadString(), 500),
            Limit(packet.ReadString(), 512),
            Limit(packet.ReadString(), 100),
            Limit(packet.ReadString(), 512),
            packet.ReadInt(),
            Limit(packet.ReadString(), 100),
            HotelViewLanding.WithoutRuntime(packet.ReadString())));

        return Task.CompletedTask;
    }

    internal static string Limit(string? value, int length)
    {
        var trimmed = (value ?? "").Trim();

        return trimmed.Length > length ? trimmed[..length] : trimmed;
    }
}

[PacketId(Incoming.HotelViewLandingSaveScene)]
public sealed class HotelViewLandingSaveSceneEvent(HotelViewLanding landing) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        if (!HotelViewLanding.CanEdit(session)) {
            return Task.CompletedTask;
        }

        var current = landing.Scene;
        // Fields were added over time; a client that stops early keeps the defaults, and the saved count, for the rest.
        int Int(int fallback) => packet.HasDataRemaining() ? packet.ReadInt() : fallback;
        string Text(string fallback) => packet.HasDataRemaining() ? packet.ReadString() : fallback;

        var scene = new LandingScene
        {
            BackgroundUrl = Url(packet.ReadString()),
            LeftUrl = Url(packet.ReadString()),
            RightUrl = Url(packet.ReadString()),
            DrapeUrl = Url(packet.ReadString()),
            LeftX = packet.ReadInt(),
            LeftY = packet.ReadInt(),
            RightX = packet.ReadInt(),
            RightY = packet.ReadInt(),
            DrapeX = packet.ReadInt(),
            DrapeY = packet.ReadInt(),
            HallOfFameX = packet.ReadInt(),
            HallOfFameY = packet.ReadInt(),
            HallOfFameEnabled = packet.ReadBool(),
            HallOfFameMode = packet.ReadString(),
            HallOfFameCurrencyType = packet.ReadInt(),
            LeftScale = Int(LandingScene.DefaultScale),
            RightScale = Int(LandingScene.DefaultScale),
            DrapeScale = Int(LandingScene.DefaultScale),
            AvatarX = Int(-1),
            AvatarY = Int(-1),
            AvatarScale = Int(LandingScene.DefaultScale),
            AvatarDirection = Int(LandingScene.DefaultDirection),
            AvatarAnimation = Text(""),
            HallOfFameLayout = Text(""),
            BackgroundSchedule = Text(""),
            HallOfFameCount = Int(current.HallOfFameCount)
        };

        landing.SaveScene(scene);

        return Task.CompletedTask;
    }

    private static string Url(string? value) => HotelViewLandingSaveEvent.Limit(value, 512);
}

[PacketId(Incoming.HotelViewLandingVote)]
public sealed class HotelViewLandingVoteEvent(HotelViewLanding landing) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet) => landing.Vote(session, packet.ReadInt(), packet.ReadInt());
}

[PacketId(Incoming.HotelViewLandingResetVotes)]
public sealed class HotelViewLandingResetVotesEvent(HotelViewLanding landing) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        if (HotelViewLanding.CanEdit(session)) {
            landing.ResetVotes(packet.ReadInt());
        }

        return Task.CompletedTask;
    }
}
