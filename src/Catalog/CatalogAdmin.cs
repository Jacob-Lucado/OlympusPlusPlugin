using System.Data;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Dapper;
using OlympusPlus.Protocol;
using Plus.Communication.Attributes;
using Plus.Communication.Packets;
using Plus.Communication.Packets.Outgoing.Catalog;
using Plus.Database;
using Plus.HabboHotel.Catalog;
using Plus.HabboHotel.GameClients;
using Plus.HabboHotel.Permissions;
using Plus.HabboHotel.Users;

namespace OlympusPlus.Catalog;

public sealed record CatalogAdminPage
{
    public int Id { get; init; }
    public int? ParentId { get; init; }
    public string Caption { get; init; } = "";
    public int Icon { get; init; }
    public string? RequiredPermission { get; init; }
    public int Position { get; init; }
    public string? Link { get; init; }
    public string Layout { get; init; } = "default_3x3";
    public string CatalogMode { get; init; } = "NORMAL";
    public bool Visible { get; init; } = true;
    public bool Enabled { get; init; } = true;
    public int RequiredClubLevel { get; init; }
    public string Headline { get; init; } = "";
    public string Teaser { get; init; } = "";
    public string Special { get; init; } = "";
    public string Text1 { get; init; } = "";
    public string Text2 { get; init; } = "";
    public string TextDetails { get; init; } = "";
    public string TextTeaser { get; init; } = "";
}

public sealed record CatalogAdminOffer
{
    public int Id { get; init; }
    public int PageId { get; init; }
    public string ItemIds { get; init; } = "";
    public string Name { get; init; } = "";
    public int CostCredits { get; init; }
    public int CostPoints { get; init; }
    public int PointsType { get; init; }
    public int Amount { get; init; } = 1;
    public int ClubLevel { get; init; }
    public string ExtraParam { get; init; } = "";
    public bool BulkPurchase { get; init; } = true;
    public int LimitedStack { get; init; }
    public int LimitedSold { get; init; }
    public int Position { get; init; }
}

/// <summary>The page fields the editor sends, in Olympus's names.</summary>
public sealed record CatalogPageInput(
    string Caption, string Link, string Layout, int Icon, int MinRank, bool Visible, bool Enabled, int Position, int ParentId,
    string CatalogType, bool ClubOnly, bool VipOnly, string Headline, string Teaser, string Special, string Text1, string Text2,
    string TextDetails, string TextTeaser);

/// <summary>The offer fields the editor sends, in Olympus's names.</summary>
public sealed record CatalogOfferInput(
    int PageId, string ItemIds, string Name, int CostCredits, int CostPoints, int PointsType, int Amount, int ClubOnly,
    string ExtraData, bool HaveOffer, int LimitedStack, int Position);

/// <summary>
/// The catalog editor on PlusEMU's catalog tables. PlusEMU has no drafts, so every change goes live at once: the
/// catalog reloads, every open catalog is told to refresh, and the change is written to catalog_admin_log.
/// </summary>
public sealed class CatalogAdminService(IDatabase database, ICatalogManager catalog, IGameClientManager clients)
{
    // The editor always works on the live catalog, so the session has one fixed version.
    public const int LiveVersion = 1;

    private int _revision = 1;

    public int Revision => Volatile.Read(ref _revision);

    private static string Mode(string catalogType) => catalogType.Equals("BUILDER", StringComparison.OrdinalIgnoreCase) || catalogType.Equals("BUILDERS_CLUB", StringComparison.OrdinalIgnoreCase) ? "BUILDERS_CLUB" : "NORMAL";

    private static string ClientType(string mode) => mode == "BUILDERS_CLUB" ? "BUILDER" : "NORMAL";

    // ---------------------------------------------------------------- reading

    private const string PageSelect = """
        SELECT p.id AS Id, p.parent_id AS ParentId, p.caption AS Caption, p.icon AS Icon, p.required_permission AS RequiredPermission,
            p.position AS Position, p.link AS Link, p.layout AS Layout, p.catalog_mode AS CatalogMode, p.visible AS Visible,
            p.enabled AS Enabled, p.required_club_level AS RequiredClubLevel,
            COALESCE((SELECT image FROM catalog_page_images WHERE page_id = p.id AND slot = 0), '') AS Headline,
            COALESCE((SELECT image FROM catalog_page_images WHERE page_id = p.id AND slot = 1), '') AS Teaser,
            COALESCE((SELECT image FROM catalog_page_images WHERE page_id = p.id AND slot = 2), '') AS Special,
            COALESCE((SELECT text FROM catalog_page_texts WHERE page_id = p.id AND slot = 0), '') AS Text1,
            COALESCE((SELECT text FROM catalog_page_texts WHERE page_id = p.id AND slot = 1), '') AS TextDetails,
            COALESCE((SELECT text FROM catalog_page_texts WHERE page_id = p.id AND slot = 2), '') AS TextTeaser,
            COALESCE((SELECT text FROM catalog_page_texts WHERE page_id = p.id AND slot = 3), '') AS Text2
        FROM catalog_pages p
        """;

    public async Task<CatalogAdminPage?> Page(int pageId)
    {
        using var connection = database.Connection();

        return await connection.QueryFirstOrDefaultAsync<CatalogAdminPage>(PageSelect + " WHERE p.id = @pageId", new { pageId });
    }

