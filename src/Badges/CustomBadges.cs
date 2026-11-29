using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Dapper;
using OlympusPlus.Database;
using OlympusPlus.Protocol;
using OlympusPlus.Shared;
using Plus.Communication.Attributes;
using Plus.Communication.Packets;
using Plus.Core.Settings;
using Plus.Database;
using Plus.HabboHotel.GameClients;
using Plus.HabboHotel.Rooms.Chat.Filter;
using Plus.HabboHotel.Users;
using Plus.HabboHotel.Users.Grants;

namespace OlympusPlus.Badges;

public sealed class CustomBadgeTable : IOlympusTable
{
    public string Name => "olympus_custom_badges";

    public string CreateStatement => """
        CREATE TABLE IF NOT EXISTS `olympus_custom_badges` (
            `id` INT NOT NULL AUTO_INCREMENT,
            `user_id` INT NOT NULL,
            `badge_code` VARCHAR(32) NOT NULL DEFAULT '',
            `name` VARCHAR(64) NOT NULL DEFAULT '',
            `description` VARCHAR(128) NOT NULL DEFAULT '',
            `created_at` INT NOT NULL,
            `edited_at` INT NOT NULL,
            PRIMARY KEY (`id`),
            UNIQUE KEY `code` (`badge_code`),
            KEY `owner` (`user_id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci
        """;
}

