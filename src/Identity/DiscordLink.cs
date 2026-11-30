using System.Net.Http.Headers;
using System.Text.Json;
using Dapper;
using MySqlConnector;
using OlympusPlus.Database;
using OlympusPlus.Protocol;
using Plus.Communication.Attributes;
using Plus.Communication.Packets;
using Plus.Core.Settings;
using Plus.Database;
using Plus.HabboHotel.GameClients;

namespace OlympusPlus.Identity;

public sealed class DiscordLinkTable : IOlympusTable
{
    public string Name => "olympus_discord_links";

    public string CreateStatement => """
        CREATE TABLE IF NOT EXISTS `olympus_discord_links` (
            `user_id` INT NOT NULL,
            `discord_id` VARCHAR(32) NOT NULL,
            `username` VARCHAR(64) NOT NULL DEFAULT '',
            `avatar` VARCHAR(64) NOT NULL DEFAULT '',
            `linked_at` INT NOT NULL,
            PRIMARY KEY (`user_id`),
            UNIQUE KEY `discord_id` (`discord_id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4
        """;
}

public sealed record DiscordLinkRow
{
    public string DiscordId { get; init; } = "";
    public string Username { get; init; } = "";
    public string Avatar { get; init; } = "";
    public int LinkedAt { get; init; }
}

/// <summary>
/// Links a player to their Discord account. The client opens Discord's sign-in, and the emulator trades the code it
/// gets back for the Discord user. The hotel sets olympus.discord.client_id, client_secret and redirect_uri.
/// </summary>
public sealed class DiscordLinkService(IDatabase database, ISettingsManager settings, TimeProvider time)
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };

    private string Setting(string name) => settings.GetOptionalValue($"olympus.discord.{name}")?.Trim() ?? "";

    private string ApiUrl => (Setting("api.url") is { Length: > 0 } url ? url : "https://discord.com/api").TrimEnd('/');

    public bool Configured => Setting("client_id").Length > 0 && Setting("client_secret").Length > 0 && Setting("redirect_uri").Length > 0;

    public async Task<DiscordLinkRow?> Find(int userId)
    {
        using var connection = database.Connection();

        return await connection.QueryFirstOrDefaultAsync<DiscordLinkRow>(
            "SELECT discord_id AS DiscordId, username AS Username, avatar AS Avatar, linked_at AS LinkedAt FROM olympus_discord_links WHERE user_id = @userId",
            new { userId });
    }

    public async Task Unlink(int userId)
    {
        using var connection = database.Connection();

        await connection.ExecuteAsync("DELETE FROM olympus_discord_links WHERE user_id = @userId", new { userId });
    }

    /// <summary>Returns an error code the client knows, or an empty string once the link is stored.</summary>
    public async Task<string> Link(int userId, string code)
    {
        if (!Configured) return "not_configured";

        code = code.Trim();

        if (code.Length is 0 or > 128) return "exchange_failed";

        string id, username, avatar;

        try {
            using var token = await Http.PostAsync($"{ApiUrl}/oauth2/token", new FormUrlEncodedContent([
                new("client_id", Setting("client_id")),
                new("client_secret", Setting("client_secret")),
                new("grant_type", "authorization_code"),
                new("code", code),
                new("redirect_uri", Setting("redirect_uri"))
            ]));

            if (!token.IsSuccessStatusCode) return "exchange_failed";

            using var tokenJson = await JsonDocument.ParseAsync(await token.Content.ReadAsStreamAsync());

            var accessToken = tokenJson.RootElement.GetProperty("access_token").GetString() ?? "";

            using var request = new HttpRequestMessage(HttpMethod.Get, $"{ApiUrl}/users/@me");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

            using var user = await Http.SendAsync(request);

            if (!user.IsSuccessStatusCode) return "exchange_failed";

            using var userJson = await JsonDocument.ParseAsync(await user.Content.ReadAsStreamAsync());

            var root = userJson.RootElement;
            id = root.GetProperty("id").GetString() ?? "";
            username = Text(root, "global_name") is { Length: > 0 } shown ? shown : Text(root, "username");
            avatar = Text(root, "avatar");
        } catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException) {
            return "exchange_failed";
        }

        if (id.Length is 0 or > 32 || !id.All(char.IsAsciiDigit)) return "exchange_failed";

        try {
            using var connection = database.Connection();

            var owner = await connection.ExecuteScalarAsync<int?>("SELECT user_id FROM olympus_discord_links WHERE discord_id = @id", new { id });

            if (owner is { } other && other != userId) return "already_linked";

            await connection.ExecuteAsync("""
                INSERT INTO olympus_discord_links (user_id, discord_id, username, avatar, linked_at) VALUES (@userId, @id, @username, @avatar, @now)
                ON DUPLICATE KEY UPDATE discord_id = VALUES(discord_id), username = VALUES(username), avatar = VALUES(avatar), linked_at = VALUES(linked_at)
                """, new { userId, id, username = Clip(username, 64), avatar = Clip(avatar, 64), now = (int)time.GetUtcNow().ToUnixTimeSeconds() });
        } catch (MySqlException exception) when (exception.ErrorCode == MySqlErrorCode.DuplicateKeyEntry) {
            return "already_linked";
        } catch (MySqlException) {
            return "storage";
        }

        return "";
    }

    private static string Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static string Clip(string value, int length) => value.Length > length ? value[..length] : value;
}

public sealed class DiscordLinkStatusComposer(bool configured, DiscordLinkRow? link, string error) : IServerPacket
{
    public uint MessageId => Outgoing.DiscordLinkStatus;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteBoolean(configured);
        packet.WriteBoolean(link != null);
        packet.WriteString(link?.DiscordId ?? "");
        packet.WriteString(link?.Username ?? "");
        packet.WriteString(link?.Avatar ?? "");
        packet.WriteInteger(link?.LinkedAt ?? 0);
        packet.WriteString(error);
    }
}

[PacketId(Incoming.DiscordStatusRequest)]
public sealed class DiscordStatusRequestEvent(DiscordLinkService discord) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        if (session.GetHabbo() is not { } habbo) return;

        session.Send(new DiscordLinkStatusComposer(discord.Configured, await discord.Find(habbo.Id), ""));
    }
}

[PacketId(Incoming.DiscordLinkRequest)]
public sealed class DiscordLinkRequestEvent(DiscordLinkService discord) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var code = packet.ReadString();

        if (session.GetHabbo() is not { } habbo) return;

        var error = await discord.Link(habbo.Id, code);

        session.Send(new DiscordLinkStatusComposer(discord.Configured, await discord.Find(habbo.Id), error));
    }
}

[PacketId(Incoming.DiscordUnlink)]
public sealed class DiscordUnlinkEvent(DiscordLinkService discord) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        if (session.GetHabbo() is not { } habbo) return;

        await discord.Unlink(habbo.Id);

        session.Send(new DiscordLinkStatusComposer(discord.Configured, null, ""));
    }
}
