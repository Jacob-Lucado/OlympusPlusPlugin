using System.Collections.Concurrent;
using Dapper;
using Microsoft.Extensions.Logging;
using OlympusPlus.Database;
using OlympusPlus.Protocol;
using OlympusPlus.Shared;
using Plus.Communication.Attributes;
using Plus.Communication.Packets;
using Plus.Core.Settings;
using Plus.Database;
using Plus.HabboHotel.GameClients;
using Plus.HabboHotel.Rooms;
using Plus.HabboHotel.Rooms.Chat;
using Plus.HabboHotel.Users;

namespace OlympusPlus.Mentions;

public sealed record Mention(int Id, int SenderId, string SenderName, string SenderFigure, uint RoomId, string RoomName, string Message, int Type,
    int Timestamp, bool Read)
{
    public const int Direct = 0;
    public const int Broadcast = 1;
}

public sealed class MentionsTable : IOlympusTable
{
    public string Name => "olympus_mentions";

    public string CreateStatement => """
        CREATE TABLE IF NOT EXISTS `olympus_mentions` (
            `id` INT(11) NOT NULL AUTO_INCREMENT,
            `target_user_id` INT(11) NOT NULL,
            `sender_user_id` INT(11) NOT NULL,
            `sender_username` VARCHAR(64) NOT NULL DEFAULT '',
            `room_id` INT(11) NOT NULL DEFAULT 0,
            `room_name` VARCHAR(64) NOT NULL DEFAULT '',
            `message` VARCHAR(255) NOT NULL DEFAULT '',
            `mention_type` TINYINT(1) NOT NULL DEFAULT 0 COMMENT '0 = @name, 1 = @room, @friends or @everyone',
            `timestamp` INT(11) NOT NULL DEFAULT 0,
            `read` TINYINT(1) NOT NULL DEFAULT 0,
            PRIMARY KEY (`id`),
            KEY `target_id` (`target_user_id`, `id`),
            KEY `target_unread` (`target_user_id`, `read`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

        CREATE TABLE IF NOT EXISTS `olympus_mention_preferences` (
            `user_id` INT(11) NOT NULL,
            `mentions_enabled` TINYINT(1) NOT NULL DEFAULT 1,
            `mass_mentions_enabled` TINYINT(1) NOT NULL DEFAULT 1,
            PRIMARY KEY (`user_id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci
        """;
}

/// <summary>
/// Finds <c>@name</c>, <c>@room</c>, <c>@friends</c> and <c>@everyone</c> in room chat, stores a mention for each
/// person reached and tells them right away. Senders wait between mentions, and longer between broadcast ones.
/// </summary>
public sealed class MentionService(IDatabase database, IGameClientManager clients, ISettingsManager settings, TimeProvider time, ILogger<MentionService> logger)
{
    private const string TrailingPunctuation = ".,!?;:)]}\"'";

    private enum Scope { None, Room, Friends, Everyone }

    private readonly ConcurrentDictionary<int, DateTimeOffset> _lastMention = new();
    private readonly ConcurrentDictionary<int, DateTimeOffset> _lastBroadcast = new();
    private readonly ConcurrentDictionary<(int UserId, string Action), DateTimeOffset> _lastAction = new();

    public void Said(GameClient session, Room room, string message, bool shout)
    {
        try {
            Process(session, room, message);
        }
        catch (Exception e) {
            logger.LogError(e, "OlympusPlus could not process the mentions in a chat message");
        }
    }

    /// <summary>One request of each kind per user within the wait time; the rest are dropped.</summary>
    public bool TryAct(int userId, string action, int waitMs)
    {
        var now = time.GetUtcNow();
        var key = (userId, action);

        if (_lastAction.TryGetValue(key, out var last) && now - last < TimeSpan.FromMilliseconds(waitMs)) {
            return false;
        }

        _lastAction[key] = now;

        return true;
    }

    public List<Mention> List(int userId)
    {
        using var connection = database.Connection();

        return connection.Query<MentionRow>(
            """
            SELECT m.id AS Id, m.sender_user_id AS SenderId, m.sender_username AS SenderName, COALESCE(u.look, '') AS SenderFigure, m.room_id AS RoomId,
                m.room_name AS RoomName, m.message AS Message, m.mention_type AS Type, m.timestamp AS Timestamp, m.read = 1 AS `Read`
            FROM olympus_mentions m LEFT JOIN users u ON u.id = m.sender_user_id
            WHERE m.target_user_id = @userId ORDER BY m.id DESC LIMIT @limit
            """,
            new { userId, limit = Math.Clamp(Setting("mentions.store.limit", 50), 1, 200) })
            .Select(row => new Mention(row.Id, row.SenderId, row.SenderName, row.SenderFigure, (uint)Math.Max(0, row.RoomId), row.RoomName, row.Message, row.Type,
                row.Timestamp, row.Read))
            .ToList();
    }

