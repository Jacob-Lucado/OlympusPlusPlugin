using System.Collections.Concurrent;
using Dapper;
using OlympusPlus.Database;
using OlympusPlus.Protocol;
using OlympusPlus.Shared;
using Plus.Communication.Attributes;
using Plus.Communication.Packets;
using Plus.Core.Settings;
using Plus.Database;
using Plus.HabboHotel.GameClients;
using Plus.HabboHotel.Rooms;
using Plus.HabboHotel.Users;

namespace OlympusPlus.Rooms;

public sealed class SoundboardTables : IOlympusTable
{
    public string Name => "olympus_soundboard";

    public string CreateStatement => """
        CREATE TABLE IF NOT EXISTS `olympus_soundboard_sounds` (
            `id` INT NOT NULL AUTO_INCREMENT,
            `name` VARCHAR(64) NOT NULL DEFAULT '',
            `url` VARCHAR(255) NOT NULL DEFAULT '',
            `classname` VARCHAR(64) NOT NULL DEFAULT '' COMMENT 'key in gamedata SoundData.json, used instead of url',
            `enabled` TINYINT(1) NOT NULL DEFAULT 1,
            `sort_order` INT NOT NULL DEFAULT 0,
            `min_rank` INT NOT NULL DEFAULT 0 COMMENT 'lowest security level that may play it',
            PRIMARY KEY (`id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

        CREATE TABLE IF NOT EXISTS `olympus_room_soundboard` (
            `room_id` INT UNSIGNED NOT NULL,
            `enabled` TINYINT(1) NOT NULL DEFAULT 0,
            PRIMARY KEY (`room_id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

        CREATE TABLE IF NOT EXISTS `olympus_soundboard_volume` (
            `user_id` INT NOT NULL,
            `volume` TINYINT UNSIGNED NOT NULL DEFAULT 100,
            PRIMARY KEY (`user_id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

        INSERT INTO `olympus_soundboard_sounds` (name, url, sort_order)
        SELECT name, url, sort_order FROM (
            SELECT 'Bell' AS name, 'sounds/soundboard/campanella.mp3' AS url, 1 AS sort_order UNION ALL
            SELECT 'Applause', 'sounds/soundboard/applauso.mp3', 2 UNION ALL
            SELECT 'Bong', 'sounds/soundboard/bong.ogg', 3 UNION ALL
            SELECT 'Click', 'sounds/soundboard/click.ogg', 4 UNION ALL
            SELECT 'Confirm', 'sounds/soundboard/confirmation.ogg', 5 UNION ALL
            SELECT 'Error', 'sounds/soundboard/error.ogg', 6 UNION ALL
            SELECT 'Glass', 'sounds/soundboard/glass.ogg', 7 UNION ALL
            SELECT 'Glitch', 'sounds/soundboard/glitch.ogg', 8 UNION ALL
            SELECT 'Open', 'sounds/soundboard/open.ogg', 9 UNION ALL
            SELECT 'Close', 'sounds/soundboard/close.ogg', 10 UNION ALL
            SELECT 'Pluck', 'sounds/soundboard/pluck.ogg', 11 UNION ALL
            SELECT 'Question', 'sounds/soundboard/question.ogg', 12 UNION ALL
            SELECT 'Select', 'sounds/soundboard/select.ogg', 13 UNION ALL
            SELECT 'Switch', 'sounds/soundboard/switch.ogg', 14 UNION ALL
            SELECT 'Tick', 'sounds/soundboard/tick.ogg', 15
        ) seed WHERE NOT EXISTS (SELECT 1 FROM `olympus_soundboard_sounds`)
        """;
}

public sealed record SoundboardSound(int Id, string Name, string Url, string Classname, bool Enabled, int SortOrder, int MinRank);

/// <summary>
/// Room sounds everyone in the room hears. The room owner turns the soundboard on; each player waits a short cooldown
/// between sounds. Staff keep the list of sounds.
/// </summary>
public sealed class SoundboardService(IDatabase database, ISettingsManager settings)
{
    public const int MaxSounds = 200;

    private readonly ConcurrentDictionary<uint, bool?> _rooms = new();
    private readonly ConcurrentDictionary<int, DateTimeOffset> _lastPlayed = new();
    private readonly Lock _sync = new();
    private IReadOnlyList<SoundboardSound>? _sounds;

    public int CooldownSeconds => int.TryParse(settings.GetOptionalValue("olympus.soundboard.cooldown_seconds"), out var value) ? Math.Clamp(value, 0, 3600) : 5;