    public async Task<List<CatalogAdminPage>> Pages()
    {
        using var connection = database.Connection();

        return (await connection.QueryAsync<CatalogAdminPage>(PageSelect + " ORDER BY p.position, p.id")).ToList();
    }

    public async Task<CatalogAdminOffer?> Offer(int offerId)
    {
        using var connection = database.Connection();

        var offer = await connection.QueryFirstOrDefaultAsync<CatalogAdminOffer>("""
            SELECT o.id AS Id, COALESCE(po.page_id, 0) AS PageId, o.localization_key AS Name, o.cost_credits AS CostCredits,
                o.cost_points AS CostPoints, o.points_type AS PointsType, o.club_level AS ClubLevel, o.bulk_purchase AS BulkPurchase,
                COALESCE(po.position, 0) AS Position, COALESCE(l.stack, 0) AS LimitedStack, COALESCE(l.sold, 0) AS LimitedSold
            FROM catalog_offers o
            LEFT JOIN catalog_page_offers po ON po.offer_id = o.id
            LEFT JOIN catalog_offer_limited l ON l.offer_id = o.id
            WHERE o.id = @offerId LIMIT 1
            """, new { offerId });

        if (offer == null) return null;

        var products = (await connection.QueryAsync<(string Type, int? FurnitureId, int Amount, string ExtraParam)>(
            "SELECT product_type, furniture_id, amount, extra_param FROM catalog_offer_products WHERE offer_id = @offerId ORDER BY position", new { offerId })).ToList();

        return offer with {
            ItemIds = string.Join(';', products.Where(product => product.FurnitureId != null).Select(product => product.FurnitureId)),
            Amount = products.FirstOrDefault().Amount is > 0 and var amount ? amount : 1,
            ExtraParam = products.FirstOrDefault().ExtraParam ?? ""
        };
    }

    // ---------------------------------------------------------------- writing

    private static (int ClubLevel, string? Permission) Access(CatalogPageInput input, string? existingPermission)
    {
        var clubLevel = input.VipOnly ? 2 : input.ClubOnly ? 1 : 0;
        // PlusEMU gates pages by permission rather than rank: rank 1 is everyone, anything higher keeps a staff permission.
        var permission = input.MinRank <= 1 ? null : existingPermission ?? "catalog.pages.administrator";

        return (clubLevel, permission);
    }

