using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Dapper;
using OlympusPlus.Database;
using OlympusPlus.Protocol;
using Plus.Communication.Attributes;
using Plus.Communication.Packets;
using Plus.Database;
using Plus.HabboHotel.GameClients;
using Plus.HabboHotel.Rooms;

namespace OlympusPlus.Rooms;

public sealed class RoomYouTubeTable : IOlympusTable
{
    public string Name => "olympus_room_youtube";

    public string CreateStatement => """
        CREATE TABLE IF NOT EXISTS `olympus_room_youtube` (
            `room_id` INT UNSIGNED NOT NULL,
            `enabled` TINYINT(1) NOT NULL DEFAULT 0,
            PRIMARY KEY (`room_id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci
        """;
}

public sealed record RoomYouTubeBroadcast(string VideoId, string SenderName, IReadOnlyList<string> Playlist);

/// <summary>
/// The room video player: the owner turns it on in the room settings and plays a YouTube video for everyone in the room.
/// What plays and who watches lives in memory, so it ends when the hotel restarts.
/// </summary>
public sealed partial class RoomYouTubeService(IDatabase database)
{
    public const int MaxPlaylist = 50;

    private readonly ConcurrentDictionary<uint, bool> _enabled = new();
    private readonly ConcurrentDictionary<uint, RoomYouTubeBroadcast> _broadcasts = new();
    private readonly ConcurrentDictionary<uint, ConcurrentDictionary<int, byte>> _watchers = new();

    [GeneratedRegex("^[A-Za-z0-9_-]{11}$")]
    private static partial Regex VideoIdPattern();

    public static bool IsVideoId(string value) => VideoIdPattern().IsMatch(value);

    public bool Enabled(uint roomId) => _enabled.GetOrAdd(roomId, id =>
    {
        using var connection = database.Connection();

        return connection.ExecuteScalar<bool?>("SELECT enabled FROM olympus_room_youtube WHERE room_id = @id", new { id }) ?? false;
    });

    public void SetEnabled(uint roomId, bool enabled)
    {
        using (var connection = database.Connection()) {
            connection.Execute("INSERT INTO olympus_room_youtube (room_id, enabled) VALUES (@roomId, @enabled) ON DUPLICATE KEY UPDATE enabled = @enabled",
                new { roomId, enabled });
        }

        _enabled[roomId] = enabled;

        if (!enabled) {
            Stop(roomId);
        }
    }

    public RoomYouTubeBroadcast? Broadcast(uint roomId) => _broadcasts.GetValueOrDefault(roomId);

    public void Play(uint roomId, RoomYouTubeBroadcast broadcast) => _broadcasts[roomId] = broadcast;

    public void Stop(uint roomId)
    {
        _broadcasts.TryRemove(roomId, out _);
        _watchers.TryRemove(roomId, out _);
    }

    /// <summary>Takes the player off every room's viewers and returns the rooms they were watching.</summary>
    public IReadOnlyList<uint> Forget(int userId, uint exceptRoomId = 0) =>
        _watchers.Where(pair => pair.Key != exceptRoomId && pair.Value.TryRemove(userId, out _)).Select(pair => pair.Key).ToList();

    /// <summary>Returns true when the list changed. A player watches one room at a time.</summary>
    public bool SetWatching(uint roomId, int userId, bool watching)
    {
        if (watching) Forget(userId, roomId);

        var watchers = _watchers.GetOrAdd(roomId, _ => new());

        return watching ? watchers.TryAdd(userId, 0) : watchers.TryRemove(userId, out _);
    }

    /// <summary>Only players still in the room count, since leaving a room sends nothing.</summary>
    public IReadOnlyList<int> Watchers(Room room)
    {
        if (!_watchers.TryGetValue(room.RoomId, out var watchers)) {
            return [];
        }

        var present = room.GetRoomUserManager().GetRoomUsers().Where(user => !user.IsBot && !user.IsPet).Select(user => user.HabboId).ToHashSet();

        foreach (var id in watchers.Keys.Where(id => !present.Contains(id))) {
            watchers.TryRemove(id, out _);
        }

        return watchers.Keys.Order().ToList();
    }
}

public sealed class YouTubeRoomSettingsComposer(bool enabled) : IServerPacket
{
    public uint MessageId => Outgoing.YouTubeRoomSettings;

    public void Compose(IOutgoingPacket packet) => packet.WriteInteger(enabled ? 1 : 0);
}

