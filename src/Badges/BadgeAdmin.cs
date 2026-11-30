using System.Text.RegularExpressions;
using Dapper;
using OlympusPlus.Protocol;
using OlympusPlus.Shared;
using Plus.Communication.Attributes;
using Plus.Communication.Packets;
using Plus.Core.Settings;
using Plus.Database;
using Plus.HabboHotel.GameClients;
using Plus.HabboHotel.Permissions;

namespace OlympusPlus.Badges;

public sealed record BadgeAdminEntry(string Code, int Owners, string AutoRarity, string ManualRarity);

/// <summary>
/// Staff tools for badges: list every badge with how many players own it, pin a rarity for the badge leaderboard, and
/// upload a new badge image into the hotel's badge folder.
/// </summary>
public sealed partial class BadgeAdminService(IDatabase database, ISettingsManager settings, BadgeLeaderboard leaderboard)
{
    public const int PageSize = 40;
    public const int MaxCodeLength = 32;
    private const int MaxImageBytes = 200_000;

    [GeneratedRegex("^[A-Za-z0-9_]+$")]
    private static partial Regex CodePattern();

    /// <summary>The folder the client's badge images come from (album1584 on the hotel).</summary>
    public string? Directory => settings.GetOptionalValue("olympus.custombadges.directory") is { Length: > 0 } directory && System.IO.Directory.Exists(directory) ? directory : null;

    public async Task<(IReadOnlyList<BadgeAdminEntry> Entries, int Total, int Page, int Pages)> List(string query, string filter, int page)
    {
        query = query.Trim();

        using var connection = database.Connection();

        var codes = (await connection.QueryAsync<string>("SELECT code FROM badge_definitions")).ToHashSet(StringComparer.Ordinal);
        var manual = (await connection.QueryAsync<(string Code, string Rarity)>("SELECT badge_code, rarity FROM olympus_badge_rarity"))
            .ToDictionary(row => row.Code, row => row.Rarity, StringComparer.Ordinal);
        var owners = leaderboard.Snapshot().Stats.ToDictionary(stat => stat.Code, stat => stat.Owners, StringComparer.Ordinal);

        codes.UnionWith(owners.Keys);
        codes.UnionWith(manual.Keys);

        var rows = codes
            .Where(code => query.Length == 0 || code.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Select(code => {
                var count = owners.GetValueOrDefault(code);

                return new BadgeAdminEntry(code, count, leaderboard.RarityFor(count), manual.GetValueOrDefault(code) ?? "");
            })
            .Where(entry => filter switch {
                "manual" => entry.ManualRarity.Length > 0,
                "owned" => entry.Owners > 0,
                _ => true
            })
            .OrderByDescending(entry => entry.Owners).ThenBy(entry => entry.Code, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var pages = Math.Max(1, (rows.Count + PageSize - 1) / PageSize);

        page = Math.Clamp(page, 0, pages - 1);

        return (rows.Skip(page * PageSize).Take(PageSize).ToList(), rows.Count, page, pages);
    }

    public async Task<(string Error, string Rarity)> SetRarity(string code, string rarity)
    {
        code = code.Trim();
        rarity = rarity.Trim().ToLowerInvariant();

        if (!ValidCode(code)) return ("invalid_code", "");
        if (rarity.Length > 0 && !BadgeLeaderboard.Rarities.Contains(rarity)) return ("invalid_rarity", "");

        using var connection = database.Connection();

        if (rarity.Length == 0) {
            await connection.ExecuteAsync("DELETE FROM olympus_badge_rarity WHERE badge_code = @code", new { code });
        } else {
            await connection.ExecuteAsync("""
                INSERT INTO olympus_badge_rarity (badge_code, rarity) VALUES (@code, @rarity) ON DUPLICATE KEY UPDATE rarity = VALUES(rarity)
                """, new { code, rarity });
        }

        leaderboard.Invalidate();

        return ("", rarity);
    }

    public async Task<string> Upload(string code, byte[] image)
    {
        code = code.Trim();

        if (!ValidCode(code)) return "invalid_code";
        if (Directory is not { } folder) return "not_configured";
        if (image.Length > MaxImageBytes) return "too_large";
        if (!UserContent.IsPng(image) && !UserContent.IsGif(image)) return "invalid_image";

        using var connection = database.Connection();

        if (await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM badge_definitions WHERE code = @code", new { code }) > 0) return "code_taken";

        var path = Path.Combine(folder, code + ".gif");

        if (File.Exists(path)) return "code_taken";

        // The client asks for every badge as a .gif; it shows a PNG saved under that name all the same.
        await File.WriteAllBytesAsync(path, image);
        await connection.ExecuteAsync("INSERT INTO badge_definitions (code, required_right) VALUES (@code, '')", new { code });

        return "";
    }

    private static bool ValidCode(string code) => code.Length is > 0 and <= MaxCodeLength && CodePattern().IsMatch(code);
}

public sealed class BadgeAdminPageComposer(string query, string filter, int page, int pages, int total, bool uploadEnabled, IReadOnlyList<BadgeAdminEntry> entries) : IServerPacket
{
    public uint MessageId => Outgoing.BadgeAdminPage;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteString(query);
        packet.WriteString(filter);
        packet.WriteInteger(page);
        packet.WriteInteger(pages);
        packet.WriteInteger(total);
        packet.WriteBoolean(uploadEnabled);
        packet.WriteInteger(entries.Count);

        foreach (var entry in entries) {
            packet.WriteString(entry.Code);
            packet.WriteInteger(entry.Owners);
            packet.WriteString(entry.AutoRarity);
            packet.WriteString(entry.ManualRarity);
        }
    }
}

public sealed class BadgeAdminResultComposer(int action, string error, string badgeCode, string rarity) : IServerPacket
{
    public const int Rarity = 0;
    public const int Upload = 1;

    public uint MessageId => Outgoing.BadgeAdminResult;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(action);
        packet.WriteBoolean(error.Length == 0);
        packet.WriteString(error);
        packet.WriteString("");
        packet.WriteString(badgeCode);
        packet.WriteString(rarity);
    }
}

internal static class BadgeAdminGate
{
    public static bool Allowed(GameClient session) => session.GetHabbo() is { } habbo && habbo.Access.Can(PermissionKeys.CommandUpdateBadgeDefinitions);
}

[PacketId(Incoming.BadgeAdminRequest)]
public sealed class BadgeAdminRequestEvent(BadgeAdminService admin) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var query = packet.ReadString();
        var filter = packet.ReadString();
        var page = packet.ReadInt();

