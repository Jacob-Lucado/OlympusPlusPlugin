using OlympusPlus.Protocol;
using Plus.Communication.Attributes;
using Plus.Communication.Packets;
using Plus.HabboHotel.GameClients;
using Plus.HabboHotel.Rooms;
using Plus.HabboHotel.Users;

namespace OlympusPlus.Identity;

/// <summary>Sends a player's own identity lists, and shows the room what to draw around their name.</summary>
public sealed class IdentitySync(IdentityService identity)
{
    /// <summary>The icons, prefix prices, prefix catalog and owned prefixes, for the customise window.</summary>
    public void SendOwn(GameClient session)
    {
        if (session.GetHabbo() is not { } habbo) {
            return;
        }

        session.Send(new UserNickIconsComposer(identity.Icons(), identity.UserIcons(habbo.Id), identity.Pricing(), identity.PrefixCatalog(), identity.Prefixes(habbo.Id)));
    }

    public void Fail(GameClient session, string message)
    {
        session.Send(new CustomPrefixPurchaseFailedComposer(message));
        SendOwn(session);
    }

    public RoomUnitCustomizationComposer? ComposerFor(Habbo habbo, Room room, bool skipDefault)
    {
        if (room.GetRoomUserManager().GetRoomUserByHabbo(habbo.Id) is not { } user) {
            return null;
        }

        var icons = identity.UserIcons(habbo.Id);
        var prefix = identity.ActivePrefix(habbo.Id);
        var decoration = identity.Decoration(habbo.Id);

        if (skipDefault && icons.ActiveId == 0 && prefix.Id == 0 && icons.DisplayOrder == IdentityService.DefaultDisplayOrder && decoration.IsDefault) {
            return null;
        }

        return new(user.VirtualId, identity.ActiveIconKey(icons), prefix, icons.DisplayOrder, decoration);
    }

    /// <summary>Tells the room what to draw next to this player's name and on their infostand.</summary>
    public void SyncRoom(Habbo habbo)
    {
        if (habbo.CurrentRoom is { } room && ComposerFor(habbo, room, false) is { } composer) {
            room.SendPacket(composer);
        }
    }
}

/// <summary>Room entry sends nothing of this, so the newcomer gets everyone's and the room gets the newcomer's.</summary>
public sealed class IdentityRoomEntry(IdentitySync sync) : IRoomEntryListener
{
    public void Entered(GameClient session, Room room)
    {
        if (session.GetHabbo() is not { } habbo) {
            return;
        }

        foreach (var other in room.GetRoomUserManager().GetRoomUsers().Select(user => user.GetClient()?.GetHabbo()).OfType<Habbo>()) {
            if (other.Id != habbo.Id && sync.ComposerFor(other, room, true) is { } composer) {
                session.Send(composer);
            }
        }

        if (sync.ComposerFor(habbo, room, true) is { } own) {
            room.SendPacket(own);
        }
    }
}

public sealed class RoomUnitCustomizationComposer(int unitId, string nickIcon, OwnedPrefix prefix, string displayOrder, InfostandDecoration decoration) : IServerPacket
{
    public uint MessageId => Outgoing.RoomUnitCustomization;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(unitId);
        packet.WriteInteger(decoration.Background);
        packet.WriteInteger(decoration.Stand);
        packet.WriteInteger(decoration.Overlay);
        packet.WriteInteger(decoration.CardBackground);
        packet.WriteString(nickIcon);
        packet.WriteString(prefix.Text);
        packet.WriteString(prefix.Color);
        packet.WriteString(prefix.Icon);
        packet.WriteString(prefix.Effect);
        packet.WriteString(prefix.Font);
        packet.WriteString(displayOrder);
        packet.WriteInteger(decoration.Border);
    }
}

