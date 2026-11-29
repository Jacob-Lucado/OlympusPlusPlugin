using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using Microsoft.Extensions.Logging;
using OlympusPlus.Database;
using OlympusPlus.Shared;
using Plus.Communication.Packets.Outgoing.Moderation;
using Plus.Database;
using Plus.HabboHotel.GameClients;

namespace OlympusPlus.HotelView;

public sealed record HallOfFameUser(int Id, string Username, string Figure, string Gender);

/// <summary>The artwork, the viewer's own avatar and the Hall of Fame of the hotel view. Positions of -1 mean "the client's default".</summary>
public sealed record LandingScene
{
    public const int DefaultScale = 100;
    public const int DefaultDirection = 2;
    public const int DefaultHallOfFameCount = 10;

    private static readonly HashSet<string> Animations = ["", "wave", "dance1", "dance2", "dance3", "dance4", "laugh", "blow", "idle", "sit", "lay"];

    public string BackgroundUrl { get; init; } = "";
    public string LeftUrl { get; init; } = "";
    public string RightUrl { get; init; } = "";
    public string DrapeUrl { get; init; } = "";
    public int LeftX { get; init; } = -1;
    public int LeftY { get; init; } = -1;
    public int RightX { get; init; } = -1;
    public int RightY { get; init; } = -1;
    public int DrapeX { get; init; } = -1;
    public int DrapeY { get; init; } = -1;
    public int HallOfFameX { get; init; } = -1;
    public int HallOfFameY { get; init; } = -1;
    public bool HallOfFameEnabled { get; init; } = true;
    public string HallOfFameMode { get; init; } = "latest_registered";
    public int HallOfFameCurrencyType { get; init; }
    public IReadOnlyList<HallOfFameUser> HallOfFameUsers { get; init; } = [];
    public int LeftScale { get; init; } = DefaultScale;
    public int RightScale { get; init; } = DefaultScale;
    public int DrapeScale { get; init; } = DefaultScale;
    public int AvatarX { get; init; } = -1;
    public int AvatarY { get; init; } = -1;
    public int AvatarScale { get; init; } = DefaultScale;
    public int AvatarDirection { get; init; } = DefaultDirection;
    public string AvatarAnimation { get; init; } = "";
    public string HallOfFameLayout { get; init; } = "";
    public string BackgroundSchedule { get; init; } = "";
    public int HallOfFameCount { get; init; } = DefaultHallOfFameCount;

    /// <summary>Brings every value into its allowed range, the way the editor's limits do.</summary>
    public LandingScene Normalized() => this with
    {
        HallOfFameMode = Mode(HallOfFameMode),
        HallOfFameCurrencyType = Math.Max(0, HallOfFameCurrencyType),
        LeftScale = Scale(LeftScale),
        RightScale = Scale(RightScale),
        DrapeScale = Scale(DrapeScale),
        AvatarScale = Scale(AvatarScale),
        AvatarDirection = AvatarDirection is >= 0 and <= 7 ? AvatarDirection : DefaultDirection,
        AvatarAnimation = Animations.Contains(AvatarAnimation) ? AvatarAnimation : "",
        HallOfFameLayout = JsonArray(HallOfFameLayout),
        BackgroundSchedule = JsonArray(BackgroundSchedule),
        HallOfFameCount = HallOfFameCount <= 0 ? DefaultHallOfFameCount : Math.Min(20, HallOfFameCount)
    };

    public static string Mode(string? mode) => mode is "online_time" or "achievement_score" or "currency" ? mode : "latest_registered";

    private static int Scale(int scale) => scale <= 0 ? DefaultScale : Math.Clamp(scale, 10, 400);

    // The layout and the schedule are JSON arrays the client owns; the server only keeps them well formed.
    private static string JsonArray(string? json)
    {
        if (string.IsNullOrEmpty(json) || json.Length > 4096) {
            return "";
        }

        try {
            return JsonNode.Parse(json) is System.Text.Json.Nodes.JsonArray ? json : "";
        }
        catch (JsonException) {
            return "";
        }
    }
}

