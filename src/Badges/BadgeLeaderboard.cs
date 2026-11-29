using Dapper;
using OlympusPlus.Database;
using OlympusPlus.Protocol;
using Plus.Communication.Attributes;
using Plus.Communication.Packets;
using Plus.Core.Settings;
using Plus.Database;
using Plus.HabboHotel.GameClients;

namespace OlympusPlus.Badges;

public sealed record BadgeStat(string Code, int Owners, string Rarity);

public sealed record LeaderboardEntry(int UserId, string Username, string Figure, int Score, int Rank);

public sealed record LeaderboardBoard(IReadOnlyList<LeaderboardEntry> Entries, int TotalPlayers, IReadOnlyDictionary<int, LeaderboardEntry> ByUser)
{
    public static LeaderboardBoard Empty { get; } = new([], 0, new Dictionary<int, LeaderboardEntry>());
}

public sealed record LeaderboardSnapshot(IReadOnlyList<BadgeStat> Stats, int[] Thresholds, LeaderboardBoard TotalBadges, LeaderboardBoard AchievementScore,
    LeaderboardBoard[] Rarities, DateTimeOffset BuiltAt);

public sealed class BadgeRarityTable : IOlympusTable
{
    public string Name => "olympus_badge_rarity";

    public string CreateStatement => """
        CREATE TABLE IF NOT EXISTS `olympus_badge_rarity` (
            `badge_code` VARCHAR(100) NOT NULL,
            `rarity` VARCHAR(16) NOT NULL COMMENT 'common, rare, epic, legendary, mythical or unique',
            PRIMARY KEY (`badge_code`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci
        """;
}

/// <summary>
/// Boards for total badges, achievement score and each rarity. A badge's rarity comes from how many players own it,
/// unless staff set one in <c>olympus_badge_rarity</c>. Built at most every few minutes.
/// </summary>
public sealed class BadgeLeaderboard(IDatabase database, ISettingsManager settings, TimeProvider time)
{
    public static readonly string[] Rarities = ["common", "rare", "epic", "legendary", "mythical", "unique"];

    private readonly Lock _sync = new();
    private LeaderboardSnapshot? _cached;

    public void Invalidate() => _cached = null;

    public LeaderboardSnapshot Snapshot()
    {
        var lifetime = TimeSpan.FromSeconds(Setting("olympus.badge_leaderboard.cache_seconds", 300));

        lock (_sync) {
            if (_cached is { } cached && time.GetUtcNow() - cached.BuiltAt < lifetime) {
                return cached;
            }

            return _cached = Build();
        }
    }

    public string RarityFor(int owners) => owners switch
    {
        <= 1 => "unique",
        _ when owners <= MaxOwners("mythical", 2) => "mythical",
        _ when owners <= MaxOwners("legendary", 3) => "legendary",
        _ when owners <= MaxOwners("epic", 10) => "epic",
        _ when owners <= MaxOwners("rare", 50) => "rare",
        _ => "common"
    };

