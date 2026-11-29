using OlympusPlus.Protocol;
using Plus.Communication.Attributes;
using Plus.Communication.Packets;
using Plus.HabboHotel.Catalog;
using Plus.HabboHotel.GameClients;
using Plus.HabboHotel.Users.Inventory.Furniture;

namespace OlympusPlus.Catalog;

public sealed record RareValue(int SpriteId, int Credits, int Points, int PointsType);

/// <summary>
/// The shop price of every furni sold alone for diamonds, by sprite id: the infostand and the rare values window show it.
/// Rebuilt every five minutes, so shop changes show without a restart.
/// </summary>
public sealed class RareValues(ICatalogManager catalog, TimeProvider time)
{
    private const int Diamonds = 5;
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    private IReadOnlyList<RareValue> _values = [];
    private DateTimeOffset _builtAt = DateTimeOffset.MinValue;

    public IReadOnlyList<RareValue> Values()
    {
        if (time.GetUtcNow() - _builtAt < Lifetime) {
            return _values;
        }

        var values = new Dictionary<int, RareValue>();

        foreach (var offer in catalog.Pages.SelectMany(page => page.Offers.Values)) {
            if (offer.CostPoints <= 0 || offer.PointsType != Diamonds || offer.Products.Count != 1) {
                continue;
            }

            var product = offer.Products[0];

            if (product is not { Amount: 1, Definition: { SpriteId: > 0 } definition } || definition.Type is not (ItemType.Floor or ItemType.Wall)) {
                continue;
            }

            values.TryAdd(definition.SpriteId, new(definition.SpriteId, offer.CostCredits, offer.CostPoints, offer.PointsType));
        }

        _values = values.Values.ToList();
        _builtAt = time.GetUtcNow();

        return _values;
    }
}

public sealed class RareValuesComposer(IReadOnlyList<RareValue> values) : IServerPacket
{
    public uint MessageId => Outgoing.RareValues;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(values.Count);

        foreach (var value in values) {
            packet.WriteInteger(value.SpriteId);
            packet.WriteInteger(value.Credits);
            packet.WriteInteger(value.Points);
            packet.WriteInteger(value.PointsType);
        }
    }
}

[PacketId(Incoming.RequestRareValues)]
public sealed class RequestRareValuesEvent(RareValues values) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        if (session.GetHabbo() is not null) {
            session.Send(new RareValuesComposer(values.Values()));
        }

        return Task.CompletedTask;
    }
}