    public async Task<(bool Ok, string Message, int Id)> SavePage(Habbo actor, int pageId, CatalogPageInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Caption)) return (false, "A page needs a name.", 0);

        var before = pageId > 0 ? await Page(pageId) : null;

        if (pageId > 0 && before == null) return (false, "That page no longer exists.", 0);
        if (input.ParentId > 0 && (input.ParentId == pageId || await Page(input.ParentId) == null)) return (false, "Choose a parent page that exists.", 0);

        var (clubLevel, permission) = Access(input, before?.RequiredPermission);

        using var connection = database.Connection();
        connection.Open();
        using var transaction = connection.BeginTransaction(IsolationLevel.ReadCommitted);

        var values = new {
            pageId,
            parentId = input.ParentId > 0 ? input.ParentId : (int?)null,
            caption = input.Caption.Trim(),
            icon = input.Icon,
            permission,
            position = input.Position,
            link = string.IsNullOrWhiteSpace(input.Link) ? null : input.Link.Trim(),
            layout = string.IsNullOrWhiteSpace(input.Layout) ? "default_3x3" : input.Layout.Trim(),
            mode = Mode(input.CatalogType),
            visible = input.Visible,
            enabled = input.Enabled,
            clubLevel
        };

        if (pageId > 0) {
            await connection.ExecuteAsync("""
                UPDATE catalog_pages SET parent_id = @parentId, caption = @caption, icon = @icon, required_permission = @permission,
                    position = @position, link = @link, layout = @layout, catalog_mode = @mode, visible = @visible, enabled = @enabled,
                    required_club_level = @clubLevel WHERE id = @pageId
                """, values, transaction);
        } else {
            pageId = await connection.ExecuteScalarAsync<int>("""
                INSERT INTO catalog_pages (parent_id, caption, icon, required_permission, position, link, layout, catalog_mode, visible, enabled, required_club_level)
                VALUES (@parentId, @caption, @icon, @permission, @position, @link, @layout, @mode, @visible, @enabled, @clubLevel);
                SELECT LAST_INSERT_ID();
                """, values, transaction);
        }

        await connection.ExecuteAsync("DELETE FROM catalog_page_images WHERE page_id = @pageId; DELETE FROM catalog_page_texts WHERE page_id = @pageId", new { pageId }, transaction);

        foreach (var (slot, image) in new[] { (0, input.Headline), (1, input.Teaser), (2, input.Special) }) {
            await connection.ExecuteAsync("INSERT INTO catalog_page_images (page_id, slot, image) VALUES (@pageId, @slot, @image)", new { pageId, slot, image = image ?? "" }, transaction);
        }

        foreach (var (slot, text) in new[] { (0, input.Text1), (1, input.TextDetails), (2, input.TextTeaser), (3, input.Text2) }) {
            if (slot == 3 && string.IsNullOrEmpty(text)) continue;

            await connection.ExecuteAsync("INSERT INTO catalog_page_texts (page_id, slot, text) VALUES (@pageId, @slot, @text)", new { pageId, slot, text = text ?? "" }, transaction);
        }

        await Log(connection, transaction, actor, before == null ? "create_page" : "save_page", "PAGE", pageId, before == null ? "INSERT" : "UPDATE", input.Caption, before, input);
        transaction.Commit();

        await Reload();

        return (true, before == null ? $"Page \"{input.Caption.Trim()}\" was created." : $"Page \"{input.Caption.Trim()}\" was saved.", pageId);
    }

    public async Task<(bool Ok, string Message)> DeletePage(Habbo actor, int pageId)
    {
        var before = await Page(pageId);

        if (before == null) return (false, "That page no longer exists.");

        using var connection = database.Connection();

        if (await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM catalog_pages WHERE parent_id = @pageId", new { pageId }) > 0) {
            return (false, "Move or delete the pages inside it first.");
        }

        connection.Open();
        using var transaction = connection.BeginTransaction(IsolationLevel.ReadCommitted);

        // The offers stay in catalog_offers, so purchase history and limited sales keep pointing at them.
        await connection.ExecuteAsync("""
            DELETE FROM catalog_page_offers WHERE page_id = @pageId;
            DELETE FROM catalog_page_images WHERE page_id = @pageId;
            DELETE FROM catalog_page_texts WHERE page_id = @pageId;
            DELETE FROM catalog_pages WHERE id = @pageId;
            """, new { pageId }, transaction);
        await Log(connection, transaction, actor, "delete_page", "PAGE", pageId, "DELETE", before.Caption, before, null);
        transaction.Commit();

        await Reload();

        return (true, $"Page \"{before.Caption}\" was deleted.");
    }

    public async Task<(bool Ok, string Message)> MovePage(Habbo actor, int pageId, int parentId, int index)
    {
        var before = await Page(pageId);

        if (before == null) return (false, "That page no longer exists.");
        if (parentId == pageId) return (false, "A page cannot sit inside itself.");

        using var connection = database.Connection();

        // A page cannot move under one of its own children.
        for (var current = parentId; current > 0;) {
            if (current == pageId) return (false, "A page cannot sit inside one of its own pages.");

            current = await connection.ExecuteScalarAsync<int?>("SELECT parent_id FROM catalog_pages WHERE id = @current", new { current }) ?? 0;
        }

        connection.Open();
        using var transaction = connection.BeginTransaction(IsolationLevel.ReadCommitted);

        var parent = parentId > 0 ? parentId : (int?)null;
        var siblings = (await connection.QueryAsync<int>("SELECT id FROM catalog_pages WHERE parent_id <=> @parent AND id <> @pageId ORDER BY position, id", new { parent, pageId }, transaction)).ToList();

        siblings.Insert(Math.Clamp(index, 0, siblings.Count), pageId);

        for (var position = 0; position < siblings.Count; position++) {
            await connection.ExecuteAsync("UPDATE catalog_pages SET position = @position, parent_id = @parent WHERE id = @id", new { position, parent, id = siblings[position] }, transaction);
        }

        await Log(connection, transaction, actor, "move_page", "PAGE", pageId, "UPDATE", before.Caption, before, new { parentId, index });
        transaction.Commit();

        await Reload();

        return (true, $"Page \"{before.Caption}\" was moved.");
    }

    public async Task<(bool Ok, string Message)> SetPageFlag(Habbo actor, int pageId, string column, bool value)
    {
        var before = await Page(pageId);

        if (before == null) return (false, "That page no longer exists.");

        using var connection = database.Connection();
        connection.Open();
        using var transaction = connection.BeginTransaction(IsolationLevel.ReadCommitted);

        // The column is one of two fixed names, never text from the client.
        await connection.ExecuteAsync(column == "visible" ? "UPDATE catalog_pages SET visible = @value WHERE id = @pageId" : "UPDATE catalog_pages SET enabled = @value WHERE id = @pageId", new { value, pageId }, transaction);
        await Log(connection, transaction, actor, $"set_page_{column}", "PAGE", pageId, "UPDATE", before.Caption, before, new { column, value });
        transaction.Commit();

        await Reload();

        return (true, $"Page \"{before.Caption}\" is now {(column == "visible" ? value ? "shown" : "hidden" : value ? "enabled" : "disabled")}.");
    }

    private static List<int> FurnitureIds(string itemIds) =>
        itemIds.Split([';', ',', ' '], StringSplitOptions.RemoveEmptyEntries).Select(part => int.TryParse(part, out var id) ? id : -1).ToList();

    public async Task<(bool Ok, string Message, int Id)> SaveOffer(Habbo actor, int offerId, CatalogOfferInput input)
    {
        var furniture = FurnitureIds(input.ItemIds);

        if (furniture.Count == 0 || furniture.Any(id => id <= 0)) return (false, "Enter one or more furni ids, separated by ;.", 0);
        if (string.IsNullOrWhiteSpace(input.Name)) return (false, "An offer needs a name.", 0);
        if (input.CostCredits < 0 || input.CostPoints < 0 || input.Amount is < 1 or > 1000) return (false, "Check the prices and the amount.", 0);
        if (await Page(input.PageId) == null) return (false, "Choose a page that exists.", 0);

        var before = offerId > 0 ? await Offer(offerId) : null;

        if (offerId > 0 && before == null) return (false, "That offer no longer exists.", 0);

        using var connection = database.Connection();

        var known = (await connection.QueryAsync<int>("SELECT id FROM furniture WHERE id IN @furniture", new { furniture })).ToHashSet();
        var missing = furniture.FirstOrDefault(id => !known.Contains(id));

        if (missing != 0) return (false, $"No furni has the id {missing}.", 0);

        connection.Open();
        using var transaction = connection.BeginTransaction(IsolationLevel.ReadCommitted);

        var values = new {
            offerId,
            name = input.Name.Trim(),
            credits = input.CostCredits,
            points = input.CostPoints,
            pointsType = Math.Max(0, input.PointsType),
            clubLevel = Math.Clamp(input.ClubOnly, 0, 2),
            bulk = input.HaveOffer
        };

        if (offerId > 0) {
            await connection.ExecuteAsync("""
                UPDATE catalog_offers SET localization_key = @name, cost_credits = @credits, cost_points = @points, points_type = @pointsType,
                    club_level = @clubLevel, bulk_purchase = @bulk WHERE id = @offerId
                """, values, transaction);
        } else {
            offerId = await connection.ExecuteScalarAsync<int>("""
                INSERT INTO catalog_offers (localization_key, cost_credits, cost_points, points_type, club_level, bulk_purchase, enabled)
                VALUES (@name, @credits, @points, @pointsType, @clubLevel, @bulk, 1);
                SELECT LAST_INSERT_ID();
                """, values, transaction);
        }

        await connection.ExecuteAsync("DELETE FROM catalog_offer_products WHERE offer_id = @offerId", new { offerId }, transaction);

        for (var position = 0; position < furniture.Count; position++) {
            await connection.ExecuteAsync("""
                INSERT INTO catalog_offer_products (offer_id, position, product_type, furniture_id, amount, extra_param)
                VALUES (@offerId, @position, 'furni', @furnitureId, @amount, @extra)
                """, new { offerId, position, furnitureId = furniture[position], amount = input.Amount, extra = input.ExtraData ?? "" }, transaction);
        }

        await connection.ExecuteAsync("""
            DELETE FROM catalog_page_offers WHERE offer_id = @offerId;
            INSERT INTO catalog_page_offers (page_id, offer_id, position) VALUES (@pageId, @offerId, @position);
            """, new { offerId, pageId = input.PageId, position = input.Position }, transaction);

        if (input.LimitedStack > 0) {
            // A stack can grow but never drop below what has already sold.
            await connection.ExecuteAsync("""
                INSERT INTO catalog_offer_limited (offer_id, stack, sold) VALUES (@offerId, @stack, 0)
                ON DUPLICATE KEY UPDATE stack = GREATEST(@stack, sold)
                """, new { offerId, stack = input.LimitedStack }, transaction);
        } else if (before is { LimitedSold: 0 }) {
            await connection.ExecuteAsync("DELETE FROM catalog_offer_limited WHERE offer_id = @offerId", new { offerId }, transaction);
        }

        await Log(connection, transaction, actor, before == null ? "create_offer" : "save_offer", "OFFER", offerId, before == null ? "INSERT" : "UPDATE", input.Name, before, input);
        transaction.Commit();

        await Reload();

        return (true, before == null ? $"Offer \"{input.Name.Trim()}\" was created." : $"Offer \"{input.Name.Trim()}\" was saved.", offerId);
    }

    public async Task<(bool Ok, string Message)> DeleteOffer(Habbo actor, int offerId)
    {
        var before = await Offer(offerId);

        if (before == null) return (false, "That offer no longer exists.");

        using var connection = database.Connection();
        connection.Open();
        using var transaction = connection.BeginTransaction(IsolationLevel.ReadCommitted);

        // The offer leaves its page and stops selling; the row stays for purchase history.
        await connection.ExecuteAsync("DELETE FROM catalog_page_offers WHERE offer_id = @offerId; UPDATE catalog_offers SET enabled = 0 WHERE id = @offerId", new { offerId }, transaction);
        await Log(connection, transaction, actor, "delete_offer", "OFFER", offerId, "DELETE", before.Name, before, null);
        transaction.Commit();

        await Reload();

        return (true, $"Offer \"{before.Name}\" was removed.");
    }

    public async Task<(bool Ok, string Message)> ReorderOffers(Habbo actor, IReadOnlyList<(int OfferId, int Position)> orders)
    {
        if (orders.Count == 0) return (false, "Nothing to reorder.");

        using var connection = database.Connection();
        connection.Open();
        using var transaction = connection.BeginTransaction(IsolationLevel.ReadCommitted);

        foreach (var (offerId, position) in orders) {
            await connection.ExecuteAsync("UPDATE catalog_page_offers SET position = @position WHERE offer_id = @offerId", new { offerId, position }, transaction);
        }

        await Log(connection, transaction, actor, "reorder_offers", "OFFER", orders[0].OfferId, "UPDATE", $"{orders.Count} offers", null, orders.Select(order => new { order.OfferId, order.Position }));
        transaction.Commit();

        await Reload();

        return (true, "The offers were reordered.");
    }

    private async Task Reload()
    {
        Interlocked.Increment(ref _revision);
        await catalog.Init();
        clients.SendPacket(new CatalogUpdatedComposer());
    }

    private static Task Log(IDbConnection connection, IDbTransaction transaction, Habbo actor, string action, string entityType, int entityId, string operation, string summary, object? before, object? after) =>
        connection.ExecuteAsync("""
            INSERT INTO catalog_admin_log (user_id, username, action, entity_type, catalog_type, entity_id, operation, summary, before_json, after_json)
            VALUES (@userId, @username, @action, @entityType, 'NORMAL', @entityId, @operation, @summary, @before, @after)
            """, new {
                userId = actor.Id,
                username = actor.Username,
                action,
                entityType,
                entityId,
                operation,
                summary = summary.Length > 255 ? summary[..255] : summary,
                before = before == null ? null : JsonSerializer.Serialize(before),
                after = after == null ? null : JsonSerializer.Serialize(after)
            }, transaction);

    public async Task<List<(int Id, int ActorId, string ActorName, string Action, string EntityType, int EntityId, string Operation, string Summary, string CreatedAt)>> History(int offset, int limit)
    {
        using var connection = database.Connection();

        return (await connection.QueryAsync<(int, int, string, string, string, int, string, string, string)>("""
            SELECT id, user_id, username, action, entity_type, entity_id, operation, summary, DATE_FORMAT(created_at, '%Y-%m-%dT%H:%i:%sZ')
            FROM catalog_admin_log ORDER BY id DESC LIMIT @offset, @limit
            """, new { offset = Math.Max(0, offset), limit = Math.Clamp(limit, 1, 100) })).ToList();
    }

    public async Task<int> HistoryCount()
    {
        using var connection = database.Connection();

        return await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM catalog_admin_log");
    }

    /// <summary>The page tree as the editor reads it: gzip-compressed JSON in base64, split into string-sized chunks.</summary>
    public async Task<List<string>> PageSnapshot()
    {
        var pages = (await Pages()).Select(page => new {
            catalogType = ClientType(page.CatalogMode),
            pageId = page.Id,
            parentId = page.ParentId ?? -1,
            captionSave = page.Link ?? "",
            caption = page.Caption,
            pageLayout = page.Layout,
            iconColor = 1,
            iconImage = page.Icon,
            minRank = page.RequiredPermission == null ? 1 : 7,
            orderNum = page.Position,
            visible = page.Visible,
            enabled = page.Enabled,
            clubOnly = page.RequiredClubLevel > 0,
            catalogMode = page.CatalogMode,
            vipOnly = page.RequiredClubLevel >= 2,
            pageHeadline = page.Headline,
            pageTeaser = page.Teaser,
            pageSpecial = page.Special,
            pageText1 = page.Text1,
            pageText2 = page.Text2,
            pageTextDetails = page.TextDetails,
            pageTextTeaser = page.TextTeaser,
            roomId = 0,
            includes = ""
        });

        using var output = new MemoryStream();

        await using (var gzip = new GZipStream(output, CompressionLevel.Optimal, true)) {
            await JsonSerializer.SerializeAsync(gzip, pages);
        }

        var encoded = Convert.ToBase64String(output.ToArray());
        const int chunk = 30000;

        return Enumerable.Range(0, (encoded.Length + chunk - 1) / chunk).Select(index => encoded.Substring(index * chunk, Math.Min(chunk, encoded.Length - index * chunk))).ToList();
    }

    public static string ClientTypeOf(CatalogAdminPage page) => ClientType(page.CatalogMode);
}