/// <summary>One of the five promo boxes. Its config is JSON the client reads; votes and goal progress are added on the way out.</summary>
public sealed record LandingSlot(int Id, bool Enabled, string Type, string Title, string Body, string ImageUrl, string ButtonText, string Link,
    int Progress, string ProgressLabel, string ConfigJson)
{
    public const int MaxSlots = 5;

    public static readonly HashSet<string> Types =
    [
        "bonus", "promotion", "catalogpromo", "catalogpromosmall", "expiringcatalogpage", "expiringcatalogpagesmall", "communitygoal", "dailyquest",
        "nextlimitedrarecountdown", "achievementcompetition_hall_of_fame", "achievementcompetition_prizes", "habbotalentspromo", "habbowaypromo",
        "safetyquizpromo", "habbomoderationpromo"
    ];
}

public sealed class LandingTables : IOlympusTable
{
    public string Name => "olympus_hotelview_landing";

    public string CreateStatement => """
        CREATE TABLE IF NOT EXISTS `olympus_hotelview_settings` (
            `id` INT NOT NULL,
            `background_url` VARCHAR(512) NOT NULL DEFAULT '',
            `left_url` VARCHAR(512) NOT NULL DEFAULT '',
            `right_url` VARCHAR(512) NOT NULL DEFAULT '',
            `drape_url` VARCHAR(512) NOT NULL DEFAULT '',
            `left_x` INT NOT NULL DEFAULT -1,
            `left_y` INT NOT NULL DEFAULT -1,
            `right_x` INT NOT NULL DEFAULT -1,
            `right_y` INT NOT NULL DEFAULT -1,
            `drape_x` INT NOT NULL DEFAULT -1,
            `drape_y` INT NOT NULL DEFAULT -1,
            `hall_of_fame_x` INT NOT NULL DEFAULT -1,
            `hall_of_fame_y` INT NOT NULL DEFAULT -1,
            `hall_of_fame_enabled` TINYINT(1) NOT NULL DEFAULT 1,
            `hall_of_fame_mode` VARCHAR(32) NOT NULL DEFAULT 'latest_registered',
            `hall_of_fame_currency_type` INT NOT NULL DEFAULT 0,
            `left_scale` INT NOT NULL DEFAULT 100,
            `right_scale` INT NOT NULL DEFAULT 100,
            `drape_scale` INT NOT NULL DEFAULT 100,
            `avatar_x` INT NOT NULL DEFAULT -1,
            `avatar_y` INT NOT NULL DEFAULT -1,
            `avatar_scale` INT NOT NULL DEFAULT 100,
            `avatar_direction` INT NOT NULL DEFAULT 2,
            `avatar_animation` VARCHAR(16) NOT NULL DEFAULT '',
            `hall_of_fame_layout` VARCHAR(4096) NOT NULL DEFAULT '',
            `background_schedule` VARCHAR(4096) NOT NULL DEFAULT '',
            `hall_of_fame_count` INT NOT NULL DEFAULT 10,
            PRIMARY KEY (`id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

        INSERT IGNORE INTO `olympus_hotelview_settings` (`id`, `left_url`, `right_url`, `drape_url`)
            VALUES (1, 'hotelview/background_left_oct26.png', 'hotelview/reception_flathotel_backdrop_right.png', 'hotelview/reception_logo_drape.png');

        CREATE TABLE IF NOT EXISTS `olympus_hotelview_slots` (
            `id` INT NOT NULL,
            `enabled` TINYINT(1) NOT NULL DEFAULT 1,
            `type` VARCHAR(48) NOT NULL DEFAULT 'promotion',
            `title` VARCHAR(100) NOT NULL DEFAULT '',
            `body` VARCHAR(500) NOT NULL DEFAULT '',
            `image_url` VARCHAR(512) NOT NULL DEFAULT '',
            `button_text` VARCHAR(100) NOT NULL DEFAULT '',
            `link` VARCHAR(512) NOT NULL DEFAULT '',
            `progress` INT NOT NULL DEFAULT 0,
            `progress_label` VARCHAR(100) NOT NULL DEFAULT '',
            `config_json` TEXT NOT NULL,
            PRIMARY KEY (`id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

        INSERT IGNORE INTO `olympus_hotelview_slots` (id, enabled, type, title, body, image_url, button_text, link, progress, progress_label, config_json) VALUES
            (1, 1, 'promotion', 'Welcome to the hotel', 'Find rooms, events and the newest furni in the shop.', '', 'Open the navigator', 'navigator/show', 0, '', '{}'),
            (2, 1, 'promotion', 'What''s new', 'Take a look at the latest furni, deals and activities.', '', 'Open the shop', 'catalog/open', 0, '', '{}'),
            (3, 1, 'promotion', 'Meet new friends', 'Visit public rooms and get to know the community.', '', 'Find rooms', 'navigator/show', 0, '', '{}'),
            (4, 1, 'promotion', 'Need help?', 'Read the hotel guide to see how everything works.', '', 'Open help', 'help/show', 0, '', '{}'),
            (5, 0, 'promotion', '', '', '', '', '', 0, '', '{}');

        CREATE TABLE IF NOT EXISTS `olympus_hotelview_votes` (
            `slot_id` INT NOT NULL,
            `user_id` INT NOT NULL,
            `option_id` INT NOT NULL,
            PRIMARY KEY (`slot_id`, `user_id`),
            KEY `slot_option` (`slot_id`, `option_id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

        CREATE TABLE IF NOT EXISTS `olympus_hotelview_goal_rewards` (
            `slot_id` INT NOT NULL,
            `user_id` INT NOT NULL,
            `rewarded_at` TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP,
            PRIMARY KEY (`slot_id`, `user_id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci
        """;
}

