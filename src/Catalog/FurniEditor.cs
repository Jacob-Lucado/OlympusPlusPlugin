using System.Text.Json;
using Dapper;
using OlympusPlus.Database;
using OlympusPlus.Protocol;
using Plus.Communication.Attributes;
using Plus.Communication.Packets;
using Plus.Communication.Packets.Outgoing.Catalog;
using Plus.Database;
using Plus.HabboHotel.Catalog;
using Plus.HabboHotel.GameClients;
using Plus.HabboHotel.Items;
using Plus.HabboHotel.Permissions;
using Plus.HabboHotel.Users;

namespace OlympusPlus.Catalog;

public sealed class FurnidataBackupTable : IOlympusTable
{
    public string Name => "olympus_furnidata_backup";

    public string CreateStatement => """
        CREATE TABLE IF NOT EXISTS `olympus_furnidata_backup` (
            `furniture_id` INT NOT NULL,
            `name` VARCHAR(255) NULL,
            `description` VARCHAR(1024) NULL,
            `saved_at` INT NOT NULL,
            PRIMARY KEY (`furniture_id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4
        """;
}

public sealed record FurniRow
{
    public int Id { get; init; }
    public int SpriteId { get; init; }
    public string ItemName { get; init; } = "";
    public string PublicName { get; init; } = "";
    public string Type { get; init; } = "s";
    public int Width { get; init; }
    public int Length { get; init; }
    public double StackHeight { get; init; }
    public bool CanStack { get; init; }
    public bool IsWalkable { get; init; }
    public bool CanSit { get; init; }
    public bool CanLay { get; init; }
    public string InteractionType { get; init; } = "";
    public int InteractionModesCount { get; init; }
    public bool AllowGift { get; init; }
    public bool AllowTrade { get; init; }
    public bool AllowRecycle { get; init; }
    public bool AllowMarketplaceSell { get; init; }
    public bool AllowInventoryStack { get; init; }
    public string VendingIds { get; init; } = "";
    public string CustomParams { get; init; } = "";
    public int EffectId { get; init; }
    public string HeightAdjustable { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string Classname { get; init; } = "";
    public string Category { get; init; } = "";
    public string FurniLine { get; init; } = "";
    public string Environment { get; init; } = "";
    public string PartColors { get; init; } = "";
    public int UsageCount { get; init; }
}

/// <summary>
/// The furni editor on PlusEMU's furniture table. Edits reload the item definitions, and name or description edits
/// also reload the catalog, which rebuilds the furnidata clients download.
/// </summary>
public sealed class FurniEditorService(IDatabase database, IItemDataManager items, ICatalogManager catalog, IGameClientManager clients, TimeProvider time)
{
    public const int PageSize = 20;

    private const string Select = """
        SELECT f.id AS Id, f.sprite_id AS SpriteId, f.item_name AS ItemName, f.public_name AS PublicName, f.type AS Type,
            f.width AS Width, f.length AS Length, f.stack_height AS StackHeight, f.can_stack AS CanStack, f.is_walkable AS IsWalkable,
            f.can_sit AS CanSit, f.can_lay_on AS CanLay, COALESCE(f.interaction_type, '') AS InteractionType,
            f.interaction_modes_count AS InteractionModesCount, f.allow_gift AS AllowGift, f.allow_trade AS AllowTrade,
            f.allow_recycle AS AllowRecycle, f.allow_marketplace_sell AS AllowMarketplaceSell, f.allow_inventory_stack AS AllowInventoryStack,
            COALESCE(f.vending_ids, '') AS VendingIds, COALESCE(f.custom_params, '') AS CustomParams, COALESCE(f.effect_id, 0) AS EffectId,
            COALESCE(f.height_adjustable, '') AS HeightAdjustable, COALESCE(f.name, '') AS Name, COALESCE(f.description, '') AS Description,
            COALESCE(f.furnidata_classname, f.item_name) AS Classname, COALESCE(f.category, '') AS Category,
            COALESCE(f.furni_line, '') AS FurniLine, COALESCE(f.environment, '') AS Environment, COALESCE(f.part_colors, '') AS PartColors
        FROM furniture f
        """;

