using System.Collections.Concurrent;
using Dapper;
using OlympusPlus.Database;
using OlympusPlus.Protocol;
using Plus.Communication.Attributes;
using Plus.Communication.Packets;
using Plus.Core.Settings;
using Plus.Database;
using Plus.HabboHotel.GameClients;
using Plus.HabboHotel.Permissions;
using Plus.HabboHotel.Quests;
using Plus.HabboHotel.Rooms.Chat.Filter;
using Plus.HabboHotel.Users;

namespace OlympusPlus.Gram;

public sealed class GramTables : IOlympusTable
{
    public string Name => "olympus_gram";

    public string CreateStatement => """
        CREATE TABLE IF NOT EXISTS `olympus_gram_posts` (
            `id` INT NOT NULL AUTO_INCREMENT,
            `user_id` INT NOT NULL,
            `room_id` INT NOT NULL DEFAULT 0,
            `media_id` CHAR(36) NULL DEFAULT NULL COMMENT 'camera photo, empty for a text post',
            `message` VARCHAR(280) NOT NULL DEFAULT '',
            `created_at` INT NOT NULL,
            `like_count` INT NOT NULL DEFAULT 0,
            `comment_count` INT NOT NULL DEFAULT 0,
            PRIMARY KEY (`id`),
            UNIQUE KEY `media` (`media_id`),
            KEY `author` (`user_id`, `id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

        CREATE TABLE IF NOT EXISTS `olympus_gram_likes` (
            `post_id` INT NOT NULL,
            `user_id` INT NOT NULL,
            PRIMARY KEY (`post_id`, `user_id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

        CREATE TABLE IF NOT EXISTS `olympus_gram_comments` (
            `id` INT NOT NULL AUTO_INCREMENT,
            `post_id` INT NOT NULL,
            `user_id` INT NOT NULL,
            `message` VARCHAR(160) NOT NULL,
            `created_at` INT NOT NULL,
            PRIMARY KEY (`id`),
            KEY `post` (`post_id`, `id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

        CREATE TABLE IF NOT EXISTS `olympus_gram_follows` (
            `follower_id` INT NOT NULL,
            `followed_id` INT NOT NULL,
            PRIMARY KEY (`follower_id`, `followed_id`),
            KEY `followed` (`followed_id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci
        """;
}

public sealed record GramPost
{
    public int PostId { get; init; }
    public int UserId { get; init; }
    public string Username { get; init; } = "";
    public string Figure { get; init; } = "";
    public int RoomId { get; init; }
    public string RoomName { get; init; } = "";
    public int Timestamp { get; init; }
    public string Url { get; init; } = "";
    public string Message { get; init; } = "";
    public int LikeCount { get; init; }
    public int CommentCount { get; init; }
    public bool LikedByMe { get; init; }
}

public sealed record GramComment
{
    public int Id { get; init; }
    public int UserId { get; init; }
    public string Username { get; init; } = "";
    public string Figure { get; init; } = "";
    public string Message { get; init; } = "";
    public int Timestamp { get; init; }
    public bool CanDelete { get; init; }
}

public sealed record GramProfile
{
    public int UserId { get; init; }
    public string Username { get; init; } = "";
    public string Figure { get; init; } = "";
    public string Motto { get; init; } = "";
    public int PostCount { get; init; }
    public int FollowerCount { get; init; }
    public int FollowingCount { get; init; }
    public bool FollowedByMe { get; init; }
}

/// <summary>
/// The phone's photo feed. Posts are camera photos the player owns, photos published from the camera, or short texts.
/// Feed filters: 0 the whole hotel, -1 home (the player, their friends and the people they follow), -2 popular,
/// a user id that user's posts.
/// </summary>
public sealed class GramService(IDatabase database, ISettingsManager settings, IWordFilterManager filter, TimeProvider time)
{
    public const int PageSize = 12;
    public const int CommentLength = 160;
    public const int TextLength = 280;
    public const int HotelFeed = 0;
    public const int HomeFeed = -1;
    public const int PopularFeed = -2;