// ---------------------------------------------------------------- packets

public sealed class CatalogAdminResultComposer(bool success, string message) : IServerPacket
{
    public uint MessageId => Outgoing.CatalogAdminResult;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteBoolean(success);
        packet.WriteString(message);
    }
}

public sealed class CatalogAdminPageDetailsComposer(CatalogAdminPage page) : IServerPacket
{
    public uint MessageId => Outgoing.CatalogAdminPageDetails;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(page.Id);
        packet.WriteString(page.Caption);
        packet.WriteString(page.Link ?? "");
        packet.WriteInteger(page.ParentId ?? -1);
        packet.WriteString(page.CatalogMode);
        packet.WriteString(page.Layout);
        packet.WriteInteger(1);
        packet.WriteInteger(page.Icon);
        packet.WriteInteger(page.RequiredPermission == null ? 1 : 7);
        packet.WriteInteger(page.Position);
        packet.WriteBoolean(page.Visible);
        packet.WriteBoolean(page.Enabled);
        packet.WriteBoolean(page.RequiredClubLevel > 0);
        packet.WriteBoolean(page.RequiredClubLevel >= 2);
        packet.WriteString(page.Headline);
        packet.WriteString(page.Teaser);
        packet.WriteString(page.Special);
        packet.WriteString(page.Text1);
        packet.WriteString(page.Text2);
        packet.WriteString(page.TextDetails);
        packet.WriteString(page.TextTeaser);
        packet.WriteInteger(0);
        packet.WriteString("");
    }
}