public sealed class YouTubeRoomBroadcastComposer(RoomYouTubeBroadcast? broadcast) : IServerPacket
{
    public uint MessageId => Outgoing.YouTubeRoomBroadcast;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteString(broadcast?.VideoId ?? "");
        packet.WriteString(broadcast?.SenderName ?? "");
        packet.WriteInteger(broadcast?.Playlist.Count ?? 0);

        foreach (var videoId in broadcast?.Playlist ?? []) {
            packet.WriteString(videoId);
        }
    }
}

public sealed class YouTubeRoomWatchersComposer(IReadOnlyList<int> watchers) : IServerPacket
{
    public uint MessageId => Outgoing.YouTubeRoomWatchers;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(watchers.Count);

        foreach (var id in watchers) {
            packet.WriteInteger(id);
        }
    }
}

[PacketId(Incoming.YouTubeRoomSettings)]
public sealed class YouTubeRoomSettingsEvent(RoomYouTubeService youtube) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var enabled = packet.ReadInt() == 1;

        if (session.GetHabbo()?.CurrentRoom is not { } room || !room.CheckRights(session, true)) {
            return Task.CompletedTask;
        }

        var stopping = !enabled && youtube.Broadcast(room.RoomId) != null;

        youtube.SetEnabled(room.RoomId, enabled);
        room.SendPacket(new YouTubeRoomSettingsComposer(enabled));

        if (stopping) {
            room.SendPacket(new YouTubeRoomBroadcastComposer(null));
            room.SendPacket(new YouTubeRoomWatchersComposer([]));
        }

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.YouTubeRoomPlay)]
public sealed class YouTubeRoomPlayEvent(RoomYouTubeService youtube) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var videoId = packet.ReadString().Trim();
        var count = packet.ReadInt();
        var playlist = new List<string>();

        for (var i = 0; i < count && i < RoomYouTubeService.MaxPlaylist; i++) {
            var entry = packet.ReadString().Trim();

            if (RoomYouTubeService.IsVideoId(entry)) playlist.Add(entry);
        }

        if (session.GetHabbo() is not { CurrentRoom: { } room } habbo || !room.CheckRights(session, true) || !youtube.Enabled(room.RoomId)) {
            return Task.CompletedTask;
        }

        // An empty id stops the video for everyone.
        if (videoId.Length == 0) {
            youtube.Stop(room.RoomId);
            room.SendPacket(new YouTubeRoomBroadcastComposer(null));
            room.SendPacket(new YouTubeRoomWatchersComposer([]));

            return Task.CompletedTask;
        }

        if (!RoomYouTubeService.IsVideoId(videoId)) {
            return Task.CompletedTask;
        }

        var broadcast = new RoomYouTubeBroadcast(videoId, habbo.Username, playlist);

        youtube.Play(room.RoomId, broadcast);
        room.SendPacket(new YouTubeRoomBroadcastComposer(broadcast));

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.YouTubeRoomWatching)]
public sealed class YouTubeRoomWatchingEvent(RoomYouTubeService youtube) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var watching = packet.ReadInt() == 1;

        if (session.GetHabbo() is not { CurrentRoom: { } room } habbo || (watching && !youtube.Enabled(room.RoomId))) {
            return Task.CompletedTask;
        }

        if (youtube.SetWatching(room.RoomId, habbo.Id, watching)) {
            room.SendPacket(new YouTubeRoomWatchersComposer(youtube.Watchers(room)));
        }

        return Task.CompletedTask;
    }
}

/// <summary>A player who walks in learns whether the room has the player on, and catches up with what plays.</summary>
public sealed class RoomYouTubeEntry(RoomYouTubeService youtube, IRoomManager rooms) : IRoomEntryListener
{
    public void Entered(GameClient session, Room room)
    {
        if (session.GetHabbo() is { } habbo) {
            // The room they left shows one viewer less.
            foreach (var left in youtube.Forget(habbo.Id)) {
                if (rooms.TryGetRoom(left, out var previous)) previous.SendPacket(new YouTubeRoomWatchersComposer(youtube.Watchers(previous)));
            }
        }

        var enabled = youtube.Enabled(room.RoomId);

        session.Send(new YouTubeRoomSettingsComposer(enabled));

        if (enabled && youtube.Broadcast(room.RoomId) is { } broadcast) {
            session.Send(new YouTubeRoomBroadcastComposer(broadcast));
            session.Send(new YouTubeRoomWatchersComposer(youtube.Watchers(room)));
        }
    }
}