    private readonly ConcurrentDictionary<(int, string), DateTimeOffset> _lastAction = new();

    private const string PostColumns = """
        p.id AS PostId, p.user_id AS UserId, COALESCE(u.username, '') AS Username, COALESCE(u.look, '') AS Figure, p.room_id AS RoomId,
        COALESCE(r.caption, '') AS RoomName, p.created_at AS Timestamp, CONCAT('', COALESCE(p.media_id, '')) AS Url, p.message AS Message,
        p.like_count AS LikeCount, p.comment_count AS CommentCount,
        EXISTS (SELECT 1 FROM olympus_gram_likes l WHERE l.post_id = p.id AND l.user_id = @viewer) AS LikedByMe
        FROM olympus_gram_posts p LEFT JOIN users u ON u.id = p.user_id LEFT JOIN rooms r ON r.id = p.room_id
        """;

    /// <summary>Camera photos live at /camera/{id}.png on the hotel's site, unless a full address is set.</summary>
    public string PhotoUrl(string mediaId) =>
        mediaId.Length == 0 ? "" : (settings.GetOptionalValue("olympus.gram.photo_url") is { Length: > 0 } baseUrl ? baseUrl.TrimEnd('/') : "") + "/camera/" + mediaId + ".png";

    public int Now => (int)time.GetUtcNow().ToUnixTimeSeconds();

    /// <summary>Returns true when the action may run now. Each kind of action has its own wait.</summary>
    public bool TakeTurn(int userId, string action, TimeSpan wait)
    {
        var now = time.GetUtcNow();

        if (_lastAction.TryGetValue((userId, action), out var last) && now - last < wait) return false;

        _lastAction[(userId, action)] = now;

        return true;
    }

    public (IReadOnlyList<GramPost> Posts, bool HasMore) Feed(int viewer, int page, int filter)
    {
        page = Math.Max(0, page);

        var where = filter switch
        {
            HomeFeed => """
                WHERE p.user_id = @viewer
                   OR p.user_id IN (SELECT followed_id FROM olympus_gram_follows WHERE follower_id = @viewer)
                   OR p.user_id IN (SELECT user_two_id FROM messenger_friendships WHERE user_one_id = @viewer)
                """,
            > 0 => "WHERE p.user_id = @filter",
            _ => ""
        };
        var order = filter == PopularFeed ? "ORDER BY (p.like_count + p.comment_count) DESC, p.id DESC" : "ORDER BY p.id DESC";

        using var connection = database.Connection();
        var rows = connection.Query<GramPost>($"SELECT {PostColumns} {where} {order} LIMIT @limit OFFSET @offset",
            new { viewer, filter, limit = PageSize + 1, offset = page * PageSize }).Select(WithUrl).ToList();

        return (rows.Take(PageSize).ToList(), rows.Count > PageSize);
    }

    public GramPost? Post(int postId, int viewer)
    {
        using var connection = database.Connection();

        return connection.QueryFirstOrDefault<GramPost>($"SELECT {PostColumns} WHERE p.id = @postId", new { postId, viewer }) is { } post ? WithUrl(post) : null;
    }

    private GramPost WithUrl(GramPost post) => post with { Url = PhotoUrl(post.Url) };

    /// <summary>The camera photos the player owns as furni, newest first.</summary>
    public IReadOnlyList<(int ItemId, string Url, int Timestamp)> Photos(int userId)
    {
        using var connection = database.Connection();

        return connection.Query<(int ItemId, string MediaId, DateTime CreatedAt)>(
                "SELECT cp.item_id, CONCAT('', cp.media_id), cp.created_at FROM camera_purchases cp JOIN items i ON i.id = cp.item_id " +
                "WHERE i.user_id = @userId ORDER BY cp.created_at DESC LIMIT 100", new { userId })
            .Select(row => (row.ItemId, PhotoUrl(row.MediaId), (int)new DateTimeOffset(DateTime.SpecifyKind(row.CreatedAt, DateTimeKind.Utc)).ToUnixTimeSeconds()))
            .ToList();
    }