    // Sorting uses one of these columns only, never text from the client.
    private static readonly Dictionary<string, string> SortColumns = new(StringComparer.Ordinal) {
        ["id"] = "f.id",
        ["spriteId"] = "f.sprite_id",
        ["itemName"] = "f.item_name",
        ["publicName"] = "f.public_name",
        ["type"] = "f.type",
        ["interactionType"] = "f.interaction_type"
    };

    public async Task<(List<FurniRow> Rows, int Total, int Page)> Search(string query, string type, int page, string sortField, string sortDir)
    {
        query = query.Trim();
        page = Math.Max(1, page);

        var column = SortColumns.GetValueOrDefault(sortField, "f.id");
        var direction = sortDir.Equals("desc", StringComparison.OrdinalIgnoreCase) ? "DESC" : "ASC";
        var where = "WHERE (@query = '' OR f.item_name LIKE @like OR f.public_name LIKE @like OR f.name LIKE @like OR f.id = @id OR f.sprite_id = @id) AND (@type = '' OR f.type = @type)";
        var values = new {
            query,
            like = "%" + query.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%",
            id = int.TryParse(query, out var id) ? id : -1,
            type = type is "s" or "i" ? type : "",
            offset = (page - 1) * PageSize,
            limit = PageSize
        };

        using var connection = database.Connection();

        var total = await connection.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM furniture f {where}", values);
        var rows = await connection.QueryAsync<FurniRow>($"{Select} {where} ORDER BY {column} {direction}, f.id LIMIT @offset, @limit", values);

        return (rows.ToList(), total, page);
    }

    public async Task<FurniRow?> Find(int id)
    {
        using var connection = database.Connection();

        var row = await connection.QueryFirstOrDefaultAsync<FurniRow>(Select + " WHERE f.id = @id", new { id });

        return row == null ? null : row with { UsageCount = await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM items WHERE base_item = @id", new { id }) };
    }

    public async Task<int?> FindBySprite(int spriteId)
    {
        using var connection = database.Connection();

        return await connection.ExecuteScalarAsync<int?>("SELECT id FROM furniture WHERE sprite_id = @spriteId ORDER BY id LIMIT 1", new { spriteId });
    }

    public async Task<List<(int OfferId, string Name, int Credits, int Points, int PointsType, int PageId, string PageName)>> CatalogUses(int id)
    {
        using var connection = database.Connection();

        return (await connection.QueryAsync<(int, string, int, int, int, int, string)>("""
            SELECT o.id, o.localization_key, o.cost_credits, o.cost_points, o.points_type, COALESCE(po.page_id, 0), COALESCE(p.caption, '')
            FROM catalog_offer_products cp
            JOIN catalog_offers o ON o.id = cp.offer_id
            LEFT JOIN catalog_page_offers po ON po.offer_id = o.id
            LEFT JOIN catalog_pages p ON p.id = po.page_id
            WHERE cp.furniture_id = @id ORDER BY o.id LIMIT 50
            """, new { id })).ToList();
    }

    public static string FurnidataJson(FurniRow row) => JsonSerializer.Serialize(new {
        id = row.SpriteId,
        classname = row.Classname,
        name = row.Name,
        description = row.Description,
        category = row.Category,
        furniline = row.FurniLine,
        environment = row.Environment,
        partcolors = row.PartColors,
        xdim = row.Width,
        ydim = row.Length,
        customparams = row.CustomParams
    });

    /// <summary>The interaction names in use, as PlusEMU reads them from the furniture table.</summary>
    public async Task<List<string>> Interactions()
    {
        using var connection = database.Connection();

        var used = await connection.QueryAsync<string>("SELECT DISTINCT interaction_type FROM furniture WHERE interaction_type IS NOT NULL AND interaction_type <> ''");

        return used.Append("default").Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal).ToList();
    }

