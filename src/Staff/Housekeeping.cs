using System.Security.Cryptography;
using Dapper;
using OlympusPlus.Database;
using OlympusPlus.Protocol;
using Plus.Communication.Attributes;
using Plus.Communication.Packets;
using Plus.Communication.Packets.Outgoing.Moderation;
using Plus.Core;
using Plus.Database;
using Plus.HabboHotel.GameClients;
using Plus.HabboHotel.Moderation;
using Plus.HabboHotel.Permissions;
using Plus.HabboHotel.Rooms;
using Plus.HabboHotel.Subscriptions;
using Plus.HabboHotel.Users;
using Plus.HabboHotel.Users.Grants;

namespace OlympusPlus.Staff;

public sealed class HousekeepingLogTable : IOlympusTable
{
    public string Name => "olympus_housekeeping_log";

    public string CreateStatement => """
        CREATE TABLE IF NOT EXISTS `olympus_housekeeping_log` (
            `id` INT NOT NULL AUTO_INCREMENT,
            `created_at` INT NOT NULL,
            `actor_id` INT NOT NULL,
            `actor_name` VARCHAR(64) NOT NULL DEFAULT '',
            `target_type` VARCHAR(16) NOT NULL DEFAULT '',
            `target_id` INT NOT NULL DEFAULT 0,
            `target_label` VARCHAR(100) NOT NULL DEFAULT '',
            `action` VARCHAR(40) NOT NULL,
            `detail` VARCHAR(255) NOT NULL DEFAULT '',
            `success` TINYINT(1) NOT NULL DEFAULT 0,
            PRIMARY KEY (`id`),
            KEY `created_at` (`created_at`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4
        """;
}

public sealed class HousekeepingStatsTable : IOlympusTable
{
    public string Name => "olympus_housekeeping_stats";

    public string CreateStatement => """
        CREATE TABLE IF NOT EXISTS `olympus_housekeeping_stats` (
            `name` VARCHAR(32) NOT NULL,
            `value` INT NOT NULL DEFAULT 0,
            PRIMARY KEY (`name`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4
        """;
}

public sealed record HousekeepingUser
{
    public int Id { get; init; }
    public string Username { get; init; } = "";
    public string Motto { get; init; } = "";
    public string Look { get; init; } = "";
    public int Credits { get; init; }
    public int Duckets { get; init; }
    public int Diamonds { get; init; }
    public bool Online { get; init; }
    public int LastOnline { get; init; }
    public string Mail { get; init; } = "";
    public string IpLast { get; init; } = "";
    public double TimeMuted { get; init; }
    public int RankId { get; init; }
    public string RankName { get; init; } = "";
    public bool Banned { get; init; }
    public bool TradeLocked { get; init; }
}

public sealed record HousekeepingRoom
{
    public int Id { get; init; }
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public int OwnerId { get; init; }
    public string OwnerName { get; init; } = "";
    public int UsersNow { get; init; }
    public int UsersMax { get; init; }
    public string State { get; init; } = "open";
    public bool Muted { get; init; }
    public string RoomType { get; init; } = "private";
}

public sealed record HousekeepingLogEntry
{
    public int Id { get; init; }
    public int CreatedAt { get; init; }
    public int ActorId { get; init; }
    public string ActorName { get; init; } = "";
    public string TargetType { get; init; } = "";
    public int TargetId { get; init; }
    public string TargetLabel { get; init; } = "";
    public string Action { get; init; } = "";
    public string Detail { get; init; } = "";
    public bool Success { get; init; }
}

public readonly record struct HousekeepingResult(bool Ok, string Message, int LogId = 0)
{
    public static HousekeepingResult Fail(string message) => new(false, message);
}

