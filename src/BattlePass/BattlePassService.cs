using System.Collections.Concurrent;
using Dapper;
using Microsoft.Extensions.Logging;
using OlympusPlus.Shared;
using Plus.Core.Settings;
using Plus.Database;
using Plus.HabboHotel.Items;
using Plus.HabboHotel.Permissions;
using Plus.HabboHotel.Users;
using Plus.HabboHotel.Users.Grants;

namespace OlympusPlus.BattlePass;

public sealed record BattlePassLevel(int Goal, int Points);

public sealed record BattlePassTier(int Id, int Level, bool Premium, int XpRequired, string RewardType, int Amount, int PointsType, string Data);

public sealed record BattlePassTask(int Id, string Type, string Title, string Description, IReadOnlyList<BattlePassLevel> Levels)
{
    public int Cap => Levels.Count == 0 ? 0 : Levels[^1].Goal;

    public int Xp(int progress) => Levels.Where(level => progress >= level.Goal).Sum(level => level.Points);

    public int Reached(int progress) => Levels.Count(level => progress >= level.Goal);
}

public sealed record BattlePassSeason(int Id, string Name, string Description, int StartsAt, int EndsAt, IReadOnlyList<BattlePassTier> Tiers, IReadOnlyList<BattlePassTask> Tasks)
{
    public bool RunsAt(int now) => StartsAt <= now && now < EndsAt;
}

public sealed record BattlePassUserState(int LoginDays, int OnlineMinutes, IReadOnlyDictionary<int, int> Progress, IReadOnlySet<(int Level, bool Premium)> Claimed);