    /// <summary>A name PlusEMU turns into a real interaction, or default for plain furni.</summary>
    private static bool KnownInteraction(string name) => name == "default" || InteractionTypes.GetTypeFromString(name) != InteractionType.None;

    // The editor sends Olympus's field names; each maps to one furniture column.
    private static readonly Dictionary<string, (string Column, JsonValueKind Kind)> Fields = new(StringComparer.Ordinal) {
        ["spriteId"] = ("sprite_id", JsonValueKind.Number),
        ["itemName"] = ("item_name", JsonValueKind.String),
        ["publicName"] = ("public_name", JsonValueKind.String),
        ["type"] = ("type", JsonValueKind.String),
        ["width"] = ("width", JsonValueKind.Number),
        ["length"] = ("length", JsonValueKind.Number),
        ["stackHeight"] = ("stack_height", JsonValueKind.Number),
        ["allowStack"] = ("can_stack", JsonValueKind.True),
        ["allowWalk"] = ("is_walkable", JsonValueKind.True),
        ["allowSit"] = ("can_sit", JsonValueKind.True),
        ["allowLay"] = ("can_lay_on", JsonValueKind.True),
        ["interactionType"] = ("interaction_type", JsonValueKind.String),
        ["interactionModesCount"] = ("interaction_modes_count", JsonValueKind.Number),
        ["allowGift"] = ("allow_gift", JsonValueKind.True),
        ["allowTrade"] = ("allow_trade", JsonValueKind.True),
        ["allowRecycle"] = ("allow_recycle", JsonValueKind.True),
        ["allowMarketplaceSell"] = ("allow_marketplace_sell", JsonValueKind.True),
        ["allowInventoryStack"] = ("allow_inventory_stack", JsonValueKind.True),
        ["vendingIds"] = ("vending_ids", JsonValueKind.String),
        ["customparams"] = ("custom_params", JsonValueKind.String),
        ["effectIdMale"] = ("effect_id", JsonValueKind.Number),
        ["effectIdFemale"] = ("effect_id", JsonValueKind.Number),
        ["multiheight"] = ("height_adjustable", JsonValueKind.String)
    };

    public async Task<(bool Ok, string Message)> Update(Habbo actor, int id, string json)
    {
        if (await Find(id) is not { } before) return (false, "That furni no longer exists.");

        Dictionary<string, JsonElement>? fields;

        try {
            fields = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json);
        } catch (JsonException) {
            return (false, "The changes could not be read.");
        }

        if (fields == null || fields.Count == 0) return (false, "Nothing to save.");

        var sets = new List<string>();
        var values = new DynamicParameters();
        values.Add("id", id);

        foreach (var (key, value) in fields) {
            if (!Fields.TryGetValue(key, out var field)) continue;

            var name = "p" + sets.Count;
            object? parsed = field.Kind switch {
                JsonValueKind.Number when value.ValueKind == JsonValueKind.Number => field.Column == "stack_height" ? value.GetDouble() : value.TryGetInt32(out var number) ? number : null,
                JsonValueKind.Number when value.ValueKind == JsonValueKind.String && double.TryParse(value.GetString(), out var text) => field.Column == "stack_height" ? text : (int)text,
                JsonValueKind.True when value.ValueKind is JsonValueKind.True or JsonValueKind.False => value.GetBoolean(),
                JsonValueKind.String when value.ValueKind == JsonValueKind.String => value.GetString() ?? "",
                JsonValueKind.String when value.ValueKind == JsonValueKind.Number => value.GetRawText(),
                _ => null
            };

            if (parsed == null) return (false, $"{key} has the wrong kind of value.");
            if (field.Column == "type" && parsed is string kind && kind is not ("s" or "i")) return (false, "The type must be s (floor) or i (wall).");
            if (field.Column is "item_name" or "public_name" && parsed is string label && (label.Trim().Length == 0 || label.Length > 56)) return (false, "Names must be 1 to 56 characters.");
            if (field.Column == "interaction_type" && parsed is string interaction && interaction.Length > 0 && !KnownInteraction(interaction)) return (false, $"{interaction} is not an interaction this hotel knows.");
            if (sets.Any(set => set.StartsWith($"`{field.Column}`", StringComparison.Ordinal))) continue;

            sets.Add($"`{field.Column}` = @{name}");
            values.Add(name, parsed);
        }