    /// <summary>Posts a camera photo the player owns. A photo is posted once.</summary>
    public int? PublishPhoto(Habbo habbo, int itemId)
    {
        using var connection = database.Connection();
        var mediaId = connection.ExecuteScalar<string?>(
            "SELECT CONCAT('', cp.media_id) FROM camera_purchases cp JOIN items i ON i.id = cp.item_id WHERE cp.item_id = @itemId AND i.user_id = @userId",
            new { itemId, userId = habbo.Id });

        return mediaId == null ? null : Insert(habbo.Id, (int)(habbo.CurrentRoom?.RoomId ?? 0), mediaId, "");
    }

    /// <summary>A photo published from the camera goes on the gram too.</summary>
    public int? PublishLatestCameraPhoto(Habbo habbo)
    {
        using var connection = database.Connection();
        var row = connection.QueryFirstOrDefault<(string MediaId, int RoomId)?>(
            "SELECT CONCAT('', media_id), CAST(room_id AS SIGNED) FROM camera_publications WHERE user_id = @userId ORDER BY created_at DESC LIMIT 1", new { userId = habbo.Id });

        return row is { } publication ? Insert(habbo.Id, publication.RoomId, publication.MediaId, "") : null;
    }

    public int? PublishText(Habbo habbo, string message)
    {
        message = filter.CheckMessage(message.Trim());

        if (message.Length == 0) return null;

        return Insert(habbo.Id, (int)(habbo.CurrentRoom?.RoomId ?? 0), null, message.Length > TextLength ? message[..TextLength] : message);
    }

    private int? Insert(int userId, int roomId, string? mediaId, string message)
    {
        using var connection = database.Connection();
        var id = connection.ExecuteScalar<int?>(
            "INSERT IGNORE INTO olympus_gram_posts (user_id, room_id, media_id, message, created_at) VALUES (@userId, @roomId, @mediaId, @message, @now); " +
            "SELECT IF(ROW_COUNT() = 1, LAST_INSERT_ID(), NULL);",
            new { userId, roomId, mediaId, message, now = Now });

        return id;
    }

    public void Like(int postId, int userId, bool liked)
    {
        using var connection = database.Connection();
        var changed = liked
            ? connection.Execute("INSERT IGNORE INTO olympus_gram_likes (post_id, user_id) SELECT id, @userId FROM olympus_gram_posts WHERE id = @postId", new { postId, userId })
            : connection.Execute("DELETE FROM olympus_gram_likes WHERE post_id = @postId AND user_id = @userId", new { postId, userId });

        if (changed > 0) {
            connection.Execute("UPDATE olympus_gram_posts SET like_count = (SELECT COUNT(*) FROM olympus_gram_likes WHERE post_id = @postId) WHERE id = @postId", new { postId });
        }
    }

    public IReadOnlyList<GramComment> Comments(int postId, Habbo viewer)
    {
        using var connection = database.Connection();
        var author = connection.ExecuteScalar<int?>("SELECT user_id FROM olympus_gram_posts WHERE id = @postId", new { postId });
        var moderator = viewer.Access.Can(PermissionKeys.ModerationTool);

        return connection.Query<GramComment>(
                "SELECT c.id AS Id, c.user_id AS UserId, COALESCE(u.username, '') AS Username, COALESCE(u.look, '') AS Figure, c.message AS Message, " +
                "c.created_at AS Timestamp, FALSE AS CanDelete FROM olympus_gram_comments c LEFT JOIN users u ON u.id = c.user_id " +
                "WHERE c.post_id = @postId ORDER BY c.id LIMIT 200", new { postId })
            .Select(comment => comment with { CanDelete = moderator || comment.UserId == viewer.Id || author == viewer.Id })
            .ToList();
    }

    public bool Comment(int postId, int userId, string message)
    {
        message = filter.CheckMessage(message.Trim());

        if (message.Length == 0) return false;

        using var connection = database.Connection();
        var added = connection.Execute(
            "INSERT INTO olympus_gram_comments (post_id, user_id, message, created_at) SELECT id, @userId, @message, @now FROM olympus_gram_posts WHERE id = @postId",
            new { postId, userId, message = message.Length > CommentLength ? message[..CommentLength] : message, now = Now });

        if (added > 0) CountComments(connection, postId);

        return added > 0;
    }