public sealed record CustomBadge
{
    public int Id { get; init; }
    public int UserId { get; init; }
    public string BadgeCode { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public int CreatedAt { get; init; }
    public int EditedAt { get; init; }
}

/// <summary>
/// Badges players draw themselves. The image is written into the badge folder the client loads every badge from, so a
/// custom badge shows like any other; its name and description reach every client as texts.
/// </summary>
public sealed class CustomBadgeService(IDatabase database, ISettingsManager settings, IWordFilterManager filter, IUserGrantService grants,
    IUserMaintenanceService currencies, Plus.HabboHotel.Badges.IBadgeManager badges, TimeProvider time)
{
    public const int Width = 40;
    public const int Height = 40;
    public const int NameLength = 64;
    public const int DescriptionLength = 128;

    public int Max => Setting("olympus.custombadges.max", 5, 0, 100);
    public int MaxBytes => Setting("olympus.custombadges.max_bytes", 20_000, 1_000, 200_000);
    public int Price => Setting("olympus.custombadges.price", 0, 0, 1_000_000);

    /// <summary>-1 is credits, any other number a currency type.</summary>
    public int CurrencyType => Setting("olympus.custombadges.currency", -1, -1, 1000);

    /// <summary>The folder badge.asset.url points to, on the machine that serves it.</summary>
    public string? Directory => settings.GetOptionalValue("olympus.custombadges.directory") is { Length: > 0 } directory && System.IO.Directory.Exists(directory) ? directory : null;

    public int Now => (int)time.GetUtcNow().ToUnixTimeSeconds();

    public IReadOnlyList<CustomBadge> Of(int userId)
    {
        using var connection = database.Connection();

        return connection.Query<CustomBadge>(Select + " WHERE user_id = @userId ORDER BY id", new { userId }).ToList();
    }

    public IReadOnlyList<CustomBadge> All()
    {
        using var connection = database.Connection();

        return connection.Query<CustomBadge>(Select + " ORDER BY id").ToList();
    }

    private const string Select =
        "SELECT id AS Id, user_id AS UserId, badge_code AS BadgeCode, name AS Name, description AS Description, created_at AS CreatedAt, edited_at AS EditedAt FROM olympus_custom_badges";

    public async Task<(string Error, CustomBadge? Badge)> Save(Habbo habbo, string badgeCode, string name, string description, byte[] png)
    {
        name = filter.CheckMessage(name.Trim());
        description = filter.CheckMessage(description.Trim());

        if (Directory is not { } folder) return ("not_configured", null);
        if (name.Length is 0 or > NameLength) return ("invalid_name", null);
        if (description.Length > DescriptionLength) return ("invalid_description", null);
        if (png.Length > MaxBytes) return ("too_large", null);
        if (!UserContent.IsPng(png) || png.Length < 24 || BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)) != Width ||
            BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)) != Height) {
            return ("invalid_image", null);
        }

        using var connection = database.Connection();
        CustomBadge? badge;

        if (badgeCode.Length > 0) {
            badge = connection.QueryFirstOrDefault<CustomBadge>(Select + " WHERE badge_code = @badgeCode AND user_id = @userId", new { badgeCode, userId = habbo.Id });

            if (badge == null) return ("not_found", null);

            connection.Execute("UPDATE olympus_custom_badges SET name = @name, description = @description, edited_at = @now WHERE id = @Id",
                new { name, description, now = Now, badge.Id });
        }
        else {
            if (Of(habbo.Id).Count >= Max) return ("limit_reached", null);

            if (Price > 0) {
                var currency = CurrencyType < 0 ? "credits" : Rewards.CurrencyName(CurrencyType);

                if (currency == null) return ("not_configured", null);
                if (!(await currencies.TakeCurrency(habbo.Id, currency, Price)).Succeeded) return ("not_enough_credits", null);
            }

            var id = connection.ExecuteScalar<int>(
                "INSERT INTO olympus_custom_badges (user_id, name, description, created_at, edited_at) VALUES (@userId, @name, @description, @now, @now); SELECT LAST_INSERT_ID();",
                new { userId = habbo.Id, name, description, now = Now });
            badgeCode = Code(habbo.Id, id);
            connection.Execute("UPDATE olympus_custom_badges SET badge_code = @badgeCode WHERE id = @id", new { badgeCode, id });

            // The emulator only hands out badges it has a definition for.
            connection.Execute("INSERT IGNORE INTO badge_definitions (code, required_right) VALUES (@badgeCode, '')", new { badgeCode });
        }

        // Browsers read the image itself, so the PNG works under the .gif name every badge uses.
        await File.WriteAllBytesAsync(Path.Combine(folder, badgeCode + ".gif"), png);

        if (habbo.Inventory?.Badges.HasBadge(badgeCode) != true) {
            await grants.GiveBadge(habbo.Id, badgeCode);
        }

        badge = connection.QueryFirstOrDefault<CustomBadge>(Select + " WHERE badge_code = @badgeCode", new { badgeCode });

        return ("", badge);
    }

    public async Task<(string Error, CustomBadge? Badge)> Delete(Habbo habbo, string badgeCode)
    {
        using var connection = database.Connection();
        var badge = connection.QueryFirstOrDefault<CustomBadge>(Select + " WHERE badge_code = @badgeCode AND user_id = @userId", new { badgeCode, userId = habbo.Id });

        if (badge == null) return ("not_found", null);

        if (habbo.Inventory?.Badges.HasBadge(badgeCode) == true) await badges.RemoveBadge(habbo, badgeCode);
        else await grants.TakeBadge(habbo.Id, badgeCode);
        connection.Execute("DELETE FROM olympus_custom_badges WHERE id = @Id", new { badge.Id });
        connection.Execute("DELETE FROM badge_definitions WHERE code = @badgeCode", new { badgeCode });

        if (Directory is { } folder) {
            try { File.Delete(Path.Combine(folder, badgeCode + ".gif")); }
            catch (IOException) { }
        }

        return ("", badge);
    }

    /// <summary>The client knows a custom badge by its code: CUST, five letters or digits for the owner, a dash and the badge's number.</summary>
    public static string Code(int userId, int id)
    {
        const string digits = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        var owner = "";

        for (var value = (uint)userId; owner.Length < 5; value /= 36) owner = digits[(int)(value % 36)] + owner;

        return $"CUST{owner}-{id}";
    }

    private int Setting(string key, int fallback, int min, int max) =>
        int.TryParse(settings.GetOptionalValue(key), out var value) ? Math.Clamp(value, min, max) : fallback;
}

internal static class CustomBadgeWriter
{
    public static void Badge(IOutgoingPacket packet, CustomBadge? badge)
    {
        packet.WriteString(badge?.BadgeCode ?? "");
        packet.WriteString(badge?.Name ?? "");
        packet.WriteString(badge?.Description ?? "");
        packet.WriteInteger(badge?.CreatedAt ?? 0);
        packet.WriteInteger(badge?.EditedAt ?? 0);
    }