public sealed class CatalogAdminOfferDetailsComposer(CatalogAdminOffer offer, string catalogMode) : IServerPacket
{
    public uint MessageId => Outgoing.CatalogAdminOfferDetails;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(offer.Id);
        packet.WriteInteger(offer.PageId);
        packet.WriteString(offer.ItemIds);
        packet.WriteString(offer.Name);
        packet.WriteInteger(offer.CostCredits);
        packet.WriteInteger(offer.CostPoints);
        packet.WriteInteger(offer.PointsType);
        packet.WriteInteger(offer.Amount);
        packet.WriteBoolean(offer.ClubLevel > 0);
        packet.WriteString(offer.ExtraParam);
        packet.WriteBoolean(offer.BulkPurchase);
        packet.WriteInteger(offer.Id);
        packet.WriteInteger(offer.LimitedStack);
        packet.WriteInteger(offer.LimitedSold);
        packet.WriteInteger(offer.Position);
        packet.WriteInteger(0);
        packet.WriteString(catalogMode);
    }
}

public sealed class CatalogStudioSessionComposer(int revision, int pendingCount, IReadOnlyList<string> pageChunks) : IServerPacket
{
    public uint MessageId => Outgoing.CatalogStudioSession;

    public void Compose(IOutgoingPacket packet)
    {
        var now = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");

        packet.WriteInteger(CatalogAdminService.LiveVersion);
        packet.WriteInteger(CatalogAdminService.LiveVersion);
        packet.WriteInteger(revision);
        packet.WriteString(now);
        packet.WriteString(now);
        packet.WriteInteger(pendingCount);
        packet.WriteInteger(0);
        packet.WriteBoolean(true);
        packet.WriteInteger(0);
        packet.WriteInteger(0);
        packet.WriteString("GZIP_BASE64_JSON");
        packet.WriteInteger(pageChunks.Count);

        foreach (var chunk in pageChunks) packet.WriteString(chunk);
    }
}