    /// <summary>Removes a comment the viewer may remove and returns its post.</summary>
    public int? DeleteComment(int commentId, Habbo viewer)
    {
        using var connection = database.Connection();
        var row = connection.QueryFirstOrDefault<(int PostId, int UserId, int AuthorId)?>(
            "SELECT c.post_id, c.user_id, p.user_id FROM olympus_gram_comments c JOIN olympus_gram_posts p ON p.id = c.post_id WHERE c.id = @commentId", new { commentId });

        if (row is not { } comment || !(comment.UserId == viewer.Id || comment.AuthorId == viewer.Id || viewer.Access.Can(PermissionKeys.ModerationTool))) {
            return row?.PostId;
        }

        connection.Execute("DELETE FROM olympus_gram_comments WHERE id = @commentId", new { commentId });
        CountComments(connection, comment.PostId);

        return comment.PostId;
    }

    private static void CountComments(System.Data.IDbConnection connection, int postId) =>
        connection.Execute("UPDATE olympus_gram_posts SET comment_count = (SELECT COUNT(*) FROM olympus_gram_comments WHERE post_id = @postId) WHERE id = @postId", new { postId });

    public GramProfile? Profile(int userId, int viewer)
    {
        using var connection = database.Connection();

        return connection.QueryFirstOrDefault<GramProfile>(
            """
            SELECT u.id AS UserId, u.username AS Username, u.look AS Figure, COALESCE(u.motto, '') AS Motto,
                (SELECT COUNT(*) FROM olympus_gram_posts WHERE user_id = u.id) AS PostCount,
                (SELECT COUNT(*) FROM olympus_gram_follows WHERE followed_id = u.id) AS FollowerCount,
                (SELECT COUNT(*) FROM olympus_gram_follows WHERE follower_id = u.id) AS FollowingCount,
                EXISTS (SELECT 1 FROM olympus_gram_follows WHERE follower_id = @viewer AND followed_id = u.id) AS FollowedByMe
            FROM users u WHERE u.id = @userId
            """, new { userId, viewer });
    }

    public void Follow(int follower, int followed, bool follow)
    {
        if (follower == followed) return;

        using var connection = database.Connection();

        if (follow) {
            connection.Execute("INSERT IGNORE INTO olympus_gram_follows (follower_id, followed_id) SELECT @follower, id FROM users WHERE id = @followed", new { follower, followed });
        }
        else {
            connection.Execute("DELETE FROM olympus_gram_follows WHERE follower_id = @follower AND followed_id = @followed", new { follower, followed });
        }
    }

    /// <summary>The players who see a new post on their home feed: the author, their followers and their friends.</summary>
    public HashSet<int> HomeAudience(int authorId)
    {
        using var connection = database.Connection();

        return connection.Query<int>(
            "SELECT follower_id FROM olympus_gram_follows WHERE followed_id = @authorId UNION SELECT user_two_id FROM messenger_friendships WHERE user_one_id = @authorId",
            new { authorId }).Append(authorId).ToHashSet();
    }
}

internal static class GramWriter
{
    public static void Post(IOutgoingPacket packet, GramPost post)
    {
        packet.WriteInteger(post.PostId);
        packet.WriteInteger(post.UserId);
        packet.WriteString(post.Username);
        packet.WriteString(post.Figure);
        packet.WriteInteger(post.RoomId);
        packet.WriteString(post.RoomName);
        packet.WriteInteger(post.Timestamp);
        packet.WriteString(post.Url);
        packet.WriteString(post.Message);
        packet.WriteInteger(post.LikeCount);
        packet.WriteInteger(post.CommentCount);
        packet.WriteBoolean(post.LikedByMe);
    }
}