        if (!BadgeAdminGate.Allowed(session)) return;

        if (query.Length > 64) query = query[..64];

        var (entries, total, current, pages) = await admin.List(query, filter, page);

        session.Send(new BadgeAdminPageComposer(query, filter, current, pages, total, admin.Directory != null, entries));
    }
}

[PacketId(Incoming.BadgeAdminSetRarity)]
public sealed class BadgeAdminSetRarityEvent(BadgeAdminService admin) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var code = packet.ReadString();
        var rarity = packet.ReadString();

        if (!BadgeAdminGate.Allowed(session)) return;

        var (error, saved) = await admin.SetRarity(code, rarity);

        session.Send(new BadgeAdminResultComposer(BadgeAdminResultComposer.Rarity, error, code, saved));
    }
}

[PacketId(Incoming.BadgeAdminUpload)]
public sealed class BadgeAdminUploadEvent(BadgeAdminService admin) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var code = packet.ReadString();
        var length = packet.ReadInt();

        if (!BadgeAdminGate.Allowed(session)) return;

        if (length <= 0 || length > 200_000) {
            session.Send(new BadgeAdminResultComposer(BadgeAdminResultComposer.Upload, "too_large", code, ""));
            return;
        }

        var image = new byte[length];
        packet.ReadBytes(image);

        session.Send(new BadgeAdminResultComposer(BadgeAdminResultComposer.Upload, await admin.Upload(code, image), code, ""));
    }
}