    public IReadOnlyList<SoundboardSound> Sounds
    {
        get {
            lock (_sync) {
                if (_sounds != null) return _sounds;
            }

            using var connection = database.Connection();
            var loaded = connection.Query<SoundboardSound>(
                "SELECT id AS Id, name AS Name, url AS Url, classname AS Classname, enabled AS Enabled, sort_order AS SortOrder, min_rank AS MinRank " +
                "FROM olympus_soundboard_sounds ORDER BY sort_order, id").ToList();

            lock (_sync) {
                _sounds = loaded;
            }

            return loaded;
        }
    }

    public IEnumerable<SoundboardSound> PlayableBy(Habbo habbo) => Sounds.Where(sound => sound.Enabled && sound.MinRank <= habbo.Access.SecurityLevel);

    /// <summary>Rooms that never chose a setting follow olympus.soundboard.rooms_default (on unless set to 0).</summary>
    public bool DefaultEnabled => settings.GetOptionalValue("olympus.soundboard.rooms_default")?.Trim() != "0";

    public bool Enabled(uint roomId)
    {
        var chosen = _rooms.GetOrAdd(roomId, id =>
        {
            using var connection = database.Connection();

            return connection.ExecuteScalar<bool?>("SELECT enabled FROM olympus_room_soundboard WHERE room_id = @id", new { id });
        });

        return chosen ?? DefaultEnabled;
    }

    public void SetEnabled(uint roomId, bool enabled)
    {
        using var connection = database.Connection();
        connection.Execute("INSERT INTO olympus_room_soundboard (room_id, enabled) VALUES (@roomId, @enabled) ON DUPLICATE KEY UPDATE enabled = @enabled",
            new { roomId, enabled });
        _rooms[roomId] = enabled;
    }

    /// <summary>Returns the seconds left to wait, or 0 when the player may play now and the cooldown starts.</summary>
    public int TakeCooldown(int userId, DateTimeOffset now)
    {
        var cooldown = TimeSpan.FromSeconds(CooldownSeconds);

        if (_lastPlayed.TryGetValue(userId, out var last) && now - last < cooldown) {
            return (int)Math.Ceiling((cooldown - (now - last)).TotalSeconds);
        }

        _lastPlayed[userId] = now;

        return 0;
    }

    public void SaveVolume(int userId, int volume)
    {
        using var connection = database.Connection();
        connection.Execute("INSERT INTO olympus_soundboard_volume (user_id, volume) VALUES (@userId, @volume) ON DUPLICATE KEY UPDATE volume = @volume",
            new { userId, volume = Math.Clamp(volume, 0, 100) });
    }

    /// <summary>Saves a sound and returns the result code the editor shows, with the sound's id.</summary>
    public (int Code, int Id) Upsert(int id, string name, string url, int minRank, bool enabled, string classname)
    {
        name = name.Trim();
        url = url.Trim();
        classname = classname.Trim().ToLowerInvariant();

        if (name.Length is 0 or > 64) return (SoundboardResult.InvalidName, id);
        if (url.Length > 255 || classname.Length > 64 || (url.Length == 0 && classname.Length == 0) || !SafeUrl(url)) return (SoundboardResult.InvalidUrl, id);
        if (minRank is < 0 or > 100) return (SoundboardResult.InvalidRank, id);

        using var connection = database.Connection();
        var values = new { id, name, url, classname, enabled, minRank };

        if (id > 0) {
            if (connection.Execute("UPDATE olympus_soundboard_sounds SET name = @name, url = @url, classname = @classname, enabled = @enabled, min_rank = @minRank WHERE id = @id",
                    values) == 0 && connection.ExecuteScalar<int>("SELECT COUNT(*) FROM olympus_soundboard_sounds WHERE id = @id", values) == 0) {
                return (SoundboardResult.NotFound, id);
            }
        }
        else {
            if (connection.ExecuteScalar<int>("SELECT COUNT(*) FROM olympus_soundboard_sounds") >= MaxSounds) return (SoundboardResult.CatalogFull, 0);

            id = connection.ExecuteScalar<int>(
                "INSERT INTO olympus_soundboard_sounds (name, url, classname, enabled, min_rank, sort_order) " +
                "SELECT @name, @url, @classname, @enabled, @minRank, COALESCE(MAX(sort_order), 0) + 1 FROM olympus_soundboard_sounds; SELECT LAST_INSERT_ID();", values);
        }

        Reload();

        return (SoundboardResult.Success, id);
    }