/// <summary>
/// The housekeeping panel on PlusEMU: every action goes through the emulator's own bans, mutes, roles, rooms and grants,
/// and each one is written to a log staff can read back.
/// </summary>
public sealed class HousekeepingService(
    IDatabase database,
    IAccessControl access,
    IGameClientManager clients,
    IRoomManager rooms,
    IRoomDeletionService roomDeletion,
    IModerationManager moderation,
    ITradingLockService tradeLocks,
    IUserMaintenanceService maintenance,
    IWebFurniService furni,
    IClubMembershipService club,
    IServerUptime uptime,
    TimeProvider time)
{
    // A ban needs an end date, so a permanent one ends in a hundred years.
    private static readonly TimeSpan PermanentBan = TimeSpan.FromDays(36500);

    private readonly Lock _peakLock = new();
    private int _peakToday;
    private DateOnly _peakDay;
    private int _peakAllTime = -1;

    private int Now => (int)time.GetUtcNow().ToUnixTimeSeconds();

    // ---------------------------------------------------------------- lookups

    public async Task<HousekeepingUser?> FindUser(int userId, string? username = null)
    {
        using var connection = database.Connection();

        var row = await connection.QueryFirstOrDefaultAsync<HousekeepingUser>("""
            SELECT u.id AS Id, u.username AS Username, COALESCE(u.motto, '') AS Motto, COALESCE(u.look, '') AS Look,
                u.credits AS Credits, u.online = '1' AS Online, CAST(COALESCE(u.last_online, 0) AS SIGNED) AS LastOnline,
                COALESCE(u.mail, '') AS Mail, COALESCE(u.ip_last, '') AS IpLast, COALESCE(u.time_muted, 0) AS TimeMuted,
                COALESCE((SELECT amount FROM user_currencies WHERE user_id = u.id AND type = 0), 0) AS Duckets,
                COALESCE((SELECT amount FROM user_currencies WHERE user_id = u.id AND type = 5), 0) AS Diamonds
            FROM users u WHERE (@username IS NULL AND u.id = @userId) OR u.username = @username LIMIT 1
            """, new { userId, username });

        if (row == null) return null;

        var role = access.Resolve(row.Id).PrimaryRole;
        var habbo = clients.GetClientByUserId(row.Id)?.GetHabbo();

        row = row with {
            RankId = role?.Id ?? 0,
            RankName = role?.Name ?? "",
            Banned = moderation.IsBanned(ModerationBanType.Username, row.Username, out _),
            TradeLocked = habbo != null && tradeLocks.IsLocked(habbo)
        };

        if (habbo == null) return row;

        return row with {
            Online = true,
            Motto = habbo.Motto,
            Look = habbo.Look,
            Credits = habbo.Credits,
            Duckets = habbo.Duckets,
            Diamonds = habbo.Diamonds,
            TimeMuted = habbo.TimeMuted
        };
    }

    public async Task<HousekeepingRoom?> FindRoom(int roomId)
    {
        using var connection = database.Connection();

        var row = await connection.QueryFirstOrDefaultAsync<HousekeepingRoom>(RoomSelect + " WHERE r.id = @roomId", new { roomId });

        return row == null ? null : WithLiveState(row);
    }

    public async Task<List<HousekeepingRoom>> SearchRooms(string query, bool exact, int limit)
    {
        query = query.Trim();
        limit = Math.Clamp(limit, 1, 100);

        if (query.Length == 0) return [];

        using var connection = database.Connection();

        var sql = exact
            ? RoomSelect + " WHERE r.caption = @query OR r.id = @id OR u.username = @query ORDER BY r.id LIMIT @limit"
            : RoomSelect + " WHERE r.caption LIKE @like ORDER BY r.users_now DESC, r.id LIMIT @limit";
        var found = await connection.QueryAsync<HousekeepingRoom>(sql, new {
            query,
            like = "%" + query.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%",
            id = int.TryParse(query, out var id) ? id : -1,
            limit
        });

        return found.Select(WithLiveState).ToList();
    }

    private const string RoomSelect = """
        SELECT r.id AS Id, COALESCE(r.caption, '') AS Name, COALESCE(r.description, '') AS Description, r.owner AS OwnerId,
            COALESCE(u.username, '') AS OwnerName, r.users_now AS UsersNow, r.users_max AS UsersMax, r.state AS State,
            r.roomtype AS RoomType
        FROM rooms r LEFT JOIN users u ON u.id = r.owner
        """;

    private HousekeepingRoom WithLiveState(HousekeepingRoom row)
    {
        if (!rooms.TryGetRoom((uint)row.Id, out var room)) return row with { UsersNow = 0 };

        return row with {
            UsersNow = room.UserCount,
            Muted = room.RoomMuted,
            State = room.Access == RoomAccess.Open ? "open" : "locked"
        };
    }

    public async Task<(int Online, int Users, int ActiveRooms, int Rooms, int PeakToday, int PeakAllTime, int Tickets, int Sanctions, int Uptime)> Dashboard()
    {
        var online = clients.GetClients.Count(client => client.GetHabbo() != null);
        var (peakToday, peakAllTime) = await TrackPeak(online);

        using var connection = database.Connection();

        var totals = await connection.QueryFirstAsync<(long Users, long Rooms, long Sanctions)>("""
            SELECT (SELECT COUNT(*) FROM users), (SELECT COUNT(*) FROM rooms),
                (SELECT COUNT(*) FROM bans WHERE added_date > UTC_TIMESTAMP() - INTERVAL 1 DAY)
            """);

        return (online, (int)totals.Users, rooms.GetRooms().Count, (int)totals.Rooms, peakToday, peakAllTime,
            moderation.GetTickets.Count(ticket => !ticket.Answered), (int)totals.Sanctions, (int)uptime.Elapsed.TotalSeconds);
    }

    private async Task<(int Today, int AllTime)> TrackPeak(int online)
    {
        bool save;

        if (_peakAllTime < 0) {
            using var connection = database.Connection();

            var stored = await connection.ExecuteScalarAsync<int?>("SELECT value FROM olympus_housekeeping_stats WHERE name = 'peak_online'") ?? 0;

            lock (_peakLock) {
                _peakAllTime = Math.Max(_peakAllTime, stored);
            }
        }

        int today, allTime;

        lock (_peakLock) {
            var day = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);

            if (day != _peakDay) {
                _peakDay = day;
                _peakToday = 0;
            }

            _peakToday = Math.Max(_peakToday, online);
            save = online > _peakAllTime;
            _peakAllTime = Math.Max(_peakAllTime, online);
            today = _peakToday;
            allTime = _peakAllTime;
        }

        if (save) {
            using var connection = database.Connection();

            await connection.ExecuteAsync("""
                INSERT INTO olympus_housekeeping_stats (name, value) VALUES ('peak_online', @allTime)
                ON DUPLICATE KEY UPDATE value = GREATEST(value, VALUES(value))
                """, new { allTime });
        }

        return (today, allTime);
    }

    public async Task<List<HousekeepingLogEntry>> Log(int limit)
    {
        using var connection = database.Connection();

        var rows = await connection.QueryAsync<HousekeepingLogEntry>("""
            SELECT id AS Id, created_at AS CreatedAt, actor_id AS ActorId, actor_name AS ActorName, target_type AS TargetType,
                target_id AS TargetId, target_label AS TargetLabel, action AS Action, detail AS Detail, success AS Success
            FROM olympus_housekeeping_log ORDER BY id DESC LIMIT @limit
            """, new { limit = Math.Clamp(limit, 1, 200) });

        return rows.ToList();
    }

    public async Task<int> Record(Habbo actor, string targetType, int targetId, string targetLabel, string action, string detail, bool success)
    {
        using var connection = database.Connection();

        return await connection.ExecuteScalarAsync<int>("""
            INSERT INTO olympus_housekeeping_log (created_at, actor_id, actor_name, target_type, target_id, target_label, action, detail, success)
            VALUES (@now, @actorId, @actorName, @targetType, @targetId, @targetLabel, @action, @detail, @success);
            SELECT LAST_INSERT_ID();
            """, new {
                now = Now,
                actorId = actor.Id,
                actorName = actor.Username,
                targetType,
                targetId,
                targetLabel = Clip(targetLabel, 100),
                action,
                detail = Clip(detail, 255),
                success
            });
    }

    private static string Clip(string value, int length) => value.Length > length ? value[..length] : value;

    // ---------------------------------------------------------------- user actions

    /// <summary>Loads the target and checks the actor may act on them: a staff member never acts on someone who outranks them.</summary>
    private async Task<(HousekeepingUser? User, string Error)> Target(Habbo actor, int userId)
    {
        var user = await FindUser(userId);

        if (user == null) return (null, "That user does not exist.");
        if (user.Id != actor.Id && access.Outranks(user.Id, actor.Id)) return (null, "You cannot act on a user who outranks you.");

        return (user, "");
    }

    public async Task<HousekeepingResult> Ban(Habbo actor, int userId, string reason, int hours)
    {
        var (user, error) = await Target(actor, userId);

        if (user == null) return HousekeepingResult.Fail(error);
        if (user.Id == actor.Id) return HousekeepingResult.Fail("You cannot ban yourself.");

        reason = string.IsNullOrWhiteSpace(reason) ? "No reason given." : reason.Trim();

        var expires = time.GetUtcNow() + (hours > 0 ? TimeSpan.FromHours(Math.Min(hours, 24 * 36500)) : PermanentBan);

        await moderation.BanUser(actor.Username, ModerationBanType.Username, user.Username, reason, expires);
        clients.GetClientByUserId(user.Id)?.Disconnect();

        return new HousekeepingResult(true, hours > 0 ? $"{user.Username} is banned for {hours} hours." : $"{user.Username} is banned permanently.");
    }

    public async Task<HousekeepingResult> Unban(Habbo actor, int userId)
    {
        var user = await FindUser(userId);

        if (user == null) return HousekeepingResult.Fail("That user does not exist.");

        using var connection = database.Connection();

        var removed = await connection.ExecuteAsync("DELETE FROM bans WHERE bantype = 'user' AND value = @username", new { username = user.Username });

        moderation.ReCacheBans();

        return removed > 0 ? new HousekeepingResult(true, $"{user.Username} is no longer banned.") : HousekeepingResult.Fail($"{user.Username} is not banned.");
    }

    public async Task<HousekeepingResult> Mute(Habbo actor, int userId, string reason, int minutes)
    {
        var (user, error) = await Target(actor, userId);

        if (user == null) return HousekeepingResult.Fail(error);

        var seconds = Math.Max(0, minutes) * 60.0;

        // A mute longer than ten minutes needs the mute limit override, as with :mute.
        if (seconds > 600 && !actor.Access.Can(PermissionKeys.ModerationMuteLimitOverride)) seconds = 600;

        using (var connection = database.Connection()) {
            await connection.ExecuteAsync("UPDATE users SET time_muted = @seconds WHERE id = @id LIMIT 1", new { seconds, id = user.Id });
        }

        if (clients.GetClientByUserId(user.Id) is { } target && target.GetHabbo() is { } habbo) {
            habbo.TimeMuted = seconds;

            if (seconds > 0) target.SendNotification(string.IsNullOrWhiteSpace(reason) ? $"A moderator muted you for {seconds / 60:0} minutes." : $"A moderator muted you for {seconds / 60:0} minutes: {reason.Trim()}");
        }

        return new HousekeepingResult(true, seconds > 0 ? $"{user.Username} is muted for {seconds / 60:0} minutes." : $"{user.Username} is no longer muted.");
    }

    public async Task<HousekeepingResult> Kick(Habbo actor, int userId, string reason)
    {
        var (user, error) = await Target(actor, userId);

        if (user == null) return HousekeepingResult.Fail(error);
        if (clients.GetClientByUserId(user.Id) is not { } target || target.GetHabbo() is not { } habbo) return HousekeepingResult.Fail($"{user.Username} is not online.");
        if (habbo.CurrentRoom is not { } room) return HousekeepingResult.Fail($"{user.Username} is not in a room.");

        room.GetRoomUserManager().RemoveUserFromRoom(target, true);

        if (!string.IsNullOrWhiteSpace(reason)) target.SendNotification($"A moderator removed you from the room: {reason.Trim()}");

        return new HousekeepingResult(true, $"{user.Username} was removed from {room.Name}.");
    }

    public async Task<HousekeepingResult> Disconnect(Habbo actor, int userId)
    {
        var (user, error) = await Target(actor, userId);

        if (user == null) return HousekeepingResult.Fail(error);
        if (clients.GetClientByUserId(user.Id) is not { } target) return HousekeepingResult.Fail($"{user.Username} is not online.");

        target.Disconnect();

        return new HousekeepingResult(true, $"{user.Username} was disconnected.");
    }

    public async Task<HousekeepingResult> SetRank(Habbo actor, int userId, int roleId)
    {
        var (user, error) = await Target(actor, userId);

        if (user == null) return HousekeepingResult.Fail(error);
        if (!access.TryGetRole(roleId, out var role)) return HousekeepingResult.Fail("That role does not exist.");

        // AssignRole refuses a role above the actor's own, and writes PlusEMU's role audit row.
        return access.AssignRole(actor, user.Id, roleId)
            ? new HousekeepingResult(true, $"{user.Username} now has the {role.Name} role.")
            : HousekeepingResult.Fail($"You cannot give the {role.Name} role.");
    }

    public async Task<HousekeepingResult> TradeLock(Habbo actor, int userId, int hours)
    {
        var (user, error) = await Target(actor, userId);

        if (user == null) return HousekeepingResult.Fail(error);

        if (hours <= 0) {
            tradeLocks.Clear(user.Id);

            return new HousekeepingResult(true, $"{user.Username} can trade again.");
        }

        var until = tradeLocks.Set(user.Id, TimeSpan.FromHours(Math.Min(hours, 24 * 3650)));

        return new HousekeepingResult(true, $"{user.Username} cannot trade until {until:yyyy-MM-dd HH:mm} UTC.");
    }

    public async Task<HousekeepingResult> ResetPassword(Habbo actor, int userId)
    {
        var (user, error) = await Target(actor, userId);

        if (user == null) return HousekeepingResult.Fail(error);
        if (user.Id == actor.Id) return HousekeepingResult.Fail("Change your own password on the website.");

        var password = NewPassword();
        // The website checks passwords with PHP's password_verify, which reads the 2y bcrypt prefix.
        var hash = BCrypt.Net.BCrypt.HashPassword(password, BCrypt.Net.BCrypt.GenerateSalt(12, 'y'));

        using (var connection = database.Connection()) {
            // A new credential generation signs out every session and launcher token the old password made.
            await connection.ExecuteAsync("""
                UPDATE users SET password = @hash, credential_generation = credential_generation + 1,
                    auth_ticket = NULL, auth_ticket_expires_at = NULL WHERE id = @id LIMIT 1
                """, new { hash, id = user.Id });
        }

        clients.GetClientByUserId(user.Id)?.Disconnect();

        return new HousekeepingResult(true, password);
    }

    private static string NewPassword()
    {
        const string letters = "abcdefghjkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";

        return string.Create(12, letters, (span, set) => {
            for (var i = 0; i < span.Length; i++) span[i] = set[RandomNumberGenerator.GetInt32(set.Length)];
        });
    }

    public async Task<HousekeepingResult> GiveCurrency(Habbo actor, int userId, string currency, int amount)
    {
        var user = await FindUser(userId);

        if (user == null) return HousekeepingResult.Fail("That user does not exist.");
        if (amount == 0 || Math.Abs(amount) > 1_000_000) return HousekeepingResult.Fail("Choose an amount between 1 and 1,000,000.");

        var outcome = amount > 0 ? await maintenance.GiveCurrency(user.Id, currency, amount) : await maintenance.TakeCurrency(user.Id, currency, -amount);

        return outcome.Code == GrantOutcome.Ok
            ? new HousekeepingResult(true, $"{(amount > 0 ? "Gave" : "Took")} {Math.Abs(amount)} {currency} {(amount > 0 ? "to" : "from")} {user.Username}.")
            : HousekeepingResult.Fail(outcome.Code == GrantOutcome.InsufficientBalance ? $"{user.Username} does not have that many {currency}." : $"The {currency} could not be changed ({outcome.Code}).");
    }

    public async Task<HousekeepingResult> GrantItem(Habbo actor, int userId, int baseId, int quantity)
    {
        var user = await FindUser(userId);

        if (user == null) return HousekeepingResult.Fail("That user does not exist.");
        if (quantity is < 1 or > 100) return HousekeepingResult.Fail("Choose between 1 and 100 items.");

        var outcome = await furni.Deliver(user.Id, Guid.NewGuid().ToString("N"), baseId, quantity);

        return outcome.Code switch {
            GrantOutcome.Ok => new HousekeepingResult(true, $"Gave {quantity} of furni {baseId} to {user.Username}."),
            GrantOutcome.UnknownFurniture => HousekeepingResult.Fail($"No furni has the id {baseId}."),
            GrantOutcome.FurnitureNotGrantable => HousekeepingResult.Fail($"Furni {baseId} cannot be given."),
            _ => HousekeepingResult.Fail($"The furni could not be given ({outcome.Code}).")
        };
    }

    public async Task<HousekeepingResult> SetClub(Habbo actor, int userId, int days)
    {
        var user = await FindUser(userId);

        if (user == null) return HousekeepingResult.Fail("That user does not exist.");

        var expiry = club.Grant(actor.Id, user.Id, days);

        if (expiry == null) return HousekeepingResult.Fail("HC could not be changed.");

        return new HousekeepingResult(true, days > 0 ? $"{user.Username} has HC until {expiry:yyyy-MM-dd}." : $"{user.Username} no longer has HC.");
    }

    // ---------------------------------------------------------------- room actions

    public async Task<HousekeepingResult> SetRoomOpen(int roomId, bool open)
    {
        var room = await FindRoom(roomId);

        if (room == null) return HousekeepingResult.Fail("That room does not exist.");

        using (var connection = database.Connection()) {
            await connection.ExecuteAsync("UPDATE rooms SET state = @state WHERE id = @roomId LIMIT 1", new { state = open ? "open" : "locked", roomId });
        }

        if (rooms.TryGetRoom((uint)roomId, out var live)) live.Access = open ? RoomAccess.Open : RoomAccess.Doorbell;

        return new HousekeepingResult(true, open ? $"{room.Name} is open." : $"{room.Name} now asks for the doorbell.");
    }

    public async Task<HousekeepingResult> MuteRoom(int roomId, int minutes)
    {
        var room = await FindRoom(roomId);

        if (room == null) return HousekeepingResult.Fail("That room does not exist.");
        if (!rooms.TryGetRoom((uint)roomId, out var live)) return HousekeepingResult.Fail($"{room.Name} has nobody in it.");

        live.RoomMuted = minutes > 0;

        if (minutes > 0) {
            // The mute lifts by itself, unless a later action changed it first.
            _ = Task.Delay(TimeSpan.FromMinutes(Math.Min(minutes, 24 * 60))).ContinueWith(_ => {
                if (rooms.TryGetRoom((uint)roomId, out var current) && ReferenceEquals(current, live)) current.RoomMuted = false;
            }, TaskScheduler.Default);
        }

        return new HousekeepingResult(true, minutes > 0 ? $"{room.Name} is muted for {minutes} minutes." : $"{room.Name} is no longer muted.");
    }

    public async Task<HousekeepingResult> KickAll(Habbo actor, int roomId)
    {
        var room = await FindRoom(roomId);

        if (room == null) return HousekeepingResult.Fail("That room does not exist.");
        if (!rooms.TryGetRoom((uint)roomId, out var live)) return HousekeepingResult.Fail($"{room.Name} has nobody in it.");

        var kicked = 0;

        foreach (var user in live.GetRoomUserManager().GetRoomUsers().ToList()) {
            if (user.IsBot || user.GetClient() is not { } client || client.GetHabbo() is not { } habbo) continue;
            if (habbo.Id != actor.Id && access.Outranks(habbo.Id, actor.Id)) continue;

            live.GetRoomUserManager().RemoveUserFromRoom(client, true);
            kicked++;
        }

        return new HousekeepingResult(true, $"Removed {kicked} {(kicked == 1 ? "player" : "players")} from {room.Name}.");
    }

    public async Task<HousekeepingResult> TransferRoom(int roomId, int newOwnerId)
    {
        var room = await FindRoom(roomId);

        if (room == null) return HousekeepingResult.Fail("That room does not exist.");

        var owner = await FindUser(newOwnerId);

        if (owner == null) return HousekeepingResult.Fail("The new owner does not exist.");
        if (owner.Id == room.OwnerId) return HousekeepingResult.Fail($"{owner.Username} already owns {room.Name}.");

        using (var connection = database.Connection()) {
            await connection.ExecuteAsync("UPDATE rooms SET owner = @owner WHERE id = @roomId LIMIT 1", new { owner = owner.Id, roomId });
        }

        // The room reloads with its new owner the next time someone enters.
        if (rooms.TryGetRoom((uint)roomId, out _)) rooms.UnloadRoom((uint)roomId);

        return new HousekeepingResult(true, $"{room.Name} now belongs to {owner.Username}.");
    }

    public async Task<HousekeepingResult> DeleteRoom(int roomId)
    {
        var room = await FindRoom(roomId);

        if (room == null) return HousekeepingResult.Fail("That room does not exist.");
        if (!rooms.TryLoadRoom((uint)roomId, out var live)) return HousekeepingResult.Fail($"{room.Name} could not be loaded.");

        // Furni goes back to its owners' inventories first, as when an owner deletes a room.
        roomDeletion.Delete(live);

        return new HousekeepingResult(true, $"{room.Name} was deleted.");
    }

    public HousekeepingResult Alert(Habbo actor, string message)
    {
        message = message.Trim();

        if (message.Length == 0) return HousekeepingResult.Fail("Write a message first.");
        if (message.Length > 1000) return HousekeepingResult.Fail("That message is too long.");

        clients.SendPacket(new BroadcastMessageAlertComposer($"{message}\r\n- {actor.Username}"));

        return new HousekeepingResult(true, "The alert was sent to everyone online.");
    }
}

