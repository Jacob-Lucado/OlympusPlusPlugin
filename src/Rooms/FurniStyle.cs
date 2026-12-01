using Dapper;
using OlympusPlus.Database;
using OlympusPlus.Protocol;
using Plus.Communication.Attributes;
using Plus.Communication.Packets;
using Plus.Database;
using Plus.HabboHotel.GameClients;
using Plus.HabboHotel.Rooms;

namespace OlympusPlus.Rooms;

/// <summary>
/// How one floor furni is drawn: opacity and scale in percent, offset in percent of a tile, and a 0xRRGGBB tint or
/// -1 for none. Nothing here changes where the furni stands or what it does.
/// </summary>
public sealed record FurniStyle
{
    public const int NoTint = -1;

    public FurniStyle(uint itemId, int alpha, int scale, int offsetX, int offsetY, int tint)
    {
        ItemId = itemId;
        Alpha = Math.Clamp(alpha, 0, 100);
        Scale = Math.Clamp(scale, 25, 300);
        OffsetX = Math.Clamp(offsetX, -99, 99);
        OffsetY = Math.Clamp(offsetY, -99, 99);
        Tint = tint is < 0 or > 0xFFFFFF ? NoTint : tint;
    }

    public uint ItemId { get; }
    public int Alpha { get; }
    public int Scale { get; }
    public int OffsetX { get; }
    public int OffsetY { get; }
    public int Tint { get; }

    public static FurniStyle DefaultFor(uint itemId) => new(itemId, 100, 100, 0, 0, NoTint);

    public bool IsDefault => this == DefaultFor(ItemId);

    /// <summary>Which parts of a style a whole-room change sets.</summary>
    [Flags]
    public enum Parts
    {
        Alpha = 1,
        Scale = 2,
        Offset = 4,
        Tint = 8
    }

    public FurniStyle With(FurniStyle patch, Parts parts) => new(
        ItemId,
        parts.HasFlag(Parts.Alpha) ? patch.Alpha : Alpha,
        parts.HasFlag(Parts.Scale) ? patch.Scale : Scale,
        parts.HasFlag(Parts.Offset) ? patch.OffsetX : OffsetX,
        parts.HasFlag(Parts.Offset) ? patch.OffsetY : OffsetY,
        parts.HasFlag(Parts.Tint) ? patch.Tint : Tint);
}

public sealed class FurniStyleTable : IOlympusTable
{
    public string Name => "olympus_furni_style";

    public string CreateStatement => """
        CREATE TABLE IF NOT EXISTS `olympus_furni_style` (
            `item_id` INT(10) UNSIGNED NOT NULL,
            `room_id` INT(10) UNSIGNED NOT NULL DEFAULT 0 COMMENT 'the room the style was set in',
            `alpha` TINYINT(3) UNSIGNED NOT NULL DEFAULT 100 COMMENT 'percent 0..100',
            `scale` SMALLINT(5) UNSIGNED NOT NULL DEFAULT 100 COMMENT 'percent',
            `offset_x` TINYINT(3) NOT NULL DEFAULT 0 COMMENT 'percent of a tile, -99..99',
            `offset_y` TINYINT(3) NOT NULL DEFAULT 0 COMMENT 'percent of a tile, -99..99',
            `tint` INT(11) NOT NULL DEFAULT -1 COMMENT '0xRRGGBB, -1 = none',
            `updated_by` INT(11) NOT NULL DEFAULT 0,
            `updated_at` INT(11) NOT NULL DEFAULT 0,
            PRIMARY KEY (`item_id`),
            KEY `room_id` (`room_id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci
        """;
}

/// <summary>
/// A style belongs to the room it was set in: a furni moved to another room is drawn plainly there until someone
/// styles it again.
/// </summary>
public sealed class FurniStyleStore(IDatabase database, TimeProvider time)
{
    public Dictionary<uint, FurniStyle> InRoom(Room room)
    {
        using var connection = database.Connection();
        var placed = room.GetRoomItemHandler().GetFloor.Select(item => item.Id).ToHashSet();

        return connection.Query<Row>(
                "SELECT item_id, alpha, scale, offset_x, offset_y, tint FROM olympus_furni_style WHERE room_id = @roomId", new { roomId = room.RoomId })
            .Where(row => placed.Contains(row.ItemId))
            .Select(row => new FurniStyle(row.ItemId, row.Alpha, row.Scale, row.OffsetX, row.OffsetY, row.Tint))
            .ToDictionary(style => style.ItemId);
    }