    // Dapper maps a record only when every column type matches its constructor exactly, so rows are read into properties first.
    private sealed class MentionRow
    {
        public int Id { get; init; }
        public int SenderId { get; init; }
        public string SenderName { get; init; } = "";
        public string SenderFigure { get; init; } = "";
        public int RoomId { get; init; }
        public string RoomName { get; init; } = "";
        public string Message { get; init; } = "";
        public int Type { get; init; }
        public int Timestamp { get; init; }
        public bool Read { get; init; }
    }

    /// <summary>Mode 0 marks every mention read, mode 1 only the one given.</summary>
    public void MarkRead(int userId, int mode, int mentionId)
    {
        using var connection = database.Connection();

        if (mode == 1) {
            connection.Execute("UPDATE olympus_mentions SET `read` = 1 WHERE target_user_id = @userId AND id = @mentionId", new { userId, mentionId });
        }
        else {
            connection.Execute("UPDATE olympus_mentions SET `read` = 1 WHERE target_user_id = @userId AND `read` = 0", new { userId });
        }
    }

    public void Delete(int userId, int mentionId)
    {
        using var connection = database.Connection();
        connection.Execute("DELETE FROM olympus_mentions WHERE target_user_id = @userId AND id = @mentionId", new { userId, mentionId });
    }

    private void Process(GameClient session, Room room, string message)
    {
        if (Setting("mentions.enabled", 1) != 1 || session.GetHabbo() is not { } sender || !message.Contains('@')) {
            return;
        }

        var now = time.GetUtcNow();

        if (_lastMention.TryGetValue(sender.Id, out var last) && now - last < TimeSpan.FromMilliseconds(Setting("mentions.cooldown.ms", 3000))) {
            return;
        }

        var roomAliases = Aliases("mentions.room.aliases", "room");
        var friendsAliases = Aliases("mentions.friends.aliases", "friends");
        var everyoneAliases = Aliases("mentions.everyone.aliases", "all,everyone");
        var scope = Scope.None;
        var names = new List<string>();

        foreach (var token in message.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) {
            if (token.Length < 2 || token[0] != '@') {
                continue;
            }

            var raw = token[1..];
            var alias = raw.TrimEnd(TrailingPunctuation.ToCharArray()).ToLowerInvariant();
            var tokenScope = everyoneAliases.Contains(alias) ? Scope.Everyone : friendsAliases.Contains(alias) ? Scope.Friends : roomAliases.Contains(alias) ? Scope.Room : Scope.None;

            if (tokenScope > scope) {
                scope = tokenScope;
            }
            else if (tokenScope == Scope.None && !names.Contains(raw)) {
                names.Add(raw);
            }
        }

        // Reaching everyone or every friend is for the staff who hold the matching key.
        if (scope == Scope.Everyone && !sender.Access.Can(OlympusPermissions.MentionEveryone) || scope == Scope.Friends && !sender.Access.Can(OlympusPermissions.MentionFriends)) {
            scope = Scope.None;
        }

        if (scope == Scope.None && names.Count == 0) {
            return;
        }

        if (scope != Scope.None && _lastBroadcast.TryGetValue(sender.Id, out var lastBroadcast) &&
            now - lastBroadcast < TimeSpan.FromMilliseconds(Setting("mentions.room.cooldown.ms", 15000))) {
            return;
        }

        var limit = Math.Max(1, Setting("mentions.max.targets", 50));
        IEnumerable<Habbo> candidates = scope switch
        {
            Scope.Everyone => clients.GetClients.Select(client => client.GetHabbo()).OfType<Habbo>(),
            Scope.Friends => (sender.Messenger?.Friends.Keys ?? []).Select(id => clients.GetClientByUserId(id)?.GetHabbo()).OfType<Habbo>(),
            Scope.Room => room.GetRoomUserManager().GetRoomUsers().Select(user => user.GetClient()?.GetHabbo()).OfType<Habbo>(),
            _ => names.Take(limit).Select(name => Resolve(room, name)).OfType<Habbo>()
        };

        var targets = candidates.Where(habbo => habbo.Id != sender.Id && habbo.Client is not null)
            .DistinctBy(habbo => habbo.Id)
            .Where(habbo => Accepts(habbo.Id, scope != Scope.None))
            .Take(limit)
            .ToList();

        if (targets.Count == 0) {
            return;
        }

        _lastMention[sender.Id] = now;

        if (scope != Scope.None) {
            _lastBroadcast[sender.Id] = now;
        }

        var type = scope == Scope.None ? Mention.Direct : Mention.Broadcast;
        var timestamp = (int)now.ToUnixTimeSeconds();
        var roomName = Cut(room.Name, 64);
        var stored = Cut(message, 255);

        using var connection = database.Connection();

        foreach (var target in targets) {
            var id = connection.ExecuteScalar<int>(
                """
                INSERT INTO olympus_mentions (target_user_id, sender_user_id, sender_username, room_id, room_name, message, mention_type, timestamp, `read`)
                VALUES (@targetId, @senderId, @senderName, @roomId, @roomName, @stored, @type, @timestamp, 0);
                SELECT LAST_INSERT_ID();
                """,
                new { targetId = target.Id, senderId = sender.Id, senderName = sender.Username, roomId = room.RoomId, roomName, stored, type, timestamp });

            target.Client?.Send(new MentionReceivedComposer(new(id, sender.Id, sender.Username, sender.Look, room.RoomId, roomName, stored, type, timestamp, false)));
        }
    }