    private LeaderboardSnapshot Build()
    {
        var limit = Math.Max(1, Setting("olympus.badge_leaderboard.entries_per_board", 100));
        using var connection = database.Connection();

        var manual = connection.Query<(string Code, string Rarity)>("SELECT badge_code, rarity FROM olympus_badge_rarity")
            .Where(row => Rarities.Contains(row.Rarity))
            .ToDictionary(row => row.Code, row => row.Rarity);

        var stats = connection.Query<(string Code, int Owners)>(
                "SELECT badge_id, COUNT(DISTINCT user_id) FROM user_badges WHERE badge_id <> '' GROUP BY badge_id")
            .Select(row => new BadgeStat(row.Code, row.Owners, manual.GetValueOrDefault(row.Code) ?? RarityFor(row.Owners)))
            .ToList();
        var rarityByCode = stats.ToDictionary(stat => stat.Code, stat => stat.Rarity);

        // A badge nobody owns yet still shows the rarity staff gave it.
        stats.AddRange(manual.Where(pick => !rarityByCode.ContainsKey(pick.Key)).Select(pick => new BadgeStat(pick.Key, 0, pick.Value)));

        var totals = connection.Query<(int UserId, int Score)>(
                "SELECT user_id, COUNT(DISTINCT badge_id) FROM user_badges WHERE badge_id <> '' GROUP BY user_id")
            .ToDictionary(row => row.UserId, row => row.Score);
        var achievements = connection.Query<(int UserId, int Score)>("SELECT id, AchievementScore FROM user_statistics WHERE AchievementScore > 0")
            .ToDictionary(row => row.UserId, row => row.Score);
        var rarityScores = Rarities.ToDictionary(rarity => rarity, _ => new Dictionary<int, int>());

        foreach (var (userId, code) in connection.Query<(int, string)>("SELECT DISTINCT user_id, badge_id FROM user_badges WHERE badge_id <> ''")) {
            var scores = rarityScores[rarityByCode.GetValueOrDefault(code) ?? "common"];
            scores[userId] = scores.GetValueOrDefault(userId) + 1;
        }

        // user_badges keeps rows of deleted accounts: only players who still exist are ranked.
        var users = connection.Query<(int Id, string Username, string Look)>("SELECT id, username, look FROM users")
            .ToDictionary(row => row.Id, row => (row.Username, row.Look));

        var thresholds = new[] { MaxOwners("rare", 50) + 1, MaxOwners("epic", 10) + 1, MaxOwners("legendary", 3) + 1, MaxOwners("mythical", 2) + 1, 2, 1 };

        return new(stats, thresholds, Board(totals, users, limit), Board(achievements, users, limit),
            Rarities.Select(rarity => Board(rarityScores[rarity], users, limit)).ToArray(), time.GetUtcNow());
    }

    private static LeaderboardBoard Board(Dictionary<int, int> scores, Dictionary<int, (string Username, string Look)> users, int limit)
    {
        var ranked = scores.Where(score => score.Value > 0 && users.ContainsKey(score.Key))
            .OrderByDescending(score => score.Value)
            .ThenBy(score => score.Key)
            .Select((score, index) => new LeaderboardEntry(score.Key, users[score.Key].Username ?? "", users[score.Key].Look ?? "", score.Value, index + 1))
            .ToList();

        return new(ranked.Take(limit).ToList(), ranked.Count, ranked.ToDictionary(entry => entry.UserId));
    }

    private int MaxOwners(string tier, int fallback) => Setting($"olympus.badge_leaderboard.rarity.{tier}_max_owners", fallback);

    private int Setting(string key, int fallback) => int.TryParse(settings.GetOptionalValue(key), out var value) ? value : fallback;
}

public sealed class BadgeLeaderboardComposer(LeaderboardSnapshot snapshot, int viewerId) : IServerPacket
{
    public uint MessageId => Outgoing.BadgeLeaderboard;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(viewerId);
        packet.WriteInteger(snapshot.Stats.Count);

        foreach (var stat in snapshot.Stats) {
            packet.WriteString(stat.Code);
            packet.WriteInteger(stat.Owners);
            packet.WriteString(stat.Rarity);
        }

        foreach (var threshold in snapshot.Thresholds) {
            packet.WriteInteger(threshold);
        }

        WriteBoard(packet, snapshot.TotalBadges);
        WriteBoard(packet, snapshot.AchievementScore);

        foreach (var board in snapshot.Rarities) {
            WriteBoard(packet, board);
        }
    }

    private void WriteBoard(IOutgoingPacket packet, LeaderboardBoard board)
    {
        packet.WriteInteger(board.TotalPlayers);
        packet.WriteInteger(board.Entries.Count);

        foreach (var entry in board.Entries) {
            WriteEntry(packet, entry);
        }

        var viewer = board.ByUser.GetValueOrDefault(viewerId);
        packet.WriteBoolean(viewer is not null);

        if (viewer is not null) {
            WriteEntry(packet, viewer);
        }
    }

    private static void WriteEntry(IOutgoingPacket packet, LeaderboardEntry entry)
    {
        packet.WriteInteger(entry.UserId);
        packet.WriteString(entry.Username);
        packet.WriteString(entry.Figure);
        packet.WriteInteger(entry.Score);
        packet.WriteInteger(entry.Rank);
    }
}

[PacketId(Incoming.GetBadgeLeaderboard)]
public sealed class GetBadgeLeaderboardEvent(BadgeLeaderboard leaderboard) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        if (session.GetHabbo() is { } habbo) {
            session.Send(new BadgeLeaderboardComposer(leaderboard.Snapshot(), habbo.Id));
        }

        return Task.CompletedTask;
    }
}