public sealed class CatalogStudioHistoryComposer(int revision, int total, IReadOnlyList<(int Id, int ActorId, string ActorName, string Action, string EntityType, int EntityId, string Operation, string Summary, string CreatedAt)> rows) : IServerPacket
{
    public uint MessageId => Outgoing.CatalogStudioHistory;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(CatalogAdminService.LiveVersion);
        packet.WriteInteger(revision);
        packet.WriteInteger(total);
        packet.WriteInteger(rows.Count);

        foreach (var row in rows) {
            packet.WriteInteger(row.Id);
            packet.WriteInteger(revision);
            packet.WriteInteger(row.ActorId);
            packet.WriteString(row.ActorName);
            packet.WriteString(string.IsNullOrEmpty(row.Summary) ? row.Action : row.Summary);
            packet.WriteString("editor");
            packet.WriteString(row.CreatedAt);
            packet.WriteInteger(1);
            packet.WriteString(row.EntityType);
            packet.WriteInteger(row.EntityId);
            packet.WriteString(row.Operation);
        }
    }
}

public sealed class CatalogStudioOperationComposer(string operationId, bool success, string code, string message, int revision) : IServerPacket
{
    public uint MessageId => Outgoing.CatalogStudioUndo;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteString(operationId);
        packet.WriteBoolean(success);
        packet.WriteString(code);
        packet.WriteString(message);
        packet.WriteInteger(revision);
        packet.WriteInteger(0);
    }
}

public sealed class CatalogStudioValidationComposer(string operationId, int revision) : IServerPacket
{
    public uint MessageId => Outgoing.CatalogStudioValidation;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteString(operationId);
        packet.WriteBoolean(true);
        packet.WriteString("ok");
        packet.WriteString("Every change is already live.");
        packet.WriteInteger(revision);
        packet.WriteBoolean(true);
        packet.WriteInteger(0);
    }
}

public sealed class CatalogStudioDocumentResultComposer(string operationId, int revision, string message) : IServerPacket
{
    public uint MessageId => Outgoing.CatalogStudioDocumentResult;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteString(operationId);
        packet.WriteBoolean(false);
        packet.WriteString("unsupported");
        packet.WriteString(message);
        packet.WriteInteger(revision);
        packet.WriteString("SQL");
        packet.WriteString("");
        packet.WriteString("");
        packet.WriteInteger(0);
    }
}

internal static class CatalogAdminGate
{
    public static Habbo? Editor(GameClient session) =>
        session.GetHabbo() is { } habbo && habbo.Access.Can(PermissionKeys.CommandUpdateCatalog) ? habbo : null;

}

[PacketId(Incoming.CatalogStudioOpenSession)]
public sealed class CatalogStudioOpenSessionEvent(CatalogAdminService admin) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        if (CatalogAdminGate.Editor(session) == null) return;

        session.Send(new CatalogStudioSessionComposer(admin.Revision, 0, await admin.PageSnapshot()));
    }
}

[PacketId(Incoming.CatalogStudioHistory)]
public sealed class CatalogStudioHistoryEvent(CatalogAdminService admin) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        packet.ReadInt();
        var offset = packet.ReadInt();
        var limit = packet.ReadInt();

        if (CatalogAdminGate.Editor(session) == null) return;

        session.Send(new CatalogStudioHistoryComposer(admin.Revision, await admin.HistoryCount(), await admin.History(offset, limit)));
    }
}

