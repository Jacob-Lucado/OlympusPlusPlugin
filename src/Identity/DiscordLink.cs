using Dapper;
using OlympusPlus.Protocol;
using Plus.Communication.Attributes;
using Plus.Communication.Packets;
using Plus.Database;
using Plus.HabboHotel.GameClients;

namespace OlympusPlus.Identity;

public sealed record DiscordLinkRow
{
    public string DiscordId { get; init; } = "";
    public string Username { get; init; } = "";
    public string Avatar { get; init; } = "";
    public int LinkedAt { get; init; }
}

/// <summary>
/// Reads the Discord link the CMS keeps in website_discord_accounts. Players link on the website, so the hotel only
/// shows the link and can remove it.
/// </summary>
public sealed class DiscordLinkService(IDatabase database)
{
    public async Task<DiscordLinkRow?> Find(int userId)
    {
        using var connection = database.Connection();

        return await connection.QueryFirstOrDefaultAsync<DiscordLinkRow>("""
            SELECT discord_id AS DiscordId, discord_username AS Username, COALESCE(discord_avatar, '') AS Avatar,
            CAST(COALESCE(UNIX_TIMESTAMP(created_at), 0) AS SIGNED) AS LinkedAt
            FROM website_discord_accounts WHERE user_id = @userId
            """, new { userId });
    }

    public async Task Unlink(int userId)
    {
        using var connection = database.Connection();

        await connection.ExecuteAsync("DELETE FROM website_discord_accounts WHERE user_id = @userId", new { userId });
    }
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

        session.Send(new DiscordLinkStatusComposer(true, await discord.Find(habbo.Id), ""));
    }
}

[PacketId(Incoming.DiscordLinkRequest)]
public sealed class DiscordLinkRequestEvent(DiscordLinkService discord) : IPacketEvent
{
    // Linking happens on the website, so the hotel answers with the link as it stands.
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        packet.ReadString();

        if (session.GetHabbo() is not { } habbo) return;

        session.Send(new DiscordLinkStatusComposer(true, await discord.Find(habbo.Id), ""));
    }
}

[PacketId(Incoming.DiscordUnlink)]
public sealed class DiscordUnlinkEvent(DiscordLinkService discord) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        if (session.GetHabbo() is not { } habbo) return;

        await discord.Unlink(habbo.Id);

        session.Send(new DiscordLinkStatusComposer(true, null, ""));
    }
}