        if (sets.Count == 0) return (false, "Nothing to save.");

        using (var connection = database.Connection()) {
            await connection.ExecuteAsync($"UPDATE furniture SET {string.Join(", ", sets)} WHERE id = @id LIMIT 1", values);
        }

        items.Init();

        return (true, $"{before.ItemName} was saved.");
    }

    public async Task<(bool Ok, string Message)> Delete(int id)
    {
        if (await Find(id) is not { } row) return (false, "That furni no longer exists.");
        if (row.UsageCount > 0) return (false, $"{row.ItemName} is still owned {row.UsageCount} times, so it cannot be deleted.");
        if ((await CatalogUses(id)).Count > 0) return (false, $"{row.ItemName} is still sold in the catalog. Remove its offers first.");

        using (var connection = database.Connection()) {
            await connection.ExecuteAsync("DELETE FROM furniture WHERE id = @id LIMIT 1", new { id });
        }

        items.Init();

        return (true, $"{row.ItemName} was deleted.");
    }

    public async Task<(bool Ok, string Message)> UpdateFurnidata(int id, string json)
    {
        if (await Find(id) is not { } row) return (false, "That furni no longer exists.");

        string? name, description;

        try {
            using var document = JsonDocument.Parse(json);
            name = document.RootElement.TryGetProperty("name", out var n) ? n.GetString() : null;
            description = document.RootElement.TryGetProperty("description", out var d) ? d.GetString() : null;
        } catch (Exception exception) when (exception is JsonException or InvalidOperationException) {
            return (false, "The changes could not be read.");
        }

        if (name is { Length: > 255 } || description is { Length: > 1024 }) return (false, "That text is too long.");

        using (var connection = database.Connection()) {
            // The first edit keeps the original text, so it can be put back later.
            await connection.ExecuteAsync("""
                INSERT IGNORE INTO olympus_furnidata_backup (furniture_id, name, description, saved_at) VALUES (@id, @name, @description, @now)
                """, new { id, name = row.Name, description = row.Description, now = (int)time.GetUtcNow().ToUnixTimeSeconds() });
            await connection.ExecuteAsync("""
                UPDATE furniture SET name = COALESCE(@name, name), description = COALESCE(@description, description), has_furnidata = 1 WHERE id = @id LIMIT 1
                """, new { id, name, description });
        }

        await RefreshFurnidata();

        return (true, $"The text of {row.ItemName} was saved.");
    }

    public async Task<(bool Ok, string Message)> RevertFurnidata(int id)
    {
        using var connection = database.Connection();

        var backup = await connection.QueryFirstOrDefaultAsync<(string? Name, string? Description)?>("SELECT name, description FROM olympus_furnidata_backup WHERE furniture_id = @id", new { id });

        if (backup is not { } original) return (false, "This furni still has its original text.");

        await connection.ExecuteAsync("UPDATE furniture SET name = @name, description = @description WHERE id = @id LIMIT 1; DELETE FROM olympus_furnidata_backup WHERE furniture_id = @id", new { id, name = original.Name, description = original.Description });
        await RefreshFurnidata();

        return (true, "The original text is back.");
    }

    private async Task RefreshFurnidata()
    {
        // The furnidata clients download is rebuilt when the catalog revision changes.
        await catalog.Init();
        clients.SendPacket(new CatalogUpdatedComposer());
    }
}

// ---------------------------------------------------------------- packets