[PacketId(Incoming.CatalogStudioUndo)]
public sealed class CatalogStudioUndoEvent(CatalogAdminService admin) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var operationId = packet.ReadString();

        if (CatalogAdminGate.Editor(session) == null) return Task.CompletedTask;

        session.Send(new CatalogStudioOperationComposer(operationId, false, "unsupported", "Changes go live at once, so there is nothing to undo. Edit the page or offer back instead.", admin.Revision));

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.CatalogStudioValidate)]
public sealed class CatalogStudioValidateEvent(CatalogAdminService admin) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var operationId = packet.ReadString();

        if (CatalogAdminGate.Editor(session) != null) session.Send(new CatalogStudioValidationComposer(operationId, admin.Revision));

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.CatalogStudioExport)]
public sealed class CatalogStudioExportEvent(CatalogAdminService admin) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var operationId = packet.ReadString();

        if (CatalogAdminGate.Editor(session) != null) session.Send(new CatalogStudioDocumentResultComposer(operationId, admin.Revision, "Export is not available on this hotel."));

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.CatalogStudioDocumentDryRun)]
public sealed class CatalogStudioDocumentDryRunEvent(CatalogAdminService admin) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var operationId = packet.ReadString();

        if (CatalogAdminGate.Editor(session) != null) session.Send(new CatalogStudioDocumentResultComposer(operationId, admin.Revision, "Importing is not available on this hotel."));

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.CatalogStudioDocumentApply)]
public sealed class CatalogStudioDocumentApplyEvent(CatalogAdminService admin) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var operationId = packet.ReadString();

        if (CatalogAdminGate.Editor(session) != null) session.Send(new CatalogStudioDocumentResultComposer(operationId, admin.Revision, "Importing is not available on this hotel."));

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.CatalogAdminLoadPage)]
public sealed class CatalogAdminLoadPageEvent(CatalogAdminService admin) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var pageId = packet.ReadInt();

        if (CatalogAdminGate.Editor(session) == null) return;

        if (await admin.Page(pageId) is { } page) session.Send(new CatalogAdminPageDetailsComposer(page));
        else session.Send(new CatalogAdminResultComposer(false, "That page no longer exists."));
    }
}

[PacketId(Incoming.CatalogAdminLoadOffer)]
public sealed class CatalogAdminLoadOfferEvent(CatalogAdminService admin) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var offerId = packet.ReadInt();
        var mode = packet.ReadString();

        if (CatalogAdminGate.Editor(session) == null) return;

        if (await admin.Offer(offerId) is { } offer) session.Send(new CatalogAdminOfferDetailsComposer(offer, string.IsNullOrEmpty(mode) ? "NORMAL" : mode));
        else session.Send(new CatalogAdminResultComposer(false, "That offer no longer exists."));
    }
}

[PacketId(Incoming.CatalogAdminSavePage)]
public sealed class CatalogAdminSavePageEvent(CatalogAdminService admin) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var pageId = packet.ReadInt();
        var caption = packet.ReadString();
        var link = packet.ReadString();
        var layout = packet.ReadString();
        var icon = packet.ReadInt();
        var minRank = packet.ReadInt();
        var visible = packet.ReadBool();
        var enabled = packet.ReadBool();
        var position = packet.ReadInt();
        var parentId = packet.ReadInt();
        var headline = packet.ReadString();
        var teaser = packet.ReadString();
        var textDetails = packet.ReadString();
        var catalogType = packet.ReadString();
        var catalogMode = packet.ReadString();
        var text1 = packet.ReadString();
        packet.ReadInt();
        var clubOnly = packet.ReadBool();
        var vipOnly = packet.ReadBool();
        var special = packet.ReadString();
        var text2 = packet.ReadString();
        var textTeaser = packet.ReadString();

        if (CatalogAdminGate.Editor(session) is not { } habbo) return;

        var input = new CatalogPageInput(caption, link, layout, icon, minRank, visible, enabled, position, parentId,
            string.IsNullOrEmpty(catalogType) ? catalogMode : catalogType, clubOnly, vipOnly, headline, teaser, special, text1, text2, textDetails, textTeaser);
        var (ok, message, _) = await admin.SavePage(habbo, pageId, input);

        session.Send(new CatalogAdminResultComposer(ok, message));
    }
}

[PacketId(Incoming.CatalogAdminCreatePage)]
public sealed class CatalogAdminCreatePageEvent(CatalogAdminService admin) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var caption = packet.ReadString();
        var link = packet.ReadString();
        var layout = packet.ReadString();
        var icon = packet.ReadInt();
        var minRank = packet.ReadInt();
        var visible = packet.ReadBool();
        var enabled = packet.ReadBool();
        var position = packet.ReadInt();
        var parentId = packet.ReadInt();
        var catalogType = packet.ReadString();
        var catalogMode = packet.ReadString();
        packet.ReadInt();
        var clubOnly = packet.ReadBool();
        var vipOnly = packet.ReadBool();
        var headline = packet.ReadString();
        var teaser = packet.ReadString();
        var special = packet.ReadString();
        var text1 = packet.ReadString();
        var text2 = packet.ReadString();
        var textDetails = packet.ReadString();
        var textTeaser = packet.ReadString();

        if (CatalogAdminGate.Editor(session) is not { } habbo) return;

        var input = new CatalogPageInput(caption, link, layout, icon, minRank, visible, enabled, position, parentId,
            string.IsNullOrEmpty(catalogType) ? catalogMode : catalogType, clubOnly, vipOnly, headline, teaser, special, text1, text2, textDetails, textTeaser);
        var (ok, message, _) = await admin.SavePage(habbo, 0, input);

        session.Send(new CatalogAdminResultComposer(ok, message));
    }
}

