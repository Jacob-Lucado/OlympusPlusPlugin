using Dapper;
using Microsoft.Extensions.Logging;
using OlympusPlus.Protocol;
using Plus.Communication.Attributes;
using Plus.Communication.Packets;
using Plus.Database;
using Plus.HabboHotel.GameClients;
using Plus.HabboHotel.Items;
using Plus.HabboHotel.Permissions;
using Plus.HabboHotel.Rooms;
using Plus.HabboHotel.Users;
using Plus.HabboHotel.Users.Authentication;

namespace OlympusPlus.Rooms;

/// <summary>
/// The Builders Tool avatar height. Each tile gets a hidden walk magic tile whose height is the height avatars walk at
/// there, so a builder can raise the floor under players or let them walk under furni.
/// </summary>
public sealed class WalkTileService(IDatabase database, IItemDataManager items, IItemFactory factory, FurniStyleStore styles, ILogger<WalkTileService> logger)
{
    public const string ItemName = "olympus_walk_tile";
    public const double MaxHeight = 40;

    // No furnidata entry: the client draws a placeholder box for it, which a hidden style makes invisible.
    private const int SpriteId = 99900;

    public static bool IsWalkTile(Item item) => item.Definition?.ItemName == ItemName;

    /// <summary>Adds the furni row once and drops tiles that ended up in an inventory.</summary>
    public void Start()
    {
        using (var connection = database.Connection()) {
            connection.Execute(
                """
                INSERT INTO furniture (item_name, public_name, type, width, length, stack_height, can_stack, can_sit, is_walkable, sprite_id, allow_recycle, allow_trade,
                    allow_marketplace_sell, allow_gift, allow_inventory_stack, interaction_type, interaction_modes_count, has_furnidata)
                SELECT @ItemName, 'Avatar height', 's', 1, 1, 0, 1, 0, 1, @SpriteId, 0, 0, 0, 0, 0, 'tile_walkmagic', 1, 0
                WHERE NOT EXISTS (SELECT 1 FROM furniture WHERE item_name = @ItemName)
                """, new { ItemName, SpriteId });
        }

        if (items.GetItemByName(ItemName) is null) {
            items.Init();
        }

        DropStrays();
    }

    /// <summary>A walk tile only lives in a room. Picking up a whole room hands every item to the owner, tiles included.</summary>
    public void DropStrays(int? userId = null)
    {
        if (items.GetItemByName(ItemName) is not { } definition) {
            return;
        }

        using var connection = database.Connection();
        var removed = connection.Execute(
            "DELETE FROM items WHERE base_item = @Id AND room_id = 0" + (userId is null ? "" : " AND user_id = @userId"), new { definition.Id, userId });

        if (removed > 0 && userId is null) {
            logger.LogInformation("OlympusPlus removed {count} walk tiles left in inventories.", removed);
        }
    }

    /// <summary>A negative height removes the tile.</summary>
    public void Set(GameClient session, Room room, int x, int y, double height)
    {
        var model = room.GetGameMap().Model;

        if (x < 0 || y < 0 || x >= model.MapSizeX || y >= model.MapSizeY || model.SqState[x, y] == SquareState.Blocked) {
            return;
        }

        if (height < 0) {
            Remove(room, Tiles(room).Where(item => item.GetX == x && item.GetY == y).ToList());
        }
        else if (Place(session, room, [(x, y)], height) == 0) {
            return;
        }

        room.GetRoomUserManager().UpdateUserStatusses();
    }

    /// <summary>Every open tile but the door, which keeps the height players enter at. A negative height removes them all.</summary>
    public void SetAll(GameClient session, Room room, double height)
    {
        if (height < 0) {
            Remove(room, Tiles(room).ToList());
            room.GetRoomUserManager().UpdateUserStatusses();

            return;
        }

        var model = room.GetGameMap().Model;
        var tiles = new List<(int X, int Y)>();

        for (var x = 0; x < model.MapSizeX; x++) {
            for (var y = 0; y < model.MapSizeY; y++) {
                if (model.SqState[x, y] != SquareState.Blocked && (x != model.DoorX || y != model.DoorY)) {
                    tiles.Add((x, y));
                }
            }
        }

        Place(session, room, tiles, height);
        room.GetRoomUserManager().UpdateUserStatusses();
    }