internal static class FurniWriter
{
    public static void Item(IOutgoingPacket packet, FurniRow row)
    {
        packet.WriteInteger(row.Id);
        packet.WriteInteger(row.SpriteId);
        packet.WriteString(row.ItemName);
        packet.WriteString(row.PublicName);
        packet.WriteString(row.Type);
        packet.WriteInteger(row.Width);
        packet.WriteInteger(row.Length);
        packet.WriteDouble(row.StackHeight);
        packet.WriteBoolean(row.CanStack);
        packet.WriteBoolean(row.IsWalkable);
        packet.WriteBoolean(row.CanSit);
        packet.WriteBoolean(row.CanLay);
        packet.WriteString(row.InteractionType);
        packet.WriteInteger(row.InteractionModesCount);
    }
}

public sealed class FurniEditorSearchResultComposer(IReadOnlyList<FurniRow> rows, int total, int page) : IServerPacket
{
    public uint MessageId => Outgoing.FurniEditorSearchResult;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(rows.Count);

        foreach (var row in rows) FurniWriter.Item(packet, row);

        packet.WriteInteger(total);
        packet.WriteInteger(page);
    }
}

public sealed class FurniEditorDetailResultComposer(FurniRow row, IReadOnlyList<(int OfferId, string Name, int Credits, int Points, int PointsType, int PageId, string PageName)> offers) : IServerPacket
{
    public uint MessageId => Outgoing.FurniEditorDetailResult;

    public void Compose(IOutgoingPacket packet)
    {
        FurniWriter.Item(packet, row);
        packet.WriteBoolean(row.AllowGift);
        packet.WriteBoolean(row.AllowTrade);
        packet.WriteBoolean(row.AllowRecycle);
        packet.WriteBoolean(row.AllowMarketplaceSell);
        packet.WriteBoolean(row.AllowInventoryStack);
        packet.WriteString(row.VendingIds);
        packet.WriteString(row.CustomParams);
        packet.WriteInteger(row.EffectId);
        packet.WriteInteger(row.EffectId);
        packet.WriteString("");
        packet.WriteString(row.HeightAdjustable);
        packet.WriteString(row.Description);
        packet.WriteInteger(row.UsageCount);
        packet.WriteInteger(offers.Count);

        foreach (var offer in offers) {
            packet.WriteInteger(offer.OfferId);
            packet.WriteString(offer.Name);
            packet.WriteInteger(offer.Credits);
            packet.WriteInteger(offer.Points);
            packet.WriteInteger(offer.PointsType);
            packet.WriteInteger(offer.PageId);
            packet.WriteString(offer.PageName);
        }

        packet.WriteString(FurniEditorService.FurnidataJson(row));
        packet.WriteString("{}");
    }
}

public sealed class FurniEditorInteractionsResultComposer(IReadOnlyList<string> interactions) : IServerPacket
{
    public uint MessageId => Outgoing.FurniEditorInteractionsResult;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(interactions.Count);

        foreach (var interaction in interactions) packet.WriteString(interaction);
    }
}

public sealed class FurniEditorResultComposer(bool success, string message, int id) : IServerPacket
{
    public uint MessageId => Outgoing.FurniEditorResult;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteBoolean(success);
        packet.WriteString(message);
        packet.WriteInteger(id);
    }
}

public sealed class FurniEditorImportTextResultComposer(FurniRow? row) : IServerPacket
{
    public uint MessageId => Outgoing.FurniEditorImportTextResult;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteBoolean(row != null);
        packet.WriteString(row?.Name ?? "");
        packet.WriteString(row?.Description ?? "");
        packet.WriteString(row?.Classname ?? "");
    }
}

internal static class FurniEditorGate
{
    public static Habbo? Editor(GameClient session) =>
        session.GetHabbo() is { } habbo && habbo.Access.Can(PermissionKeys.CommandUpdateFurni) ? habbo : null;