// ---------------------------------------------------------------- packets

public sealed class HousekeepingUserDetailComposer(HousekeepingUser? user) : IServerPacket
{
    public uint MessageId => Outgoing.HousekeepingUserDetail;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteBoolean(user != null);

        if (user == null) return;

        packet.WriteInteger(user.Id);
        packet.WriteString(user.Username);
        packet.WriteString(user.Motto);
        packet.WriteString(user.Look);
        packet.WriteInteger(user.RankId);
        packet.WriteString(user.RankName);
        packet.WriteBoolean(user.Online);
        packet.WriteInteger(user.LastOnline);
        packet.WriteInteger(user.Credits);
        packet.WriteInteger(user.Duckets);
        packet.WriteInteger(user.Diamonds);
        packet.WriteString(user.Mail);
        packet.WriteString(user.IpLast);
        packet.WriteBoolean(user.Banned);
        packet.WriteBoolean(user.TimeMuted > 0);
        packet.WriteBoolean(user.TradeLocked);
    }
}

internal static class HousekeepingRoomWriter
{
    public static void Write(IOutgoingPacket packet, HousekeepingRoom room)
    {
        packet.WriteInteger(room.Id);
        packet.WriteString(room.Name);
        packet.WriteString(room.Description);
        packet.WriteInteger(room.OwnerId);
        packet.WriteString(room.OwnerName);
        packet.WriteInteger(room.UsersNow);
        packet.WriteInteger(room.UsersMax);
        packet.WriteBoolean(room.State != "open");
        packet.WriteBoolean(room.Muted);
        packet.WriteBoolean(room.RoomType == "public");
        // PlusEMU does not store when a room was made.
        packet.WriteInteger(0);
    }
}