    public void Save(uint roomId, IEnumerable<FurniStyle> styles, int byUserId)
    {
        using var connection = database.Connection();
        connection.Open();
        using var transaction = connection.BeginTransaction();
        var now = (int)time.GetUtcNow().ToUnixTimeSeconds();

        foreach (var style in styles) {
            if (style.IsDefault) {
                connection.Execute("DELETE FROM olympus_furni_style WHERE item_id = @ItemId", new { style.ItemId }, transaction);

                continue;
            }

            connection.Execute(
                """
                INSERT INTO olympus_furni_style (item_id, room_id, alpha, scale, offset_x, offset_y, tint, updated_by, updated_at)
                VALUES (@ItemId, @roomId, @Alpha, @Scale, @OffsetX, @OffsetY, @Tint, @byUserId, @now)
                ON DUPLICATE KEY UPDATE room_id = VALUES(room_id), alpha = VALUES(alpha), scale = VALUES(scale), offset_x = VALUES(offset_x),
                    offset_y = VALUES(offset_y), tint = VALUES(tint), updated_by = VALUES(updated_by), updated_at = VALUES(updated_at)
                """,
                new { style.ItemId, roomId, style.Alpha, style.Scale, style.OffsetX, style.OffsetY, style.Tint, byUserId, now },
                transaction);
        }

        transaction.Commit();
    }

    private sealed class Row
    {
        public uint ItemId { get; set; }
        public int Alpha { get; set; }
        public int Scale { get; set; }
        public int OffsetX { get; set; }
        public int OffsetY { get; set; }
        public int Tint { get; set; }
    }
}

public sealed class FurniStyleComposer(IReadOnlyCollection<FurniStyle> styles) : IServerPacket
{
    public uint MessageId => Outgoing.FurniStyle;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(styles.Count);

        foreach (var style in styles) {
            packet.WriteUInteger(style.ItemId);
            packet.WriteInteger(style.Alpha);
            packet.WriteInteger(style.Scale);
            packet.WriteInteger(style.OffsetX);
            packet.WriteInteger(style.OffsetY);
            packet.WriteInteger(style.Tint);
        }
    }
}

/// <summary>Builders Tool: the style of one furni in the room.</summary>
[PacketId(Incoming.BuildersToolStyle)]
public sealed class BuildersToolStyleEvent(FurniStyleStore store) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        if (session.GetHabbo()?.CurrentRoom is not { } room || !room.CheckRights(session)) {
            return Task.CompletedTask;
        }

        var itemId = packet.ReadUInt();

        if (room.GetRoomItemHandler().GetItem(itemId) is not { IsFloorItem: true }) {
            return Task.CompletedTask;
        }

        var style = new FurniStyle(itemId, packet.ReadInt(), packet.ReadInt(), packet.ReadInt(), packet.ReadInt(), packet.ReadInt());

        store.Save(room.RoomId, [style], session.GetHabbo().Id);
        room.SendPacket(new FurniStyleComposer([style]));

        return Task.CompletedTask;
    }
}

/// <summary>Builders Tool: the same change to every floor furni in the room. The mask says which parts change.</summary>
[PacketId(Incoming.BuildersToolRoomStyle)]
public sealed class BuildersToolRoomStyleEvent(FurniStyleStore store) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        if (session.GetHabbo()?.CurrentRoom is not { } room || !room.CheckRights(session)) {
            return Task.CompletedTask;
        }

        var parts = (FurniStyle.Parts)packet.ReadInt() & (FurniStyle.Parts.Alpha | FurniStyle.Parts.Scale | FurniStyle.Parts.Offset | FurniStyle.Parts.Tint);
        var patch = new FurniStyle(0, packet.ReadInt(), packet.ReadInt(), packet.ReadInt(), packet.ReadInt(), packet.ReadInt());

        if (parts == 0) {
            return Task.CompletedTask;
        }

        var existing = store.InRoom(room);
        // The hidden walk tiles take no style.
        var merged = room.GetRoomItemHandler().GetFloor
            .Where(item => !WalkTileService.IsWalkTile(item))
            .Select(item => existing.GetValueOrDefault(item.Id, FurniStyle.DefaultFor(item.Id)).With(patch, parts))
            .ToList();

        store.Save(room.RoomId, merged, session.GetHabbo().Id);
        room.SendPacket(new FurniStyleComposer(merged));

        return Task.CompletedTask;
    }
}

public sealed class FurniStyleEntry(FurniStyleStore store) : IRoomEntryListener
{
    public void Entered(GameClient session, Room room)
    {
        var styles = store.InRoom(room);

        if (styles.Count > 0) {
            session.Send(new FurniStyleComposer(styles.Values));
        }
    }
}