    public static async Task SendDetail(GameClient session, FurniEditorService editor, int id)
    {
        if (await editor.Find(id) is { } row) session.Send(new FurniEditorDetailResultComposer(row, await editor.CatalogUses(id)));
        else session.Send(new FurniEditorResultComposer(false, "That furni does not exist.", id));
    }
}

[PacketId(Incoming.FurniEditorSearch)]
public sealed class FurniEditorSearchEvent(FurniEditorService editor) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var query = packet.ReadString();
        var type = packet.ReadString();
        var page = packet.ReadInt();
        var sortField = packet.ReadString();
        var sortDir = packet.ReadString();

        if (FurniEditorGate.Editor(session) == null) return;

        var (rows, total, current) = await editor.Search(query, type, page, sortField, sortDir);

        session.Send(new FurniEditorSearchResultComposer(rows, total, current));
    }
}

[PacketId(Incoming.FurniEditorDetail)]
public sealed class FurniEditorDetailEvent(FurniEditorService editor) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var id = packet.ReadInt();

        if (FurniEditorGate.Editor(session) != null) await FurniEditorGate.SendDetail(session, editor, id);
    }
}

[PacketId(Incoming.FurniEditorBySprite)]
public sealed class FurniEditorBySpriteEvent(FurniEditorService editor) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var spriteId = packet.ReadInt();

        if (FurniEditorGate.Editor(session) == null) return;

        if (await editor.FindBySprite(spriteId) is { } id) await FurniEditorGate.SendDetail(session, editor, id);
        else session.Send(new FurniEditorResultComposer(false, $"No furni uses sprite {spriteId}.", 0));
    }
}

[PacketId(Incoming.FurniEditorInteractions)]
public sealed class FurniEditorInteractionsEvent(FurniEditorService editor) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        if (FurniEditorGate.Editor(session) != null) session.Send(new FurniEditorInteractionsResultComposer(await editor.Interactions()));
    }
}

[PacketId(Incoming.FurniEditorUpdate)]
public sealed class FurniEditorUpdateEvent(FurniEditorService editor) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var id = packet.ReadInt();
        var json = packet.ReadString();

        if (FurniEditorGate.Editor(session) is not { } habbo) return;

        var (ok, message) = await editor.Update(habbo, id, json);

        session.Send(new FurniEditorResultComposer(ok, message, id));

        if (ok) await FurniEditorGate.SendDetail(session, editor, id);
    }
}

[PacketId(Incoming.FurniEditorDelete)]
public sealed class FurniEditorDeleteEvent(FurniEditorService editor) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var id = packet.ReadInt();

        if (FurniEditorGate.Editor(session) == null) return;

        var (ok, message) = await editor.Delete(id);

        session.Send(new FurniEditorResultComposer(ok, message, id));
    }
}

[PacketId(Incoming.FurniEditorUpdateFurnidata)]
public sealed class FurniEditorUpdateFurnidataEvent(FurniEditorService editor) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var id = packet.ReadInt();
        var json = packet.ReadString();

        if (FurniEditorGate.Editor(session) == null) return;

        var (ok, message) = await editor.UpdateFurnidata(id, json);

        session.Send(new FurniEditorResultComposer(ok, message, id));

        if (ok) await FurniEditorGate.SendDetail(session, editor, id);
    }
}

[PacketId(Incoming.FurniEditorRevertFurnidata)]
public sealed class FurniEditorRevertFurnidataEvent(FurniEditorService editor) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var id = packet.ReadInt();

        if (FurniEditorGate.Editor(session) == null) return;

        var (ok, message) = await editor.RevertFurnidata(id);

        session.Send(new FurniEditorResultComposer(ok, message, id));

        if (ok) await FurniEditorGate.SendDetail(session, editor, id);
    }
}

[PacketId(Incoming.FurniEditorImportText)]
public sealed class FurniEditorImportTextEvent(FurniEditorService editor) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var id = packet.ReadInt();

        if (FurniEditorGate.Editor(session) != null) session.Send(new FurniEditorImportTextResultComposer(await editor.Find(id)));
    }
}