public sealed class HousekeepingRoomDetailComposer(HousekeepingRoom? room) : IServerPacket
{
    public uint MessageId => Outgoing.HousekeepingRoomDetail;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteBoolean(room != null);

        if (room != null) HousekeepingRoomWriter.Write(packet, room);
    }
}

public sealed class HousekeepingRoomListComposer(IReadOnlyList<HousekeepingRoom> list) : IServerPacket
{
    public uint MessageId => Outgoing.HousekeepingRoomList;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(list.Count);

        foreach (var room in list) HousekeepingRoomWriter.Write(packet, room);
    }
}

public sealed class HousekeepingDashboardComposer((int Online, int Users, int ActiveRooms, int Rooms, int PeakToday, int PeakAllTime, int Tickets, int Sanctions, int Uptime) stats) : IServerPacket
{
    public uint MessageId => Outgoing.HousekeepingDashboard;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(stats.Online);
        packet.WriteInteger(stats.Users);
        packet.WriteInteger(stats.ActiveRooms);
        packet.WriteInteger(stats.Rooms);
        packet.WriteInteger(stats.PeakToday);
        packet.WriteInteger(stats.PeakAllTime);
        packet.WriteInteger(stats.Tickets);
        packet.WriteInteger(stats.Sanctions);
        packet.WriteInteger(stats.Uptime);
        packet.WriteString("PlusEMU");
    }
}