[PacketId(Incoming.CatalogAdminDeletePage)]
public sealed class CatalogAdminDeletePageEvent(CatalogAdminService admin) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var pageId = packet.ReadInt();

        if (CatalogAdminGate.Editor(session) is not { } habbo) return;

        var (ok, message) = await admin.DeletePage(habbo, pageId);

        session.Send(new CatalogAdminResultComposer(ok, message));
    }
}

[PacketId(Incoming.CatalogAdminMovePage)]
public sealed class CatalogAdminMovePageEvent(CatalogAdminService admin) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var pageId = packet.ReadInt();
        var parentId = packet.ReadInt();
        var index = packet.ReadInt();

        if (CatalogAdminGate.Editor(session) is not { } habbo) return;

        var (ok, message) = await admin.MovePage(habbo, pageId, parentId, index);

        session.Send(new CatalogAdminResultComposer(ok, message));
    }
}

[PacketId(Incoming.CatalogAdminSetPageEnabled)]
public sealed class CatalogAdminSetPageEnabledEvent(CatalogAdminService admin) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var pageId = packet.ReadInt();
        var enabled = packet.ReadBool();

        if (CatalogAdminGate.Editor(session) is not { } habbo) return;

        var (ok, message) = await admin.SetPageFlag(habbo, pageId, "enabled", enabled);

        session.Send(new CatalogAdminResultComposer(ok, message));
    }
}

[PacketId(Incoming.CatalogAdminSetPageVisible)]
public sealed class CatalogAdminSetPageVisibleEvent(CatalogAdminService admin) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var pageId = packet.ReadInt();
        var visible = packet.ReadBool();

        if (CatalogAdminGate.Editor(session) is not { } habbo) return;

        var (ok, message) = await admin.SetPageFlag(habbo, pageId, "visible", visible);

        session.Send(new CatalogAdminResultComposer(ok, message));
    }
}

internal static class CatalogOfferReader
{
    public static CatalogOfferInput Read(IIncomingPacket packet)
    {
        var pageId = packet.ReadInt();
        var itemIds = packet.ReadString();
        var name = packet.ReadString();
        var costCredits = packet.ReadInt();
        var costPoints = packet.ReadInt();
        var pointsType = packet.ReadInt();
        var amount = packet.ReadInt();
        var clubOnly = packet.ReadInt();
        var extraData = packet.ReadString();
        var haveOffer = packet.ReadBool();
        packet.ReadInt();
        var limitedStack = packet.ReadInt();
        var position = packet.ReadInt();

        return new CatalogOfferInput(pageId, itemIds, name, costCredits, costPoints, pointsType, amount, clubOnly, extraData, haveOffer, limitedStack, position);
    }
}

[PacketId(Incoming.CatalogAdminSaveOffer)]
public sealed class CatalogAdminSaveOfferEvent(CatalogAdminService admin) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var offerId = packet.ReadInt();
        var input = CatalogOfferReader.Read(packet);

        if (CatalogAdminGate.Editor(session) is not { } habbo) return;

        var (ok, message, _) = await admin.SaveOffer(habbo, offerId, input);

        session.Send(new CatalogAdminResultComposer(ok, message));
    }
}

[PacketId(Incoming.CatalogAdminCreateOffer)]
public sealed class CatalogAdminCreateOfferEvent(CatalogAdminService admin) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var input = CatalogOfferReader.Read(packet);

        if (CatalogAdminGate.Editor(session) is not { } habbo) return;

        var (ok, message, _) = await admin.SaveOffer(habbo, 0, input);

        session.Send(new CatalogAdminResultComposer(ok, message));
    }
}

[PacketId(Incoming.CatalogAdminDeleteOffer)]
public sealed class CatalogAdminDeleteOfferEvent(CatalogAdminService admin) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var offerId = packet.ReadInt();

        if (CatalogAdminGate.Editor(session) is not { } habbo) return;

        var (ok, message) = await admin.DeleteOffer(habbo, offerId);

        session.Send(new CatalogAdminResultComposer(ok, message));
    }
}

[PacketId(Incoming.CatalogAdminReorderOffers)]
public sealed class CatalogAdminReorderOffersEvent(CatalogAdminService admin) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var count = Math.Clamp(packet.ReadInt(), 0, 500);
        var orders = new List<(int, int)>(count);

        for (var i = 0; i < count; i++) orders.Add((packet.ReadInt(), packet.ReadInt()));

        if (CatalogAdminGate.Editor(session) is not { } habbo) return;

        var (ok, message) = await admin.ReorderOffers(habbo, orders);

        session.Send(new CatalogAdminResultComposer(ok, message));
    }
}
