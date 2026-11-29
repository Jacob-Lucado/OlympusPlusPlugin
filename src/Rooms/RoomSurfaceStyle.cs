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
/// Opacity and tint of a room's floor and walls, and the colour behind the room. Alpha is a percent, a tint is
/// 0xRRGGBB or -1 for none, and the background is 0xRRGGBB or -1 for the stock black.
/// </summary>
public sealed record RoomSurfaceStyle
{
    public const int NoTint = -1;

    public RoomSurfaceStyle(int floorAlpha, int floorTint, int wallAlpha, int wallTint, int backgroundColor)
    {
        FloorAlpha = Math.Clamp(floorAlpha, 0, 100);
        FloorTint = Tint(floorTint);
        WallAlpha = Math.Clamp(wallAlpha, 0, 100);
        WallTint = Tint(wallTint);
        // Black is what a room shows anyway, so choosing it is the same as choosing nothing.
        BackgroundColor = backgroundColor is <= 0 or > 0xFFFFFF ? NoTint : backgroundColor;
    }

    public int FloorAlpha { get; }
    public int FloorTint { get; }
    public int WallAlpha { get; }
    public int WallTint { get; }
    public int BackgroundColor { get; }

    public static RoomSurfaceStyle Default { get; } = new(100, NoTint, 100, NoTint, NoTint);

    public bool IsDefault => this == Default;

    private static int Tint(int value) => value is < 0 or > 0xFFFFFF ? NoTint : value;
}

public sealed class RoomSurfaceStyleTable : IOlympusTable
{
    public string Name => "olympus_room_surface_style";

    public string CreateStatement => """
        CREATE TABLE IF NOT EXISTS `olympus_room_surface_style` (
            `room_id` INT(11) NOT NULL,
            `floor_alpha` TINYINT(3) UNSIGNED NOT NULL DEFAULT 100 COMMENT 'percent 0..100',
            `floor_tint` INT(11) NOT NULL DEFAULT -1 COMMENT '0xRRGGBB, -1 = none',
            `wall_alpha` TINYINT(3) UNSIGNED NOT NULL DEFAULT 100 COMMENT 'percent 0..100',
            `wall_tint` INT(11) NOT NULL DEFAULT -1 COMMENT '0xRRGGBB, -1 = none',
            `background_color` INT(11) NOT NULL DEFAULT -1 COMMENT '0xRRGGBB, -1 = stock black',
            `updated_by` INT(11) NOT NULL DEFAULT 0,
            `updated_at` INT(11) NOT NULL DEFAULT 0,
            PRIMARY KEY (`room_id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci
        """;
}

/// <summary>Only rooms with a style of their own have a row: saving the default style deletes it.</summary>
public sealed class RoomSurfaceStyleStore(IDatabase database, TimeProvider time)
{
    public RoomSurfaceStyle Load(uint roomId)
    {
        using var connection = database.Connection();
        var row = connection.QueryFirstOrDefault<Row>(
            "SELECT floor_alpha, floor_tint, wall_alpha, wall_tint, background_color FROM olympus_room_surface_style WHERE room_id = @roomId",
            new { roomId });

        return row is null ? RoomSurfaceStyle.Default : new(row.FloorAlpha, row.FloorTint, row.WallAlpha, row.WallTint, row.BackgroundColor);
    }

    public void Save(uint roomId, RoomSurfaceStyle style, int byUserId)
    {
        using var connection = database.Connection();

        if (style.IsDefault) {
            connection.Execute("DELETE FROM olympus_room_surface_style WHERE room_id = @roomId", new { roomId });

            return;
        }

        connection.Execute(
            """
            INSERT INTO olympus_room_surface_style (room_id, floor_alpha, floor_tint, wall_alpha, wall_tint, background_color, updated_by, updated_at)
            VALUES (@roomId, @FloorAlpha, @FloorTint, @WallAlpha, @WallTint, @BackgroundColor, @byUserId, @now)
            ON DUPLICATE KEY UPDATE floor_alpha = VALUES(floor_alpha), floor_tint = VALUES(floor_tint), wall_alpha = VALUES(wall_alpha),
                wall_tint = VALUES(wall_tint), background_color = VALUES(background_color), updated_by = VALUES(updated_by), updated_at = VALUES(updated_at)
            """,
            new { roomId, style.FloorAlpha, style.FloorTint, style.WallAlpha, style.WallTint, style.BackgroundColor, byUserId, now = (int)time.GetUtcNow().ToUnixTimeSeconds() });
    }

    private sealed class Row
    {
        public int FloorAlpha { get; set; }
        public int FloorTint { get; set; }
        public int WallAlpha { get; set; }
        public int WallTint { get; set; }
        public int BackgroundColor { get; set; }
    }
}

public sealed class RoomSurfaceStyleComposer(RoomSurfaceStyle style) : IServerPacket
{
    public uint MessageId => Outgoing.RoomSurfaceStyle;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(style.FloorAlpha);
        packet.WriteInteger(style.FloorTint);
        packet.WriteInteger(style.WallAlpha);
        packet.WriteInteger(style.WallTint);
        packet.WriteInteger(style.BackgroundColor);
    }
}

/// <summary>Saved by someone with rights in the room, and shown to everyone in it.</summary>
[PacketId(Incoming.SetRoomSurfaceStyle)]
public sealed class SetRoomSurfaceStyleEvent(RoomSurfaceStyleStore store) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        if (session.GetHabbo()?.CurrentRoom is not { } room || !room.CheckRights(session)) {
            return Task.CompletedTask;
        }

        var floorAlpha = packet.ReadInt();
        var floorTint = packet.ReadInt();
        var wallAlpha = packet.ReadInt();
        var wallTint = packet.ReadInt();
        // An older client stops after the wall tint.
        var backgroundColor = packet.HasDataRemaining() ? packet.ReadInt() : RoomSurfaceStyle.NoTint;
        var style = new RoomSurfaceStyle(floorAlpha, floorTint, wallAlpha, wallTint, backgroundColor);

        store.Save(room.RoomId, style, session.GetHabbo().Id);
        room.SendPacket(new RoomSurfaceStyleComposer(style));

        return Task.CompletedTask;
    }
}

public sealed class RoomSurfaceStyleEntry(RoomSurfaceStyleStore store) : IRoomEntryListener
{
    public void Entered(GameClient session, Room room)
    {
        var style = store.Load(room.RoomId);

        if (!style.IsDefault) {
            session.Send(new RoomSurfaceStyleComposer(style));
        }
    }
}