public sealed class HousekeepingActionLogComposer(IReadOnlyList<HousekeepingLogEntry> entries) : IServerPacket
{
    public uint MessageId => Outgoing.HousekeepingActionLog;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(entries.Count);

        foreach (var entry in entries) {
            packet.WriteInteger(entry.Id);
            packet.WriteInteger(entry.CreatedAt);
            packet.WriteInteger(entry.ActorId);
            packet.WriteString(entry.ActorName);
            packet.WriteString(entry.TargetType);
            packet.WriteInteger(entry.TargetId);
            packet.WriteString(entry.TargetLabel);
            packet.WriteString(entry.Action);
            packet.WriteString(entry.Detail);
            packet.WriteBoolean(entry.Success);
        }
    }
}

public sealed class HousekeepingActionResultComposer(string actionKey, bool ok, int actionId, string message) : IServerPacket
{
    public uint MessageId => Outgoing.HousekeepingActionResult;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteString(actionKey);
        packet.WriteBoolean(ok);
        packet.WriteInteger(actionId);
        packet.WriteString(message);
    }
}

/// <summary>Runs one housekeeping action: checks the permission, logs it and answers with its result.</summary>
public abstract class HousekeepingActionEvent(HousekeepingService housekeeping) : IPacketEvent
{
    protected HousekeepingService Housekeeping => housekeeping;