    // A bot's name is never a person; the room is searched before the whole hotel.
    private Habbo? Resolve(Room room, string raw)
    {
        foreach (var name in new[] { raw, raw.TrimEnd(TrailingPunctuation.ToCharArray()) }.Distinct()) {
            if (name.Length == 0 || room.GetRoomUserManager().GetBotByName(name) is not null) {
                return null;
            }

            if ((room.GetRoomUserManager().GetRoomUserByHabbo(name)?.GetClient() ?? clients.GetClientByUsername(name))?.GetHabbo() is { } habbo) {
                return habbo;
            }
        }

        return null;
    }

    private bool Accepts(int userId, bool broadcast)
    {
        using var connection = database.Connection();
        var row = connection.QueryFirstOrDefault<PreferenceRow>(
            "SELECT mentions_enabled, mass_mentions_enabled FROM olympus_mention_preferences WHERE user_id = @userId", new { userId });

        return row is null || row.MentionsEnabled && (!broadcast || row.MassMentionsEnabled);
    }

    private HashSet<string> Aliases(string key, string fallback) =>
        (settings.GetOptionalValue(key) ?? fallback).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(alias => alias.ToLowerInvariant()).ToHashSet();

    private int Setting(string key, int fallback) => int.TryParse(settings.GetOptionalValue(key), out var value) ? value : fallback;

    private static string Cut(string? text, int length) => (text ?? "").Length > length ? text![..length] : text ?? "";

    private sealed class PreferenceRow
    {
        public bool MentionsEnabled { get; set; }
        public bool MassMentionsEnabled { get; set; }
    }
}

public sealed class MentionChatListener(MentionService mentions) : IRoomChatListener
{
    public void Said(GameClient session, Room room, string message, bool shout) => mentions.Said(session, room, message, shout);
}

public sealed class MentionReceivedComposer(Mention mention) : IServerPacket
{
    public uint MessageId => Outgoing.MentionReceived;

    public void Compose(IOutgoingPacket packet) => MentionsListComposer.WriteBody(packet, mention, false);
}

public sealed class MentionsListComposer(IReadOnlyList<Mention> mentions) : IServerPacket
{
    public uint MessageId => Outgoing.MentionsList;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(mentions.Count);

        foreach (var mention in mentions) {
            WriteBody(packet, mention, true);
        }
    }

    internal static void WriteBody(IOutgoingPacket packet, Mention mention, bool withRead)
    {
        packet.WriteInteger(mention.Id);
        packet.WriteInteger(mention.SenderId);
        packet.WriteString(mention.SenderName);
        packet.WriteString(mention.SenderFigure);
        packet.WriteUInteger(mention.RoomId);
        packet.WriteString(mention.RoomName);
        packet.WriteString(mention.Message);
        packet.WriteInteger(mention.Type);
        packet.WriteInteger(mention.Timestamp);

        if (withRead) {
            packet.WriteBoolean(mention.Read);
        }
    }
}

[PacketId(Incoming.RequestMentions)]
public sealed class RequestMentionsEvent(MentionService mentions) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        if (session.GetHabbo() is { } habbo && mentions.TryAct(habbo.Id, "list", 1000)) {
            session.Send(new MentionsListComposer(mentions.List(habbo.Id)));
        }

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.MarkMentionsRead)]
public sealed class MarkMentionsReadEvent(MentionService mentions) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var mode = packet.ReadInt();
        var mentionId = packet.ReadInt();

        // 0 is all and 1 is one; anything else is not a request to mark everything.
        if (session.GetHabbo() is { } habbo && (mode == 0 || mode == 1 && mentionId > 0) && mentions.TryAct(habbo.Id, $"read{mode}", mode == 0 ? 2000 : 200)) {
            mentions.MarkRead(habbo.Id, mode, mentionId);
        }

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.DeleteMention)]
public sealed class DeleteMentionEvent(MentionService mentions) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var mentionId = packet.ReadInt();

        if (session.GetHabbo() is { } habbo && mentionId > 0 && mentions.TryAct(habbo.Id, "delete", 200)) {
            mentions.Delete(habbo.Id, mentionId);
        }

        return Task.CompletedTask;
    }
}