public sealed class UserNickIconsComposer(IReadOnlyList<NickIcon> icons, UserIcons user, PrefixPricing pricing, IReadOnlyList<CatalogPrefix> catalog,
    IReadOnlyList<OwnedPrefix> owned) : IServerPacket
{
    public uint MessageId => Outgoing.UserNickIcons;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(icons.Count);

        foreach (var icon in icons) {
            packet.WriteString(icon.Key);
            packet.WriteString(icon.DisplayName);
            packet.WriteInteger(icon.Points);
            packet.WriteInteger(icon.PointsType);
            packet.WriteInteger(user.Owned.Contains(icon.Id) ? 1 : 0);
            packet.WriteInteger(user.ActiveId == icon.Id ? 1 : 0);
            packet.WriteInteger(icon.Id);
        }

        packet.WriteString(user.DisplayOrder);
        packet.WriteInteger(pricing.MaxLength);
        packet.WriteInteger(pricing.Credits);
        packet.WriteInteger(pricing.Points);
        packet.WriteInteger(pricing.PointsType);
        packet.WriteInteger(pricing.FontCredits);
        packet.WriteInteger(pricing.FontPoints);
        packet.WriteInteger(pricing.FontPointsType);
        packet.WriteInteger(catalog.Count);

        foreach (var offer in catalog) {
            var bought = owned.FirstOrDefault(prefix => prefix.CatalogPrefixId == offer.Id) ?? OwnedPrefix.None;
            packet.WriteInteger(offer.Id);
            packet.WriteString(offer.DisplayName);
            packet.WriteString(offer.Text);
            packet.WriteString(offer.Color);
            packet.WriteString(offer.Icon);
            packet.WriteString(offer.Effect);
            packet.WriteString(offer.Font);
            packet.WriteInteger(offer.Points);
            packet.WriteInteger(offer.PointsType);
            packet.WriteInteger(bought.Id > 0 ? 1 : 0);
            packet.WriteInteger(bought.Active ? 1 : 0);
            packet.WriteInteger(bought.Id);
        }

        packet.WriteInteger(owned.Count);

        foreach (var prefix in owned) {
            packet.WriteInteger(prefix.Id);
            packet.WriteString(prefix.DisplayName);
            packet.WriteString(prefix.Text);
            packet.WriteString(prefix.Color);
            packet.WriteString(prefix.Icon);
            packet.WriteString(prefix.Effect);
            packet.WriteString(prefix.Font);
            packet.WriteInteger(prefix.Active ? 1 : 0);
            packet.WriteInteger(prefix.Custom ? 1 : 0);
            packet.WriteInteger(prefix.Points);
            packet.WriteInteger(prefix.PointsType);
            packet.WriteInteger(prefix.CatalogPrefixId);
        }
    }
}

public sealed class UserPrefixesComposer(IReadOnlyList<OwnedPrefix> owned) : IServerPacket
{
    public uint MessageId => Outgoing.UserPrefixes;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(owned.Count);

        foreach (var prefix in owned) {
            PrefixLook.Write(packet, prefix);
            packet.WriteInteger(prefix.Active ? 1 : 0);
        }
    }
}

public sealed class PrefixReceivedComposer(OwnedPrefix prefix) : IServerPacket
{
    public uint MessageId => Outgoing.PrefixReceived;

    public void Compose(IOutgoingPacket packet) => PrefixLook.Write(packet, prefix);
}

public sealed class ActivePrefixUpdatedComposer(OwnedPrefix prefix) : IServerPacket
{
    public uint MessageId => Outgoing.ActivePrefixUpdated;

    public void Compose(IOutgoingPacket packet) => PrefixLook.Write(packet, prefix);
}

public sealed class CustomPrefixPurchaseFailedComposer(string message) : IServerPacket
{
    public uint MessageId => Outgoing.CustomPrefixPurchaseFailed;

    public void Compose(IOutgoingPacket packet) => packet.WriteString(message);
}

internal static class PrefixLook
{
    /// <summary>How every prefix packet spells a prefix: id, text, colour, emoji, effect, font.</summary>
    public static void Write(IOutgoingPacket packet, OwnedPrefix prefix)
    {
        packet.WriteInteger(prefix.Id);
        packet.WriteString(prefix.Text);
        packet.WriteString(prefix.Color);
        packet.WriteString(prefix.Icon);
        packet.WriteString(prefix.Effect);
        packet.WriteString(prefix.Font);
    }
}

[PacketId(Incoming.RequestNickIcons)]
public sealed class RequestNickIconsEvent(IdentitySync sync) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        sync.SendOwn(session);

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.RequestPrefixes)]
public sealed class RequestPrefixesEvent(IdentityService identity) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        if (session.GetHabbo() is { } habbo) {
            session.Send(new UserPrefixesComposer(identity.Prefixes(habbo.Id)));
        }

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.PurchaseNickIcon)]
public sealed class PurchaseNickIconEvent(IdentityService identity, IdentitySync sync) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var key = packet.ReadString();

        if (session.GetHabbo() is not { } habbo) {
            return;
        }

        if (await identity.BuyIcon(habbo, key) is { } error) {
            sync.Fail(session, error);

            return;
        }

        sync.SendOwn(session);
        sync.SyncRoom(habbo);
    }
}