    public abstract Task Parse(GameClient session, IIncomingPacket packet);

    protected async Task Run(GameClient session, string actionKey, string permission, string targetType, int targetId, string targetLabel, string detail, Func<Habbo, Task<HousekeepingResult>> action)
    {
        if (session.GetHabbo() is not { } habbo) return;

        if (!habbo.Access.Can(permission)) {
            session.Send(new HousekeepingActionResultComposer(actionKey, false, 0, "You do not have the permission for that."));
            return;
        }

        var result = await action(habbo);
        // A reset password goes back to the staff member only, never into the log.
        var logged = actionKey == "user.reset_password" && result.Ok ? "" : result.Message;
        var logId = await housekeeping.Record(habbo, targetType, targetId, targetLabel, actionKey, string.IsNullOrEmpty(detail) ? logged : $"{detail} - {logged}", result.Ok);

        session.Send(new HousekeepingActionResultComposer(actionKey, result.Ok, logId, result.Message));
    }
}

[PacketId(Incoming.HousekeepingFindUserByName)]
public sealed class HousekeepingFindUserByNameEvent(HousekeepingService housekeeping) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var username = packet.ReadString().Trim();

        if (session.GetHabbo() is not { } habbo || !habbo.Access.Can(PermissionKeys.ModerationTool)) return;

        session.Send(new HousekeepingUserDetailComposer(username.Length == 0 ? null : await housekeeping.FindUser(0, username)));
    }
}

[PacketId(Incoming.HousekeepingFindUserById)]
public sealed class HousekeepingFindUserByIdEvent(HousekeepingService housekeeping) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var userId = packet.ReadInt();

        if (session.GetHabbo() is not { } habbo || !habbo.Access.Can(PermissionKeys.ModerationTool)) return;

        session.Send(new HousekeepingUserDetailComposer(await housekeeping.FindUser(userId)));
    }
}

[PacketId(Incoming.HousekeepingFindRoomById)]
public sealed class HousekeepingFindRoomByIdEvent(HousekeepingService housekeeping) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var roomId = packet.ReadInt();

        if (session.GetHabbo() is not { } habbo || !habbo.Access.Can(PermissionKeys.ModerationTool)) return;

        session.Send(new HousekeepingRoomDetailComposer(await housekeeping.FindRoom(roomId)));
    }
}

[PacketId(Incoming.HousekeepingSearchRooms)]
public sealed class HousekeepingSearchRoomsEvent(HousekeepingService housekeeping) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var query = packet.ReadString();
        var exact = packet.ReadBool();
        var limit = packet.ReadInt();

        if (session.GetHabbo() is not { } habbo || !habbo.Access.Can(PermissionKeys.ModerationTool)) return;

        session.Send(new HousekeepingRoomListComposer(await housekeeping.SearchRooms(query, exact, limit)));
    }
}

[PacketId(Incoming.HousekeepingGetDashboard)]
public sealed class HousekeepingGetDashboardEvent(HousekeepingService housekeeping) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        if (session.GetHabbo() is not { } habbo || !habbo.Access.Can(PermissionKeys.ModerationTool)) return;

        session.Send(new HousekeepingDashboardComposer(await housekeeping.Dashboard()));
    }
}