    public static string Message(string error) => error switch
    {
        "not_configured" => "Custom badges are not set up on this hotel yet.",
        "invalid_name" => "Give your badge a name.",
        "invalid_description" => "The description is too long.",
        "invalid_image" => "The badge must be a 40x40 PNG image.",
        "too_large" => "The image is too large.",
        "limit_reached" => "You have reached the maximum number of custom badges.",
        "not_enough_credits" => "You don't have enough to pay for this badge.",
        "not_found" => "That badge doesn't exist.",
        "too_fast" => "Wait a moment before saving again.",
        _ => ""
    };
}

public sealed class CustomBadgesComposer(CustomBadgeService service, IReadOnlyList<CustomBadge> badges) : IServerPacket
{
    public uint MessageId => Outgoing.CustomBadges;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(service.Max);
        packet.WriteInteger(service.MaxBytes);
        packet.WriteInteger(service.Price);
        packet.WriteInteger(service.CurrencyType);
        packet.WriteInteger(badges.Count);

        foreach (var badge in badges) CustomBadgeWriter.Badge(packet, badge);
    }
}

public sealed class CustomBadgeResultComposer(int action, string error, CustomBadge? badge) : IServerPacket
{
    public const int Save = 0;
    public const int Delete = 1;

    public uint MessageId => Outgoing.CustomBadgeResult;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(action);
        packet.WriteBoolean(error.Length == 0);
        packet.WriteString(error);
        packet.WriteString(CustomBadgeWriter.Message(error));
        CustomBadgeWriter.Badge(packet, badge);
    }
}

public sealed class CustomBadgeTextsComposer(IReadOnlyList<CustomBadge> badges) : IServerPacket
{
    public uint MessageId => Outgoing.CustomBadgeTexts;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(badges.Count);

        foreach (var badge in badges) {
            packet.WriteString(badge.BadgeCode);
            packet.WriteString(badge.Name);
            packet.WriteString(badge.Description);
        }
    }
}

[PacketId(Incoming.CustomBadgesRequest)]
public sealed class CustomBadgesRequestEvent(CustomBadgeService service) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        if (session.GetHabbo() is { } habbo) session.Send(new CustomBadgesComposer(service, service.Of(habbo.Id)));

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.CustomBadgeTextsRequest)]
public sealed class CustomBadgeTextsRequestEvent(CustomBadgeService service) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        session.Send(new CustomBadgeTextsComposer(service.All()));

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.CustomBadgeSave)]
public sealed class CustomBadgeSaveEvent(CustomBadgeService service, IGameClientManager clients) : IPacketEvent
{
    private static readonly ConcurrentDictionary<int, DateTimeOffset> LastSave = new();

    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var badgeCode = packet.ReadString().Trim();
        var name = packet.ReadString();
        var description = packet.ReadString();
        var length = packet.ReadInt();

        if (session.GetHabbo() is not { } habbo) return;

        if (length <= 0 || length > service.MaxBytes) {
            session.Send(new CustomBadgeResultComposer(CustomBadgeResultComposer.Save, "too_large", null));

            return;
        }

        var png = new byte[length];
        packet.ReadBytes(png);

        if (LastSave.TryGetValue(habbo.Id, out var last) && DateTimeOffset.UtcNow - last < TimeSpan.FromSeconds(3)) {
            session.Send(new CustomBadgeResultComposer(CustomBadgeResultComposer.Save, "too_fast", null));

            return;
        }

        LastSave[habbo.Id] = DateTimeOffset.UtcNow;

        var (error, badge) = await service.Save(habbo, badgeCode, name, description, png);

        session.Send(new CustomBadgeResultComposer(CustomBadgeResultComposer.Save, error, badge));

        if (badge != null) {
            // Every client learns the badge's name and description.
            var texts = new CustomBadgeTextsComposer([badge]);

            foreach (var client in clients.GetClients.ToList()) client.Send(texts);
        }
    }
}

[PacketId(Incoming.CustomBadgeDelete)]
public sealed class CustomBadgeDeleteEvent(CustomBadgeService service) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var badgeCode = packet.ReadString().Trim();

        if (session.GetHabbo() is not { } habbo) return;

        var (error, badge) = await service.Delete(habbo, badgeCode);

        session.Send(new CustomBadgeResultComposer(CustomBadgeResultComposer.Delete, error, badge));
    }
}