public sealed class GramFeedComposer(int page, int filter, bool hasMore, IReadOnlyList<GramPost> posts) : IServerPacket
{
    public uint MessageId => Outgoing.GramFeed;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(page);
        packet.WriteInteger(filter);
        packet.WriteBoolean(hasMore);
        packet.WriteInteger(posts.Count);

        foreach (var post in posts) GramWriter.Post(packet, post);
    }
}

public sealed class GramPostUpdateComposer(GramPost post) : IServerPacket
{
    public uint MessageId => Outgoing.GramPostUpdate;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(post.PostId);
        packet.WriteInteger(post.LikeCount);
        packet.WriteInteger(post.CommentCount);
        packet.WriteBoolean(post.LikedByMe);
    }
}

public sealed class GramCommentsComposer(int postId, IReadOnlyList<GramComment> comments) : IServerPacket
{
    public uint MessageId => Outgoing.GramComments;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(postId);
        packet.WriteInteger(comments.Count);

        foreach (var comment in comments) {
            packet.WriteInteger(comment.Id);
            packet.WriteInteger(comment.UserId);
            packet.WriteString(comment.Username);
            packet.WriteString(comment.Figure);
            packet.WriteString(comment.Message);
            packet.WriteInteger(comment.Timestamp);
            packet.WriteBoolean(comment.CanDelete);
        }
    }
}

public sealed class GramPhotosComposer(IReadOnlyList<(int ItemId, string Url, int Timestamp)> photos) : IServerPacket
{
    public uint MessageId => Outgoing.GramPhotos;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(photos.Count);

        foreach (var photo in photos) {
            packet.WriteInteger(photo.ItemId);
            packet.WriteString(photo.Url);
            packet.WriteInteger(photo.Timestamp);
        }
    }
}

public sealed class GramNewPostComposer(GramPost post, bool inHome) : IServerPacket
{
    public uint MessageId => Outgoing.GramNewPost;

    public void Compose(IOutgoingPacket packet)
    {
        GramWriter.Post(packet, post);
        packet.WriteBoolean(inHome);
    }
}

public sealed class GramProfileComposer(GramProfile profile) : IServerPacket
{
    public uint MessageId => Outgoing.GramProfile;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(profile.UserId);
        packet.WriteString(profile.Username);
        packet.WriteString(profile.Figure);
        packet.WriteString(profile.Motto);
        packet.WriteInteger(profile.PostCount);
        packet.WriteInteger(profile.FollowerCount);
        packet.WriteInteger(profile.FollowingCount);
        packet.WriteBoolean(profile.FollowedByMe);
    }
}

/// <summary>Tells every online player about a new post, and answers the author with their fresh home feed.</summary>
public sealed class GramBroadcaster(GramService gram, IGameClientManager clients)
{
    public void Published(GameClient session, int postId)
    {
        if (session.GetHabbo() is not { } author || gram.Post(postId, 0) is not { } post) return;

        var home = gram.HomeAudience(author.Id);

        foreach (var client in clients.GetClients.ToList()) {
            if (client.GetHabbo() is { } viewer && viewer.Id != author.Id) client.Send(new GramNewPostComposer(post, home.Contains(viewer.Id)));
        }
    }

    public void SendHome(GameClient session, Habbo habbo)
    {
        var (posts, hasMore) = gram.Feed(habbo.Id, 0, GramService.HomeFeed);

        session.Send(new GramFeedComposer(0, GramService.HomeFeed, hasMore, posts));
    }
}