[PacketId(Incoming.HousekeepingListActionLog)]
public sealed class HousekeepingListActionLogEvent(HousekeepingService housekeeping) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var limit = packet.ReadInt();

        if (session.GetHabbo() is not { } habbo || !habbo.Access.Can(PermissionKeys.ModerationTool)) return;

        session.Send(new HousekeepingActionLogComposer(await housekeeping.Log(limit)));
    }
}

[PacketId(Incoming.HousekeepingBanUser)]
public sealed class HousekeepingBanUserEvent(HousekeepingService housekeeping) : HousekeepingActionEvent(housekeeping)
{
    public override Task Parse(GameClient session, IIncomingPacket packet)
    {
        var userId = packet.ReadInt();
        var reason = packet.ReadString();
        var hours = packet.ReadInt();

        return Run(session, "user.ban", PermissionKeys.ModerationBan, "user", userId, $"#{userId}", reason, habbo => Housekeeping.Ban(habbo, userId, reason, hours));
    }
}

[PacketId(Incoming.HousekeepingUnbanUser)]
public sealed class HousekeepingUnbanUserEvent(HousekeepingService housekeeping) : HousekeepingActionEvent(housekeeping)
{
    public override Task Parse(GameClient session, IIncomingPacket packet)
    {
        var userId = packet.ReadInt();

        return Run(session, "user.unban", PermissionKeys.ModerationBan, "user", userId, $"#{userId}", "", habbo => Housekeeping.Unban(habbo, userId));
    }
}

[PacketId(Incoming.HousekeepingMuteUser)]
public sealed class HousekeepingMuteUserEvent(HousekeepingService housekeeping) : HousekeepingActionEvent(housekeeping)
{
    public override Task Parse(GameClient session, IIncomingPacket packet)
    {
        var userId = packet.ReadInt();
        var reason = packet.ReadString();
        var minutes = packet.ReadInt();

        return Run(session, "user.mute", PermissionKeys.ModerationMute, "user", userId, $"#{userId}", reason, habbo => Housekeeping.Mute(habbo, userId, reason, minutes));
    }
}

[PacketId(Incoming.HousekeepingKickUser)]
public sealed class HousekeepingKickUserEvent(HousekeepingService housekeeping) : HousekeepingActionEvent(housekeeping)
{
    public override Task Parse(GameClient session, IIncomingPacket packet)
    {
        var userId = packet.ReadInt();
        var reason = packet.ReadString();

        return Run(session, "user.kick", PermissionKeys.ModerationKickAny, "user", userId, $"#{userId}", reason, habbo => Housekeeping.Kick(habbo, userId, reason));
    }
}

[PacketId(Incoming.HousekeepingForceDisconnectUser)]
public sealed class HousekeepingForceDisconnectUserEvent(HousekeepingService housekeeping) : HousekeepingActionEvent(housekeeping)
{
    public override Task Parse(GameClient session, IIncomingPacket packet)
    {
        var userId = packet.ReadInt();
        var reason = packet.ReadString();

        return Run(session, "user.disconnect", PermissionKeys.ModerationDisconnectAny, "user", userId, $"#{userId}", reason, habbo => Housekeeping.Disconnect(habbo, userId));
    }
}

[PacketId(Incoming.HousekeepingSetUserRank)]
public sealed class HousekeepingSetUserRankEvent(HousekeepingService housekeeping) : HousekeepingActionEvent(housekeeping)
{
    public override Task Parse(GameClient session, IIncomingPacket packet)
    {
        var userId = packet.ReadInt();
        var roleId = packet.ReadInt();

        return Run(session, "user.set_rank", PermissionKeys.HousekeepingRolesManage, "user", userId, $"#{userId}", $"role {roleId}", habbo => Housekeeping.SetRank(habbo, userId, roleId));
    }
}

[PacketId(Incoming.HousekeepingTradeLockUser)]
public sealed class HousekeepingTradeLockUserEvent(HousekeepingService housekeeping) : HousekeepingActionEvent(housekeeping)
{
    public override Task Parse(GameClient session, IIncomingPacket packet)
    {
        var userId = packet.ReadInt();
        var hours = packet.ReadInt();
        var reason = packet.ReadString();

        return Run(session, "user.trade_lock", PermissionKeys.ModerationTradeLockAny, "user", userId, $"#{userId}", reason, habbo => Housekeeping.TradeLock(habbo, userId, hours));
    }
}

[PacketId(Incoming.HousekeepingResetUserPassword)]
public sealed class HousekeepingResetUserPasswordEvent(HousekeepingService housekeeping) : HousekeepingActionEvent(housekeeping)
{
    public override Task Parse(GameClient session, IIncomingPacket packet)
    {
        var userId = packet.ReadInt();

        return Run(session, "user.reset_password", PermissionKeys.HousekeepingRolesManage, "user", userId, $"#{userId}", "", habbo => Housekeeping.ResetPassword(habbo, userId));
    }
}

[PacketId(Incoming.HousekeepingRoomState)]
public sealed class HousekeepingRoomStateEvent(HousekeepingService housekeeping) : HousekeepingActionEvent(housekeeping)
{
    public override Task Parse(GameClient session, IIncomingPacket packet)
    {
        var roomId = packet.ReadInt();
        var open = packet.ReadBool();

        return Run(session, open ? "room.open" : "room.close", PermissionKeys.RoomOwnerAny, "room", roomId, $"#{roomId}", "", _ => Housekeeping.SetRoomOpen(roomId, open));
    }
}