    private static IEnumerable<Item> Tiles(Room room) => room.GetRoomItemHandler().GetFloor.Where(IsWalkTile).ToList();

    // Moves the tiles already there and creates the rest in one go. Returns how many tiles changed.
    private int Place(GameClient session, Room room, IReadOnlyList<(int X, int Y)> tiles, double height)
    {
        var z = Math.Round(Math.Min(MaxHeight, height), 2);
        var handler = room.GetRoomItemHandler();
        var existing = Tiles(room).GroupBy(item => (item.GetX, item.GetY)).ToDictionary(group => group.Key, group => group.First());
        var changed = 0;

        foreach (var tile in tiles.Where(existing.ContainsKey)) {
            var item = existing[tile];

            if (Math.Abs(item.GetZ - z) > 0.001 && handler.SetFloorItem(item, item.GetX, item.GetY, z)) {
                changed++;
            }
        }

        var missing = tiles.Where(tile => !existing.ContainsKey(tile)).ToList();

        if (missing.Count == 0 || items.GetItemByName(ItemName) is not { } definition) {
            return changed;
        }

        // Owned by the room owner, like the room's other furni.
        var created = factory.CreateMultipleItems(definition, room.OwnerId, "", missing.Count);
        var hidden = created.Select(item => new FurniStyle(item.Id, 0, 100, 0, 0, FurniStyle.NoTint)).ToList();

        // Sent before the tiles: the client keeps a style that arrives first and applies it as the furni appears.
        styles.Save(room.RoomId, hidden, session.GetHabbo()?.Id ?? 0);
        room.SendPacket(new FurniStyleComposer(hidden));

        for (var i = 0; i < created.Count; i++) {
            if (handler.SetFloorItem(session, created[i], missing[i].X, missing[i].Y, 0, true, false, true, height: z)) {
                changed++;
            }
        }

        // A tile the room refused was never placed: its row would otherwise sit in the owner's inventory.
        DropStrays(room.OwnerId);

        return changed;
    }

    private void Remove(Room room, IReadOnlyCollection<Item> tiles)
    {
        foreach (var item in tiles) {
            room.GetRoomItemHandler().DeleteFurniture(item);
        }

        styles.Save(room.RoomId, tiles.Select(item => FurniStyle.DefaultFor(item.Id)), 0);
    }
}

/// <summary>Clears walk tiles a room pick-up put in the player's inventory.</summary>
public sealed class WalkTileLogins(WalkTileService tiles) : IAuthenticationTask
{
    public Task UserLoggedIn(Habbo habbo)
    {
        tiles.DropStrays(habbo.Id);

        return Task.CompletedTask;
    }

    public void UserLoggedOut(Habbo habbo) { }
}

/// <summary>Tile x, tile y and the avatar height times 100. A negative height removes the tile.</summary>
[PacketId(Incoming.BuildersToolWalkTile)]
public sealed class BuildersToolWalkTileEvent(WalkTileService tiles) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var x = packet.ReadInt();
        var y = packet.ReadInt();
        var height = packet.ReadInt();

        if (WalkTileRights.Room(session) is { } room) {
            tiles.Set(session, room, x, y, height < 0 ? -1 : height / 100.0);
        }

        return Task.CompletedTask;
    }
}

/// <summary>The avatar height times 100 for the whole room. A negative height removes every walk tile.</summary>
[PacketId(Incoming.BuildersToolRoomWalkTile)]
public sealed class BuildersToolRoomWalkTileEvent(WalkTileService tiles) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var height = packet.ReadInt();

        if (WalkTileRights.Room(session) is { } room) {
            tiles.SetAll(session, room, height < 0 ? -1 : height / 100.0);
        }

        return Task.CompletedTask;
    }
}

internal static class WalkTileRights
{
    /// <summary>The same people who can set a stack tile's height.</summary>
    public static Room? Room(GameClient session) =>
        session.GetHabbo() is { CurrentRoom: { } room } habbo && (room.CheckRights(session, false, true) || habbo.Access.Can(PermissionKeys.RoomItemUseAnyStackTile))
            ? room
            : null;
}