/// <summary>
/// Seasons of rewards on two tracks. Players earn XP from task levels, from every day they log in and from time spent
/// online; a reward is claimable once the XP reaches it, and the premium track needs Habbo Club.
/// </summary>
public sealed class BattlePassService(IDatabase database, ISettingsManager settings, HotelClock clock, IItemDataManager items, IUserMaintenanceService currencies,
    IUserGrantService grants, IWebFurniService furni, ILogger<BattlePassService> logger)
{
    public const int MaxTiers = 200;
    public const int MaxTasks = 40;
    public const int MaxTaskLevels = 10;
    public const int MaxNumber = 1_000_000;
    public const int MaxFurniAmount = 50;
    public const int NameLength = 64;
    public const int TextLength = 255;

    public static readonly HashSet<string> RewardTypes = ["credits", "pixels", "points", "badge", "furni"];

    public static readonly HashSet<string> TaskTypes =
        ["visit_rooms", "chat", "dance", "wave", "respect", "purchase", "login_days", "online_time", "add_friend", "trade", "photo", "vote_room", "achievement"];

    private readonly Lock _sync = new();
    private IReadOnlyList<BattlePassSeason> _seasons = [];
    private readonly ConcurrentDictionary<int, DateTimeOffset> _onlineSince = new();
    private readonly ConcurrentDictionary<int, HashSet<int>> _visitedRooms = new();

    public IReadOnlyList<BattlePassSeason> Seasons { get { lock (_sync) { return _seasons; } } }

    public int XpPerLogin => Setting("battlepass.xp_per_login", 50);
    public int XpPerHour => Setting("battlepass.xp_per_hour", 30);

    /// <summary>The running season. When seasons overlap, the one that started last wins.</summary>
    public BattlePassSeason? Active()
    {
        var now = clock.NowSeconds();

        return Seasons.Where(season => season.RunsAt(now)).MaxBy(season => (season.StartsAt, season.Id));
    }

    public void Reload()
    {
        using var connection = database.Connection();
        var seasons = connection.Query<SeasonRow>(
            "SELECT id AS Id, name AS Name, description AS Description, starts_at AS StartsAt, ends_at AS EndsAt FROM olympus_battlepass_seasons ORDER BY starts_at, id").ToList();
        var tiers = connection.Query<TierRow>(
            "SELECT id AS Id, season_id AS SeasonId, level AS Level, premium AS Premium, xp_required AS XpRequired, reward_type AS RewardType, amount AS Amount, " +
            "points_type AS PointsType, data AS Data FROM olympus_battlepass_tiers ORDER BY level, premium").ToLookup(row => row.SeasonId);
        var tasks = connection.Query<TaskRow>(
            "SELECT id AS Id, season_id AS SeasonId, type AS Type, title AS Title, description AS Description, levels AS Levels FROM olympus_battlepass_tasks ORDER BY sort_order, id")
            .ToLookup(row => row.SeasonId);

        var loaded = seasons.Select(season => new BattlePassSeason(season.Id, season.Name, season.Description, season.StartsAt, season.EndsAt,
            tiers[season.Id].Select(row => new BattlePassTier(row.Id, row.Level, row.Premium, row.XpRequired, row.RewardType, row.Amount, row.PointsType, row.Data)).ToList(),
            tasks[season.Id].Select(row => new BattlePassTask(row.Id, row.Type, row.Title, row.Description, ParseLevels(row.Levels))).ToList())).ToList();

        lock (_sync) {
            _seasons = loaded;
        }
    }

    public static bool IsPremium(Habbo habbo) => UserRightsSnapshot.Capture(habbo.Access).ClubLevel > 0;

    // ---------------------------------------------------------------- online time and login days

    public void LoggedIn(int userId)
    {
        _onlineSince[userId] = DateTimeOffset.FromUnixTimeSeconds(clock.NowSeconds());
        _visitedRooms.TryRemove(userId, out _);
        Touch(userId);
    }

    public void LoggedOut(int userId)
    {
        Touch(userId);
        _onlineSince.TryRemove(userId, out _);
        _visitedRooms.TryRemove(userId, out _);
    }

    /// <summary>
    /// Saves the online time since the last save and counts today as a login day. Only time inside the running season
    /// counts, so a season that starts while a player is online counts from its start.
    /// </summary>
    public void Touch(int userId)
    {
        if (Active() is not { } season) {
            return;
        }

        var now = clock.NowSeconds();
        var seconds = 0;

        if (_onlineSince.TryGetValue(userId, out var since)) {
            var from = Math.Max((int)since.ToUnixTimeSeconds(), season.StartsAt);
            seconds = Math.Max(0, Math.Min(now, season.EndsAt) - from);
            _onlineSince[userId] = DateTimeOffset.FromUnixTimeSeconds(now);
        }

        var today = Today();

        using var connection = database.Connection();
        connection.Execute(
            """
            INSERT INTO olympus_battlepass_users (user_id, season_id, login_days, last_login_day, online_seconds) VALUES (@userId, @seasonId, 1, @today, @seconds)
            ON DUPLICATE KEY UPDATE
                login_days = login_days + IF(last_login_day = @today, 0, 1),
                last_login_day = @today,
                online_seconds = LEAST(online_seconds + @seconds, 2000000000)
            """,
            new { userId, seasonId = season.Id, today, seconds });
    }

    // ---------------------------------------------------------------- tasks

    /// <summary>Returns true when the player reached a new task level, so an open window can be refreshed.</summary>
    public bool Count(int userId, string taskType, int amount = 1)
    {
        if (amount < 1 || Active() is not { } season) {
            return false;
        }

        var tasks = season.Tasks.Where(task => task.Type == taskType && task.Cap > 0).ToList();

        if (tasks.Count == 0) {
            return false;
        }

        using var connection = database.Connection();
        var reached = false;

        foreach (var task in tasks) {
            var before = connection.ExecuteScalar<int?>("SELECT progress FROM olympus_battlepass_progress WHERE user_id = @userId AND task_id = @Id", new { userId, task.Id }) ?? 0;

            if (before >= task.Cap) {
                continue;
            }

            var after = (int)Math.Min((long)before + amount, task.Cap);
            connection.Execute(
                """
                INSERT INTO olympus_battlepass_progress (user_id, task_id, progress) VALUES (@userId, @Id, @after)
                ON DUPLICATE KEY UPDATE progress = LEAST(progress + @amount, @Cap)
                """,
                new { userId, task.Id, after, amount = Math.Min(amount, MaxNumber), task.Cap });

            reached |= task.Reached(after) > task.Reached(before);
        }

        return reached;
    }

    /// <summary>Different rooms count once each per session.</summary>
    public bool CountRoomVisit(int userId, int roomId)
    {
        var visited = _visitedRooms.GetOrAdd(userId, _ => []);

        lock (visited) {
            if (!visited.Add(roomId)) {
                return false;
            }
        }

        return Count(userId, "visit_rooms");
    }

    // ---------------------------------------------------------------- state

    public BattlePassUserState State(int userId, BattlePassSeason season)
    {
        using var connection = database.Connection();
        var user = connection.QueryFirstOrDefault<UserRow>(
            "SELECT login_days AS LoginDays, online_seconds AS OnlineSeconds FROM olympus_battlepass_users WHERE user_id = @userId AND season_id = @Id",
            new { userId, season.Id });
        var ids = season.Tasks.Select(task => task.Id).ToList();
        var progress = ids.Count == 0
            ? new Dictionary<int, int>()
            : connection.Query<(int TaskId, int Progress)>("SELECT task_id, progress FROM olympus_battlepass_progress WHERE user_id = @userId AND task_id IN @ids", new { userId, ids })
                .ToDictionary(row => row.TaskId, row => row.Progress);
        var claimed = connection.Query<(int Level, bool Premium)>(
            "SELECT level, premium FROM olympus_battlepass_claims WHERE user_id = @userId AND season_id = @Id", new { userId, season.Id }).ToHashSet();

        return new(user?.LoginDays ?? 0, (user?.OnlineSeconds ?? 0) / 60, progress, claimed);
    }

    /// <summary>The progress of a task. Login days and online time come from the player's season row.</summary>
    public static int Progress(BattlePassTask task, BattlePassUserState state) => Math.Min(task.Cap, task.Type switch
    {
        "login_days" => state.LoginDays,
        "online_time" => state.OnlineMinutes,
        _ => state.Progress.GetValueOrDefault(task.Id)
    });

    public int Xp(BattlePassSeason season, BattlePassUserState state)
    {
        var xp = (long)state.LoginDays * Math.Max(0, XpPerLogin) + (long)state.OnlineMinutes * Math.Max(0, XpPerHour) / 60;
        xp += season.Tasks.Sum(task => (long)task.Xp(Progress(task, state)));

        return (int)Math.Min(xp, int.MaxValue);
    }

    // ---------------------------------------------------------------- claims

    public async Task<bool> Claim(Habbo habbo, int level, bool premium)
    {
        if (Active() is not { } season || season.Tiers.FirstOrDefault(tier => tier.Level == level && tier.Premium == premium) is not { } tier) {
            return false;
        }

        if (premium && !IsPremium(habbo)) {
            return false;
        }

        Touch(habbo.Id);

        if (Xp(season, State(habbo.Id, season)) < tier.XpRequired) {
            return false;
        }

        // The claim row is the lock: only the request that stores it pays the reward.
        using (var connection = database.Connection()) {
            var stored = connection.Execute(
                "INSERT IGNORE INTO olympus_battlepass_claims (user_id, season_id, level, premium, claimed_at) VALUES (@userId, @seasonId, @level, @premium, @now)",
                new { userId = habbo.Id, seasonId = season.Id, level, premium, now = clock.NowSeconds() });

            if (stored != 1) {
                return false;
            }
        }

        await Pay(habbo.Id, tier);

        return true;
    }

    private async Task Pay(int userId, BattlePassTier tier)
    {
        var amount = Math.Clamp(tier.Amount, 0, MaxNumber);
        var reason = $"battle pass level {tier.Level}";

        switch (tier.RewardType) {
            case "credits" when amount > 0:
                Log(await currencies.GiveCurrency(userId, "credits", amount), reason);

                break;
            case "pixels" when amount > 0:
                Log(await currencies.GiveCurrency(userId, "duckets", amount), reason);

                break;
            case "points" when amount > 0 && Rewards.CurrencyName(tier.PointsType) is { } currency:
                Log(await currencies.GiveCurrency(userId, currency, amount), reason);

                break;
            case "badge" when tier.Data.Length > 0:
                Log(await grants.GiveBadge(userId, tier.Data), reason);

                break;
            case "furni" when Furni(tier.Data) is { } definition:
                for (var left = Math.Clamp(amount, 1, MaxFurniAmount); left > 0; left -= WebFurniService.MaxAmount) {
                    Log(await furni.Deliver(userId, null, (int)definition.Id, Math.Min(left, WebFurniService.MaxAmount)), reason);
                }

                break;
        }
    }

    /// <summary>A furni reward names the furniture by its name, or by its id.</summary>
    public ItemDefinition? Furni(string data)
    {
        var text = data.Trim();

        if (uint.TryParse(text, out var id) && items.Items.TryGetValue(id, out var byId)) {
            return byId;
        }

        return text.Length > 0 ? items.GetItemByName(text) : null;
    }

    // ---------------------------------------------------------------- editor

    public int SaveSeason(int id, string name, string description, int startsAt, int endsAt)
    {
        name = name.Trim();
        description = description.Trim();

        if (name.Length is 0 or > NameLength || description.Length > TextLength || startsAt <= 0 || endsAt <= startsAt) {
            return 0;
        }

        using var connection = database.Connection();
        var values = new { id, name, description, startsAt, endsAt };

        if (id > 0) {
            if (connection.Execute("UPDATE olympus_battlepass_seasons SET name = @name, description = @description, starts_at = @startsAt, ends_at = @endsAt WHERE id = @id", values) != 1 &&
                !SeasonExists(connection, id)) {
                return 0;
            }
        }
        else {
            id = connection.ExecuteScalar<int>(
                "INSERT INTO olympus_battlepass_seasons (name, description, starts_at, ends_at) VALUES (@name, @description, @startsAt, @endsAt); SELECT LAST_INSERT_ID();", values);
        }

        Reload();

        return id;
    }

    /// <summary>The editor sends the season's whole list: a reward left out is removed. Nothing is saved when one is invalid.</summary>
    public bool SaveTiers(int seasonId, IReadOnlyList<BattlePassTier> tiers)
    {
        if (tiers.Count > MaxTiers || tiers.Select(tier => (tier.Level, tier.Premium)).Distinct().Count() != tiers.Count) {
            return false;
        }

        var cleaned = new List<BattlePassTier>(tiers.Count);

        foreach (var tier in tiers) {
            var data = tier.Data.Trim();
            var named = tier.RewardType is "badge" or "furni";

            if (!RewardTypes.Contains(tier.RewardType) || tier.Level < 1 || tier.Level > MaxNumber || tier.XpRequired is < 0 or > MaxNumber || tier.Amount > MaxNumber ||
                data.Length > NameLength || (named && data.Length == 0) || (!named && tier.Amount < 1) ||
                (tier.RewardType == "furni" && (tier.Amount > MaxFurniAmount || Furni(data) is null)) ||
                (tier.RewardType == "points" && Rewards.CurrencyName(tier.PointsType) is null)) {
                return false;
            }

            cleaned.Add(tier with { Data = named ? data : "", Amount = tier.RewardType == "badge" ? 1 : tier.Amount });
        }

        using var connection = database.Connection();

        if (!SeasonExists(connection, seasonId)) {
            return false;
        }

        connection.Open();
        using var transaction = connection.BeginTransaction();

        // Freed slots first, so a reward can move to a level another one leaves in the same save.
        var kept = cleaned.Where(tier => tier.Id > 0).Select(tier => tier.Id).ToList();
        connection.Execute("DELETE FROM olympus_battlepass_tiers WHERE season_id = @seasonId AND id NOT IN @kept", new { seasonId, kept = kept.Count == 0 ? [0] : kept }, transaction);
        connection.Execute("UPDATE olympus_battlepass_tiers SET level = -id WHERE season_id = @seasonId", new { seasonId }, transaction);

        foreach (var tier in cleaned) {
            var values = new { seasonId, tier.Id, tier.Level, tier.Premium, tier.XpRequired, tier.RewardType, tier.Amount, tier.PointsType, tier.Data };

            if (tier.Id > 0 && connection.Execute(
                    "UPDATE olympus_battlepass_tiers SET level = @Level, premium = @Premium, xp_required = @XpRequired, reward_type = @RewardType, amount = @Amount, " +
                    "points_type = @PointsType, data = @Data WHERE id = @Id AND season_id = @seasonId", values, transaction) == 1) {
                continue;
            }

            connection.Execute(
                "INSERT INTO olympus_battlepass_tiers (season_id, level, premium, xp_required, reward_type, amount, points_type, data) " +
                "VALUES (@seasonId, @Level, @Premium, @XpRequired, @RewardType, @Amount, @PointsType, @Data)", values, transaction);
        }

        connection.Execute("DELETE FROM olympus_battlepass_tiers WHERE season_id = @seasonId AND level < 0", new { seasonId }, transaction);

        // A claim belongs to its slot: once no reward sits there, the claim goes too.
        var slots = cleaned.Select(tier => (tier.Level, tier.Premium)).ToHashSet();
        var claimed = connection.Query<(int Level, bool Premium)>(
            "SELECT DISTINCT level, premium FROM olympus_battlepass_claims WHERE season_id = @seasonId", new { seasonId }, transaction);

        foreach (var (level, premium) in claimed.Where(slot => !slots.Contains(slot)).ToList()) {
            connection.Execute("DELETE FROM olympus_battlepass_claims WHERE season_id = @seasonId AND level = @level AND premium = @premium",
                new { seasonId, level, premium }, transaction);
        }

        transaction.Commit();
        Reload();

        return true;
    }

    /// <summary>The editor sends the season's whole list in order: a task left out is removed, with its progress.</summary>
    public bool SaveTasks(int seasonId, IReadOnlyList<BattlePassTask> tasks)
    {
        if (tasks.Count > MaxTasks) {
            return false;
        }

        var cleaned = new List<BattlePassTask>(tasks.Count);

        foreach (var task in tasks) {
            var title = task.Title.Trim();
            var description = task.Description.Trim();
            var goals = task.Levels.Select(level => level.Goal).ToList();

            if (!TaskTypes.Contains(task.Type) || title.Length is 0 or > NameLength || description.Length > TextLength || task.Levels.Count is 0 or > MaxTaskLevels ||
                goals.Any(goal => goal is < 1 or > MaxNumber) || goals.Distinct().Count() != goals.Count || task.Levels.Any(level => level.Points is < 0 or > MaxNumber)) {
                return false;
            }

            cleaned.Add(task with { Title = title, Description = description, Levels = task.Levels.OrderBy(level => level.Goal).ToList() });
        }

        using var connection = database.Connection();

        if (!SeasonExists(connection, seasonId)) {
            return false;
        }

        connection.Open();
        using var transaction = connection.BeginTransaction();
        var kept = new List<int>();

        for (var order = 0; order < cleaned.Count; order++) {
            var task = cleaned[order];
            var values = new { seasonId, task.Id, task.Type, task.Title, task.Description, levels = WriteLevels(task.Levels), order };

            if (task.Id > 0 && connection.Execute(
                    "UPDATE olympus_battlepass_tasks SET type = @Type, title = @Title, description = @Description, levels = @levels, sort_order = @order WHERE id = @Id AND season_id = @seasonId",
                    values, transaction) == 1) {
                kept.Add(task.Id);

                continue;
            }

            kept.Add(connection.ExecuteScalar<int>(
                "INSERT INTO olympus_battlepass_tasks (season_id, type, title, description, levels, sort_order) VALUES (@seasonId, @Type, @Title, @Description, @levels, @order); SELECT LAST_INSERT_ID();",
                values, transaction));
        }

        var removed = connection.Query<int>("SELECT id FROM olympus_battlepass_tasks WHERE season_id = @seasonId AND id NOT IN @kept",
            new { seasonId, kept = kept.Count == 0 ? [0] : kept }, transaction).ToList();

        if (removed.Count > 0) {
            connection.Execute("DELETE FROM olympus_battlepass_progress WHERE task_id IN @removed", new { removed }, transaction);
            connection.Execute("DELETE FROM olympus_battlepass_tasks WHERE id IN @removed", new { removed }, transaction);
        }

        transaction.Commit();
        Reload();

        return true;
    }

    // ---------------------------------------------------------------- helpers

    private static bool SeasonExists(System.Data.IDbConnection connection, int seasonId) =>
        seasonId > 0 && connection.ExecuteScalar<int>("SELECT COUNT(*) FROM olympus_battlepass_seasons WHERE id = @seasonId", new { seasonId }) == 1;

    public static IReadOnlyList<BattlePassLevel> ParseLevels(string? text)
    {
        var levels = new List<BattlePassLevel>();

        foreach (var pair in (text ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
            var parts = pair.Split(':');

            if (parts.Length == 2 && int.TryParse(parts[0], out var goal) && int.TryParse(parts[1], out var points) && goal > 0) {
                levels.Add(new(goal, Math.Max(0, points)));
            }
        }

        return levels.OrderBy(level => level.Goal).ToList();
    }

    public static string WriteLevels(IEnumerable<BattlePassLevel> levels) => string.Join(';', levels.Select(level => $"{level.Goal}:{level.Points}"));

    private int Today()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(clock.TimeZone());

        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(clock.NowSeconds()), zone).DateTime).DayNumber;
    }

    private int Setting(string key, int fallback) => int.TryParse(settings.GetOptionalValue(key), out var value) ? value : fallback;

    private void Log(GrantOutcome outcome, string reason)
    {
        if (!outcome.Succeeded) {
            logger.LogWarning("OlympusPlus could not give the reward for {reason}: {error}", reason, outcome.Detail ?? outcome.Code);
        }
    }

    private sealed class SeasonRow
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public int StartsAt { get; set; }
        public int EndsAt { get; set; }
    }

    private sealed class TierRow
    {
        public int Id { get; set; }
        public int SeasonId { get; set; }
        public int Level { get; set; }
        public bool Premium { get; set; }
        public int XpRequired { get; set; }
        public string RewardType { get; set; } = "";
        public int Amount { get; set; }
        public int PointsType { get; set; }
        public string Data { get; set; } = "";
    }

    private sealed class TaskRow
    {
        public int Id { get; set; }
        public int SeasonId { get; set; }
        public string Type { get; set; } = "";
        public string Title { get; set; } = "";
        public string Description { get; set; } = "";
        public string Levels { get; set; } = "";
    }

    private sealed class UserRow
    {
        public int LoginDays { get; set; }
        public int OnlineSeconds { get; set; }
    }
}