    public int Reorder(IReadOnlyList<int> ids)
    {
        var known = Sounds.Select(sound => sound.Id).ToHashSet();

        if (ids.Count != known.Count || ids.Distinct().Count() != ids.Count || !ids.All(known.Contains)) {
            return SoundboardResult.InvalidOrder;
        }

        using var connection = database.Connection();

        for (var order = 0; order < ids.Count; order++) {
            connection.Execute("UPDATE olympus_soundboard_sounds SET sort_order = @order WHERE id = @id", new { order = order + 1, id = ids[order] });
        }

        Reload();

        return SoundboardResult.Success;
    }

    private void Reload()
    {
        lock (_sync) {
            _sounds = null;
        }
    }

    /// <summary>A sound file lives on the hotel's own files or on a plain https address.</summary>
    private static bool SafeUrl(string url) =>
        url.Length == 0 || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
        (!url.Contains("://") && !url.StartsWith("//") && !url.Contains("..") && !url.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase));
}

public static class SoundboardResult
{
    public const int Success = 0;
    public const int Forbidden = 1;
    public const int InvalidName = 2;
    public const int InvalidUrl = 3;
    public const int InvalidRank = 4;
    public const int InvalidOrder = 5;
    public const int NotFound = 6;
    public const int CatalogFull = 8;

    public const int OperationUpsert = 1;
    public const int OperationReorder = 2;
}

public sealed class SoundboardSettingsComposer(bool enabled, int cooldownSeconds, IReadOnlyList<SoundboardSound> sounds) : IServerPacket
{
    public uint MessageId => Outgoing.SoundboardSettings;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteBoolean(enabled);
        packet.WriteInteger(cooldownSeconds);
        packet.WriteInteger(sounds.Count);

        foreach (var sound in sounds) {
            packet.WriteInteger(sound.Id);
            packet.WriteString(sound.Name);
            packet.WriteString(sound.Url);
        }

        foreach (var sound in sounds) {
            packet.WriteString(sound.Classname);
        }
    }
}

public sealed class SoundboardPlayComposer(SoundboardSound sound, Habbo actor, int roomIndex) : IServerPacket
{
    public uint MessageId => Outgoing.SoundboardPlay;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(sound.Id);
        packet.WriteString(sound.Url);
        packet.WriteString(sound.Name);
        packet.WriteInteger(actor.Id);
        packet.WriteInteger(roomIndex);
        packet.WriteString(actor.Username);
        packet.WriteString(sound.Classname);
    }
}

public sealed class SoundboardPlayDeniedComposer(int reason, int remainingSeconds) : IServerPacket
{
    public const int Cooldown = 1;
    public const int RoomDisabled = 2;
    public const int Unavailable = 3;

    public uint MessageId => Outgoing.SoundboardPlayDenied;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(reason);
        packet.WriteInteger(remainingSeconds);
    }
}

public sealed class SoundboardCatalogComposer(IReadOnlyList<SoundboardSound> sounds) : IServerPacket
{
    public uint MessageId => Outgoing.SoundboardCatalog;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(sounds.Count);

        foreach (var sound in sounds) {
            packet.WriteInteger(sound.Id);
            packet.WriteString(sound.Name);
            packet.WriteString(sound.Url);
            packet.WriteBoolean(sound.Enabled);
            packet.WriteInteger(sound.SortOrder);
            packet.WriteInteger(sound.MinRank);
        }

        foreach (var sound in sounds) {
            packet.WriteString(sound.Classname);
        }
    }
}

public sealed class SoundboardCatalogResultComposer(int operation, int code, int soundId) : IServerPacket
{
    public uint MessageId => Outgoing.SoundboardCatalogResult;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(operation);
        packet.WriteInteger(code);
        packet.WriteInteger(soundId);
    }
}

internal static class SoundboardPackets
{
    public static SoundboardSettingsComposer Settings(SoundboardService soundboard, Habbo habbo, Room room) =>
        new(soundboard.Enabled(room.RoomId), soundboard.CooldownSeconds, soundboard.PlayableBy(habbo).ToList());
}