/// <summary>
/// Keeps the landing page in memory and sends it. Saving rebuilds it and pushes it to everyone online; community goals are
/// re-counted every minute and pushed only when their progress moved.
/// </summary>
public sealed class HotelViewLanding(IDatabase database, IGameClientManager clients, Rewards rewards, HotelClock clock, ILogger<HotelViewLanding> logger)
    : IDisposable
{
    private readonly Lock _sync = new();
    private LandingScene _scene = new();
    private IReadOnlyList<LandingSlot> _slots = [];
    private string _goalSignature = "";
    private Timer? _goalTimer;
    private int _refreshQueued;

    public LandingScene Scene => _scene;

    public void Start()
    {
        Reload();
        _goalSignature = GoalSignature(_slots);
        _goalTimer = new(_ => RefreshGoals(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    public void Dispose() => _goalTimer?.Dispose();

    public static bool CanEdit(GameClient session) => session.GetHabbo()?.Access.Can(OlympusPermissions.HotelViewEdit) == true;

    public void Send(GameClient session)
    {
        if (session.GetHabbo() is not { } habbo) {
            return;
        }

        session.Send(new HotelViewLandingComposer(CanEdit(session), _scene, WithVotes(VotesOf(habbo.Id)), clock));
        _ = AwardCompletedGoals([session]);
    }

    public bool SaveSlot(LandingSlot slot)
    {
        if (slot.Id is < 1 or > LandingSlot.MaxSlots || !LandingSlot.Types.Contains(slot.Type)) {
            return false;
        }

        using (var connection = database.Connection()) {
            var updated = connection.Execute(
                """
                UPDATE olympus_hotelview_slots SET enabled = @Enabled, type = @Type, title = @Title, body = @Body, image_url = @ImageUrl,
                    button_text = @ButtonText, link = @Link, progress = @progress, progress_label = @ProgressLabel, config_json = @config WHERE id = @Id
                """,
                new { slot.Enabled, slot.Type, slot.Title, slot.Body, slot.ImageUrl, slot.ButtonText, slot.Link, progress = Math.Clamp(slot.Progress, 0, 100),
                    slot.ProgressLabel, config = WithoutRuntime(slot.ConfigJson), slot.Id });

            if (updated != 1) {
                return false;
            }
        }

        Reload();
        Broadcast();

        return true;
    }

    public void SaveScene(LandingScene scene)
    {
        scene = scene.Normalized();

        using (var connection = database.Connection()) {
            connection.Execute(
                """
                UPDATE olympus_hotelview_settings SET background_url = @BackgroundUrl, left_url = @LeftUrl, right_url = @RightUrl, drape_url = @DrapeUrl,
                    left_x = @LeftX, left_y = @LeftY, right_x = @RightX, right_y = @RightY, drape_x = @DrapeX, drape_y = @DrapeY,
                    hall_of_fame_x = @HallOfFameX, hall_of_fame_y = @HallOfFameY, hall_of_fame_enabled = @HallOfFameEnabled, hall_of_fame_mode = @HallOfFameMode,
                    hall_of_fame_currency_type = @HallOfFameCurrencyType, left_scale = @LeftScale, right_scale = @RightScale, drape_scale = @DrapeScale,
                    avatar_x = @AvatarX, avatar_y = @AvatarY, avatar_scale = @AvatarScale, avatar_direction = @AvatarDirection, avatar_animation = @AvatarAnimation,
                    hall_of_fame_layout = @HallOfFameLayout, background_schedule = @BackgroundSchedule, hall_of_fame_count = @HallOfFameCount
                WHERE id = 1
                """,
                scene);
        }

        Reload();
        Broadcast();
    }

    public async Task Vote(GameClient session, int slotId, int optionId)
    {
        if (session.GetHabbo() is not { } habbo || CommunityGoal(slotId) is not { } slot || VoteOption(slot.ConfigJson, optionId) is not { } option) {
            return;
        }

        int added;

        using (var connection = database.Connection()) {
            added = connection.Execute("INSERT IGNORE INTO olympus_hotelview_votes (slot_id, user_id, option_id) VALUES (@slotId, @userId, @optionId)",
                new { slotId, userId = habbo.Id, optionId });
        }

        if (added != 1) {
            return;
        }

        await rewards.Give(habbo.Id, option, $"hotel view vote {slotId}");
        QueueRefresh();
    }

    public void ResetVotes(int slotId)
    {
        if (CommunityGoal(slotId) is null) {
            return;
        }

        using (var connection = database.Connection()) {
            connection.Execute("DELETE FROM olympus_hotelview_votes WHERE slot_id = @slotId", new { slotId });
            connection.Execute("DELETE FROM olympus_hotelview_goal_rewards WHERE slot_id = @slotId", new { slotId });
        }

        Reload();
        Broadcast();
    }

    public void Reload()
    {
        try {
            using var connection = database.Connection();
            var scene = connection.QueryFirstOrDefault<LandingScene>(
                """
                SELECT background_url, left_url, right_url, drape_url, left_x, left_y, right_x, right_y, drape_x, drape_y, hall_of_fame_x, hall_of_fame_y,
                    hall_of_fame_enabled, hall_of_fame_mode, hall_of_fame_currency_type, left_scale, right_scale, drape_scale, avatar_x, avatar_y, avatar_scale,
                    avatar_direction, avatar_animation, hall_of_fame_layout, background_schedule, hall_of_fame_count
                FROM olympus_hotelview_settings WHERE id = 1
                """)?.Normalized() ?? new LandingScene();

            if (scene.HallOfFameEnabled) {
                scene = scene with { HallOfFameUsers = HallOfFame(connection, scene) };
            }

            var counts = connection.Query<(int SlotId, int OptionId, int Votes)>(
                    "SELECT slot_id, option_id, COUNT(*) FROM olympus_hotelview_votes GROUP BY slot_id, option_id")
                .GroupBy(row => row.SlotId)
                .ToDictionary(group => group.Key, group => group.ToDictionary(row => row.OptionId, row => row.Votes));

            var slots = connection.Query<LandingSlot>(
                    "SELECT id AS Id, enabled AS Enabled, type AS Type, title AS Title, body AS Body, image_url AS ImageUrl, button_text AS ButtonText, link AS Link, progress AS Progress, progress_label AS ProgressLabel, config_json AS ConfigJson FROM olympus_hotelview_slots ORDER BY id")
                .Where(slot => slot.Id is >= 1 and <= LandingSlot.MaxSlots)
                .Select(slot => slot with { ConfigJson = WithGoalProgress(connection, slot, WithVoteCounts(slot.ConfigJson, counts.GetValueOrDefault(slot.Id))) })
                .ToList();

            lock (_sync) {
                _scene = scene;
                _slots = slots;
            }
        }
        catch (Exception e) {
            logger.LogWarning(e, "OlympusPlus could not load the hotel view landing page; keeping the previous one");
        }
    }

    private IReadOnlyList<HallOfFameUser> HallOfFame(System.Data.IDbConnection connection, LandingScene scene)
    {
        var sql = scene.HallOfFameMode switch
        {
            "online_time" => "SELECT u.id, u.username, u.look, u.gender FROM users u JOIN user_statistics s ON s.id = u.id ORDER BY s.OnlineTime DESC, u.id DESC LIMIT @count",
            "achievement_score" => "SELECT u.id, u.username, u.look, u.gender FROM users u JOIN user_statistics s ON s.id = u.id ORDER BY s.AchievementScore DESC, u.id DESC LIMIT @count",
            "currency" => "SELECT u.id, u.username, u.look, u.gender FROM users u JOIN user_currencies c ON c.user_id = u.id WHERE c.type = @type ORDER BY c.amount DESC, u.id DESC LIMIT @count",
            _ => "SELECT id, username, look, gender FROM users ORDER BY account_created DESC, id DESC LIMIT @count"
        };

        return connection.Query<(int Id, string Username, string Look, string Gender)>(sql, new { count = scene.HallOfFameCount, type = scene.HallOfFameCurrencyType })
            .Select(row => new HallOfFameUser(row.Id, row.Username ?? "", row.Look ?? "", row.Gender ?? "M"))
            .ToList();
    }

    private void Broadcast()
    {
        Dictionary<int, Dictionary<int, int>> votes;

        using (var connection = database.Connection()) {
            votes = connection.Query<(int UserId, int SlotId, int OptionId)>("SELECT user_id, slot_id, option_id FROM olympus_hotelview_votes")
                .GroupBy(row => row.UserId)
                .ToDictionary(group => group.Key, group => group.ToDictionary(row => row.SlotId, row => row.OptionId));
        }

        foreach (var client in clients.GetClients.ToArray()) {
            if (client.GetHabbo() is not { } habbo) {
                continue;
            }

            client.Send(new HotelViewLandingComposer(CanEdit(client), _scene, WithVotes(votes.GetValueOrDefault(habbo.Id)), clock));
        }
    }

    // Votes arrive in bursts; one refresh a second is enough.
    private void QueueRefresh()
    {
        if (Interlocked.Exchange(ref _refreshQueued, 1) == 1) {
            return;
        }

        _ = Task.Delay(TimeSpan.FromSeconds(1)).ContinueWith(_ => {
            Interlocked.Exchange(ref _refreshQueued, 0);
            Reload();
            Broadcast();
        });
    }

    private void RefreshGoals()
    {
        try {
            if (!_slots.Any(slot => slot is { Enabled: true, Type: "communitygoal" } && Goal(slot.ConfigJson) is not null)) {
                return;
            }

            Reload();
            var signature = GoalSignature(_slots);

            if (signature != _goalSignature) {
                _goalSignature = signature;
                Broadcast();
            }

            AwardCompletedGoals(clients.GetClients.ToArray()).GetAwaiter().GetResult();
        }
        catch (Exception e) {
            logger.LogWarning(e, "OlympusPlus could not refresh the community goals");
        }
    }

    private Dictionary<int, int> VotesOf(int userId)
    {
        using var connection = database.Connection();

        return connection.Query<(int SlotId, int OptionId)>("SELECT slot_id, option_id FROM olympus_hotelview_votes WHERE user_id = @userId", new { userId })
            .ToDictionary(row => row.SlotId, row => row.OptionId);
    }

    private IReadOnlyList<LandingSlot> WithVotes(Dictionary<int, int>? votes) =>
        votes is null or { Count: 0 }
            ? _slots
            : _slots.Select(slot => votes.TryGetValue(slot.Id, out var option) ? slot with { ConfigJson = WithProperty(slot.ConfigJson, "userVote", option) } : slot).ToList();

    private LandingSlot? CommunityGoal(int slotId) => _slots.FirstOrDefault(slot => slot.Id == slotId && slot.Type == "communitygoal");

    // A completed goal pays once per user: to its voters when it has a vote, otherwise to everyone who is online or opens the hotel view.
    private async Task AwardCompletedGoals(IEnumerable<GameClient> sessions)
    {
        var completed = _slots.Where(slot => slot is { Enabled: true, Type: "communitygoal" } && IsComplete(slot) && GoalReward(slot) is not null).ToList();

        if (completed.Count == 0) {
            return;
        }

        foreach (var session in sessions) {
            if (session.GetHabbo() is not { } habbo) {
                continue;
            }

            foreach (var slot in completed) {
                int added;

                using (var connection = database.Connection()) {
                    if (Parse(slot.ConfigJson)?["voteOptions"] is not null &&
                        connection.ExecuteScalar<int>("SELECT COUNT(*) FROM olympus_hotelview_votes WHERE slot_id = @Id AND user_id = @userId", new { slot.Id, userId = habbo.Id }) == 0) {
                        continue;
                    }

                    added = connection.Execute("INSERT IGNORE INTO olympus_hotelview_goal_rewards (slot_id, user_id) VALUES (@Id, @userId)", new { slot.Id, userId = habbo.Id });
                }

                if (added == 1) {
                    await rewards.Give(habbo.Id, GoalReward(slot), $"community goal {slot.Id}");
                    session.Send(new BroadcastMessageAlertComposer($"Community goal reached: {slot.Title}! Your reward has been delivered."));
                }
            }
        }
    }

    private bool IsComplete(LandingSlot slot)
    {
        var goal = Goal(slot.ConfigJson);

        if (goal is null || Rewards.Int(Parse(slot.ConfigJson), "goalProgress") is not { } progress || progress < Rewards.PositiveInt(goal, "target")) {
            return false;
        }

        return !DateTimeOffset.TryParse(Rewards.Text(goal, "endsAt"), out var endsAt) || endsAt >= DateTimeOffset.UtcNow;
    }

    private static JsonObject? GoalReward(LandingSlot slot) => Goal(slot.ConfigJson)?["reward"] as JsonObject;

    /// <summary>goal: { metric, target, endsAt?, reward? }</summary>
    private static JsonObject? Goal(string configJson) =>
        Parse(configJson)?["goal"] is JsonObject goal && Rewards.Text(goal, "metric").Length > 0 && Rewards.PositiveInt(goal, "target") > 0 ? goal : null;

    private static string GoalSignature(IEnumerable<LandingSlot> slots) =>
        string.Join(';', slots.Where(slot => slot.Type == "communitygoal").Select(slot => $"{slot.Id}={Rewards.Int(Parse(slot.ConfigJson), "goalProgress") ?? -1}"));

    private string WithGoalProgress(System.Data.IDbConnection connection, LandingSlot slot, string configJson)
    {
        if (slot.Type != "communitygoal" || Goal(configJson) is not { } goal) {
            return configJson;
        }

        long progress = Rewards.Text(goal, "metric") switch
        {
            "respects" => connection.ExecuteScalar<long>("SELECT COALESCE(SUM(Respect), 0) FROM user_statistics"),
            "online_hours" => connection.ExecuteScalar<long>("SELECT COALESCE(SUM(OnlineTime), 0) DIV 3600 FROM user_statistics"),
            "achievement_score" => connection.ExecuteScalar<long>("SELECT COALESCE(SUM(AchievementScore), 0) FROM user_statistics"),
            "members" => connection.ExecuteScalar<long>("SELECT COUNT(*) FROM users"),
            "votes" => connection.ExecuteScalar<long>("SELECT COUNT(*) FROM olympus_hotelview_votes WHERE slot_id = @Id", new { slot.Id }),
            "online_now" => clients.GetClients.Count(client => client.GetHabbo() is not null),
            _ => 0
        };

        return WithProperty(configJson, "goalProgress", Math.Max(0, progress));
    }

    private static JsonObject? VoteOption(string configJson, int optionId) =>
        (Parse(configJson)?["voteOptions"] as System.Text.Json.Nodes.JsonArray)?.OfType<JsonObject>().FirstOrDefault(option => Rewards.Int(option, "id") == optionId);

    private static string WithVoteCounts(string configJson, Dictionary<int, int>? counts)
    {
        if (Parse(configJson) is not { } config) {
            return "{}";
        }

        if (config["voteOptions"] is null) {
            return config.ToJsonString();
        }

        config.Remove("userVote");
        var voteCounts = new JsonObject();

        foreach (var (option, votes) in counts ?? []) {
            voteCounts[option.ToString()] = votes;
        }

        config["voteCounts"] = voteCounts;

        return config.ToJsonString();
    }

    /// <summary>Drops what the server adds on the way out, so a saved config holds only what staff wrote.</summary>
    public static string WithoutRuntime(string? configJson)
    {
        if (string.IsNullOrWhiteSpace(configJson) || configJson.Length > 3000 || Parse(configJson) is not { } config) {
            return "{}";
        }

        config.Remove("userVote");
        config.Remove("voteCounts");
        config.Remove("goalProgress");

        return config.ToJsonString();
    }

    private static string WithProperty(string configJson, string key, long value)
    {
        if (Parse(configJson) is not { } config) {
            return configJson;
        }

        config[key] = value;

        return config.ToJsonString();
    }

    private static JsonObject? Parse(string? json)
    {
        try {
            return string.IsNullOrWhiteSpace(json) ? null : JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException) {
            return null;
        }
    }
}