[PacketId(Incoming.HousekeepingMuteRoom)]
public sealed class HousekeepingMuteRoomEvent(HousekeepingService housekeeping) : HousekeepingActionEvent(housekeeping)
{
    public override Task Parse(GameClient session, IIncomingPacket packet)
    {
        var roomId = packet.ReadInt();
        var minutes = packet.ReadInt();

        return Run(session, "room.mute", PermissionKeys.CommandRoommute, "room", roomId, $"#{roomId}", $"{minutes} minutes", _ => Housekeeping.MuteRoom(roomId, minutes));
    }
}

[PacketId(Incoming.HousekeepingKickAllFromRoom)]
public sealed class HousekeepingKickAllFromRoomEvent(HousekeepingService housekeeping) : HousekeepingActionEvent(housekeeping)
{
    public override Task Parse(GameClient session, IIncomingPacket packet)
    {
        var roomId = packet.ReadInt();

        return Run(session, "room.kick_all", PermissionKeys.CommandRoomkick, "room", roomId, $"#{roomId}", "", habbo => Housekeeping.KickAll(habbo, roomId));
    }
}

[PacketId(Incoming.HousekeepingTransferRoomOwnership)]
public sealed class HousekeepingTransferRoomOwnershipEvent(HousekeepingService housekeeping) : HousekeepingActionEvent(housekeeping)
{
    public override Task Parse(GameClient session, IIncomingPacket packet)
    {
        var roomId = packet.ReadInt();
        var ownerId = packet.ReadInt();

        return Run(session, "room.transfer", PermissionKeys.RoomOwnerAny, "room", roomId, $"#{roomId}", $"to #{ownerId}", _ => Housekeeping.TransferRoom(roomId, ownerId));
    }
}

[PacketId(Incoming.HousekeepingDeleteRoom)]
public sealed class HousekeepingDeleteRoomEvent(HousekeepingService housekeeping) : HousekeepingActionEvent(housekeeping)
{
    public override Task Parse(GameClient session, IIncomingPacket packet)
    {
        var roomId = packet.ReadInt();

        return Run(session, "room.delete", PermissionKeys.RoomDeleteAny, "room", roomId, $"#{roomId}", "", _ => Housekeeping.DeleteRoom(roomId));
    }
}

[PacketId(Incoming.HousekeepingGiveCredits)]
public sealed class HousekeepingGiveCreditsEvent(HousekeepingService housekeeping) : HousekeepingActionEvent(housekeeping)
{
    public override Task Parse(GameClient session, IIncomingPacket packet)
    {
        var userId = packet.ReadInt();
        var amount = packet.ReadInt();

        return Run(session, "user.give_credits", PermissionKeys.CommandGiveCoins, "user", userId, $"#{userId}", $"{amount} credits", habbo => Housekeeping.GiveCurrency(habbo, userId, "credits", amount));
    }
}

[PacketId(Incoming.HousekeepingGiveCurrency)]
public sealed class HousekeepingGiveCurrencyEvent(HousekeepingService housekeeping) : HousekeepingActionEvent(housekeeping)
{
    public override Task Parse(GameClient session, IIncomingPacket packet)
    {
        var userId = packet.ReadInt();
        var type = packet.ReadInt();
        var amount = packet.ReadInt();
        var key = $"user.give_currency_{type}";

        var (currency, permission) = type switch {
            0 => ("duckets", PermissionKeys.CommandGivePixels),
            5 => ("diamonds", PermissionKeys.CommandGiveDiamonds),
            _ => ("", "")
        };

        if (currency.Length == 0) {
            session.Send(new HousekeepingActionResultComposer(key, false, 0, "That currency cannot be given here."));
            return Task.CompletedTask;
        }

        return Run(session, key, permission, "user", userId, $"#{userId}", $"{amount} {currency}", habbo => Housekeeping.GiveCurrency(habbo, userId, currency, amount));
    }
}

[PacketId(Incoming.HousekeepingGrantItem)]
public sealed class HousekeepingGrantItemEvent(HousekeepingService housekeeping) : HousekeepingActionEvent(housekeeping)
{
    public override Task Parse(GameClient session, IIncomingPacket packet)
    {
        var userId = packet.ReadInt();
        var baseId = packet.ReadInt();
        var quantity = packet.ReadInt();

        return Run(session, "user.grant_item", PermissionKeys.CommandGive, "user", userId, $"#{userId}", $"{quantity} x furni {baseId}", habbo => Housekeeping.GrantItem(habbo, userId, baseId, quantity));
    }
}

[PacketId(Incoming.HousekeepingSetHcSubscription)]
public sealed class HousekeepingSetHcSubscriptionEvent(HousekeepingService housekeeping) : HousekeepingActionEvent(housekeeping)
{
    public override Task Parse(GameClient session, IIncomingPacket packet)
    {
        var userId = packet.ReadInt();
        var days = packet.ReadInt();

        return Run(session, "user.set_hc", PermissionKeys.CommandGive, "user", userId, $"#{userId}", $"{days} days", habbo => Housekeeping.SetClub(habbo, userId, days));
    }
}

[PacketId(Incoming.HousekeepingSendHotelAlert)]
public sealed class HousekeepingSendHotelAlertEvent(HousekeepingService housekeeping) : HousekeepingActionEvent(housekeeping)
{
    public override Task Parse(GameClient session, IIncomingPacket packet)
    {
        var message = packet.ReadString();

        return Run(session, "hotel.alert", PermissionKeys.CommandHa, "hotel", 0, "Hotel", message, habbo => Task.FromResult(Housekeeping.Alert(habbo, message)));
    }
}