[PacketId(Incoming.GetGramFeed)]
public sealed class GetGramFeedEvent(GramService gram) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var page = packet.ReadInt();
        var filter = packet.ReadInt();

        if (session.GetHabbo() is { } habbo && page is >= 0 and < 1000) {
            var (posts, hasMore) = gram.Feed(habbo.Id, page, filter);

            session.Send(new GramFeedComposer(page, filter, hasMore, posts));
        }

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.GramLike)]
public sealed class GramLikeEvent(GramService gram) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var postId = packet.ReadInt();
        var liked = packet.ReadBool();

        if (session.GetHabbo() is not { } habbo) return Task.CompletedTask;

        gram.Like(postId, habbo.Id, liked);

        if (gram.Post(postId, habbo.Id) is { } post) session.Send(new GramPostUpdateComposer(post));

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.GetGramComments)]
public sealed class GetGramCommentsEvent(GramService gram) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var postId = packet.ReadInt();

        if (session.GetHabbo() is { } habbo) session.Send(new GramCommentsComposer(postId, gram.Comments(postId, habbo)));

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.GramComment)]
public sealed class GramCommentEvent(GramService gram) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var postId = packet.ReadInt();
        var message = packet.ReadString();

        if (session.GetHabbo() is not { } habbo) return Task.CompletedTask;

        if (habbo.TimeMuted <= 0 && gram.TakeTurn(habbo.Id, "comment", TimeSpan.FromSeconds(3))) gram.Comment(postId, habbo.Id, message);

        session.Send(new GramCommentsComposer(postId, gram.Comments(postId, habbo)));

        if (gram.Post(postId, habbo.Id) is { } post) session.Send(new GramPostUpdateComposer(post));

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.GramDeleteComment)]
public sealed class GramDeleteCommentEvent(GramService gram) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var commentId = packet.ReadInt();

        if (session.GetHabbo() is not { } habbo || gram.DeleteComment(commentId, habbo) is not { } postId) return Task.CompletedTask;

        session.Send(new GramCommentsComposer(postId, gram.Comments(postId, habbo)));

        if (gram.Post(postId, habbo.Id) is { } post) session.Send(new GramPostUpdateComposer(post));

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.GetGramPhotos)]
public sealed class GetGramPhotosEvent(GramService gram) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        if (session.GetHabbo() is { } habbo) session.Send(new GramPhotosComposer(gram.Photos(habbo.Id)));

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.GramPublishPhoto)]
public sealed class GramPublishPhotoEvent(GramService gram, GramBroadcaster broadcaster) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var itemId = packet.ReadInt();

        if (session.GetHabbo() is not { } habbo) return Task.CompletedTask;

        if (gram.TakeTurn(habbo.Id, "post", TimeSpan.FromSeconds(30)) && gram.PublishPhoto(habbo, itemId) is { } postId) broadcaster.Published(session, postId);

        broadcaster.SendHome(session, habbo);

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.GramPublishText)]
public sealed class GramPublishTextEvent(GramService gram, GramBroadcaster broadcaster) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var message = packet.ReadString();

        if (session.GetHabbo() is not { } habbo) return Task.CompletedTask;

        if (habbo.TimeMuted <= 0 && gram.TakeTurn(habbo.Id, "post", TimeSpan.FromSeconds(30)) && gram.PublishText(habbo, message) is { } postId) {
            broadcaster.Published(session, postId);
        }

        broadcaster.SendHome(session, habbo);

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.GetGramProfile)]
public sealed class GetGramProfileEvent(GramService gram) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var userId = packet.ReadInt();

        if (session.GetHabbo() is { } habbo && gram.Profile(userId, habbo.Id) is { } profile) session.Send(new GramProfileComposer(profile));

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.GramFollow)]
public sealed class GramFollowEvent(GramService gram) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var userId = packet.ReadInt();
        var follow = packet.ReadBool();

        if (session.GetHabbo() is not { } habbo) return Task.CompletedTask;

        gram.Follow(habbo.Id, userId, follow);

        if (gram.Profile(userId, habbo.Id) is { } profile) session.Send(new GramProfileComposer(profile));

        return Task.CompletedTask;
    }
}

/// <summary>A photo published from the camera goes on the gram.</summary>
public sealed class GramCameraListener(GramService gram, GramBroadcaster broadcaster) : IProgressListener
{
    public void Progressed(GameClient session, string actionType, int amount, string? parameter)
    {
        if (actionType == RewardTrackActions.PublishPicture && session.GetHabbo() is { } habbo && gram.PublishLatestCameraPhoto(habbo) is { } postId) {
            broadcaster.Published(session, postId);
        }
    }
}