[PacketId(Incoming.SetActiveNickIcon)]
public sealed class SetActiveNickIconEvent(IdentityService identity, IdentitySync sync) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var iconId = packet.ReadInt();

        if (session.GetHabbo() is not { } habbo) {
            return Task.CompletedTask;
        }

        if (identity.SetActiveIcon(habbo.Id, iconId) is { } error) {
            sync.Fail(session, error);

            return Task.CompletedTask;
        }

        sync.SendOwn(session);
        sync.SyncRoom(habbo);

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.SetDisplayOrder)]
public sealed class SetDisplayOrderEvent(IdentityService identity, IdentitySync sync) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var order = packet.ReadString();

        if (session.GetHabbo() is { } habbo) {
            identity.SetDisplayOrder(habbo.Id, order);
            sync.SendOwn(session);
            sync.SyncRoom(habbo);
        }

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.PurchasePrefix)]
public sealed class PurchasePrefixEvent(IdentityService identity, IdentitySync sync) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var text = packet.ReadString();
        var color = packet.ReadString();
        var icon = packet.ReadString();
        var effect = packet.ReadString();
        var font = packet.ReadString();

        if (session.GetHabbo() is { } habbo) {
            PrefixPurchase.Finish(session, habbo, identity, sync, await identity.BuyCustomPrefix(habbo, text, color, icon, effect, font));
        }
    }
}

[PacketId(Incoming.PurchaseCatalogPrefix)]
public sealed class PurchaseCatalogPrefixEvent(IdentityService identity, IdentitySync sync) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var catalogId = packet.ReadInt();

        if (session.GetHabbo() is { } habbo) {
            PrefixPurchase.Finish(session, habbo, identity, sync, await identity.BuyCatalogPrefix(habbo, catalogId));
        }
    }
}

internal static class PrefixPurchase
{
    public static void Finish(GameClient session, Habbo habbo, IdentityService identity, IdentitySync sync, (OwnedPrefix? Prefix, string? Error) result)
    {
        if (result.Error is { } error) {
            sync.Fail(session, error);

            return;
        }

        if (result.Prefix is { } prefix) {
            session.Send(new PrefixReceivedComposer(prefix));
            session.Send(new ActivePrefixUpdatedComposer(identity.ActivePrefix(habbo.Id)));
            sync.SyncRoom(habbo);
        }

        sync.SendOwn(session);
    }
}

[PacketId(Incoming.SetActivePrefix)]
public sealed class SetActivePrefixEvent(IdentityService identity, IdentitySync sync) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var prefixId = packet.ReadInt();

        if (session.GetHabbo() is not { } habbo) {
            return Task.CompletedTask;
        }

        if (identity.SetActivePrefix(habbo.Id, prefixId) is { } error) {
            sync.Fail(session, error);

            return Task.CompletedTask;
        }

        session.Send(new ActivePrefixUpdatedComposer(identity.ActivePrefix(habbo.Id)));
        sync.SendOwn(session);
        sync.SyncRoom(habbo);

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.DeletePrefix)]
public sealed class DeletePrefixEvent(IdentityService identity, IdentitySync sync) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var prefixId = packet.ReadInt();

        if (session.GetHabbo() is not { } habbo) {
            return Task.CompletedTask;
        }

        var wasActive = identity.ActivePrefix(habbo.Id).Id == prefixId;

        if (!identity.DeletePrefix(habbo.Id, prefixId)) {
            sync.Fail(session, "You don't own that prefix.");

            return Task.CompletedTask;
        }

        if (wasActive) {
            session.Send(new ActivePrefixUpdatedComposer(OwnedPrefix.None));
            sync.SyncRoom(habbo);
        }

        session.Send(new UserPrefixesComposer(identity.Prefixes(habbo.Id)));
        sync.SendOwn(session);

        return Task.CompletedTask;
    }
}

/// <summary>The infostand decoration: background, stand, overlay, and on newer clients card background and border.</summary>
[PacketId(Incoming.RoomUnitBackground)]
public sealed class RoomUnitBackgroundEvent(IdentityService identity, IdentitySync sync) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var background = packet.ReadInt();
        var stand = packet.ReadInt();
        var overlay = packet.ReadInt();
        var cardBackground = packet.HasDataRemaining() ? packet.ReadInt() : 0;
        var border = packet.HasDataRemaining() ? packet.ReadInt() : 0;

        if (session.GetHabbo() is { } habbo) {
            identity.SaveDecoration(habbo.Id, new(Math.Max(0, background), Math.Max(0, stand), Math.Max(0, overlay), Math.Max(0, cardBackground), Math.Max(0, border)));
            sync.SyncRoom(habbo);
        }

        return Task.CompletedTask;
    }
}