[PacketId(Incoming.SoundboardRequestSettings)]
public sealed class SoundboardRequestSettingsEvent(SoundboardService soundboard) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        if (session.GetHabbo() is { CurrentRoom: { } room } habbo) {
            session.Send(SoundboardPackets.Settings(soundboard, habbo, room));
        }

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.SoundboardSetEnabled)]
public sealed class SoundboardSetEnabledEvent(SoundboardService soundboard) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var enabled = packet.ReadInt() == 1;

        if (session.GetHabbo()?.CurrentRoom is not { } room || !room.CheckRights(session, true)) {
            return Task.CompletedTask;
        }

        soundboard.SetEnabled(room.RoomId, enabled);

        // Each player gets the sounds their own rank may play.
        foreach (var client in room.GetRoomUserManager().GetRoomUsers().Select(user => user.GetClient()).OfType<GameClient>()) {
            if (client.GetHabbo() is { } other) client.Send(SoundboardPackets.Settings(soundboard, other, room));
        }

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.SoundboardPlay)]
public sealed class SoundboardPlayEvent(SoundboardService soundboard, TimeProvider time) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var soundId = packet.ReadInt();

        if (session.GetHabbo() is not { CurrentRoom: { } room } habbo || room.GetRoomUserManager().GetRoomUserByHabbo(habbo.Id) is not { } user) {
            return Task.CompletedTask;
        }

        if (!soundboard.Enabled(room.RoomId)) {
            session.Send(new SoundboardPlayDeniedComposer(SoundboardPlayDeniedComposer.RoomDisabled, 0));

            return Task.CompletedTask;
        }

        if (soundboard.PlayableBy(habbo).FirstOrDefault(sound => sound.Id == soundId) is not { } sound) {
            session.Send(new SoundboardPlayDeniedComposer(SoundboardPlayDeniedComposer.Unavailable, 0));

            return Task.CompletedTask;
        }

        var wait = soundboard.TakeCooldown(habbo.Id, time.GetUtcNow());

        if (wait > 0) {
            session.Send(new SoundboardPlayDeniedComposer(SoundboardPlayDeniedComposer.Cooldown, wait));

            return Task.CompletedTask;
        }

        room.SendPacket(new SoundboardPlayComposer(sound, habbo, user.VirtualId));

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.SoundboardSaveVolume)]
public sealed class SoundboardSaveVolumeEvent(SoundboardService soundboard) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var volume = packet.ReadInt();

        if (session.GetHabbo() is { } habbo) soundboard.SaveVolume(habbo.Id, volume);

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.SoundboardCatalogRequest)]
public sealed class SoundboardCatalogRequestEvent(SoundboardService soundboard) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        if (session.GetHabbo()?.Access.Can(OlympusPermissions.SoundboardManage) == true) {
            session.Send(new SoundboardCatalogComposer(soundboard.Sounds));
        }

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.SoundboardCatalogUpsert)]
public sealed class SoundboardCatalogUpsertEvent(SoundboardService soundboard) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var id = packet.ReadInt();
        var name = packet.ReadString();
        var url = packet.ReadString();
        var minRank = packet.ReadInt();
        var enabled = packet.ReadBool();
        var classname = packet.HasDataRemaining() ? packet.ReadString() : "";

        if (session.GetHabbo()?.Access.Can(OlympusPermissions.SoundboardManage) != true) {
            session.Send(new SoundboardCatalogResultComposer(SoundboardResult.OperationUpsert, SoundboardResult.Forbidden, id));

            return Task.CompletedTask;
        }

        var (code, soundId) = soundboard.Upsert(id, name, url, minRank, enabled, classname);

        session.Send(new SoundboardCatalogResultComposer(SoundboardResult.OperationUpsert, code, soundId));

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.SoundboardCatalogReorder)]
public sealed class SoundboardCatalogReorderEvent(SoundboardService soundboard) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var count = packet.ReadInt();
        var ids = new List<int>();

        for (var i = 0; i < count && i < SoundboardService.MaxSounds; i++) ids.Add(packet.ReadInt());

        if (session.GetHabbo()?.Access.Can(OlympusPermissions.SoundboardManage) != true) {
            session.Send(new SoundboardCatalogResultComposer(SoundboardResult.OperationReorder, SoundboardResult.Forbidden, 0));

            return Task.CompletedTask;
        }

        session.Send(new SoundboardCatalogResultComposer(SoundboardResult.OperationReorder, count > SoundboardService.MaxSounds ? SoundboardResult.InvalidOrder : soundboard.Reorder(ids), 0));

        return Task.CompletedTask;
    }
}

/// <summary>A player who walks in learns whether the room has the soundboard on.</summary>
public sealed class SoundboardEntry(SoundboardService soundboard) : IRoomEntryListener
{
    public void Entered(GameClient session, Room room)
    {
        if (session.GetHabbo() is { } habbo) session.Send(SoundboardPackets.Settings(soundboard, habbo, room));
    }
}
