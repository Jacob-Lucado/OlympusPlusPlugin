using Dapper;
using OlympusPlus.Database;
using OlympusPlus.Protocol;
using OlympusPlus.Shared;
using Plus.Communication.Attributes;
using Plus.Communication.Packets;
using Plus.Core.Settings;
using Plus.Database;
using Plus.HabboHotel.GameClients;
using Plus.HabboHotel.Items;
using Plus.HabboHotel.Users;
using Plus.HabboHotel.Users.Grants;

namespace OlympusPlus.FortuneWheel;

/// <summary>One slice of the wheel. The type is item, badge, credits, points, spin or nothing.</summary>
public sealed record WheelPrize(int Id, string Type, string Value, int Amount, int PointsType, int Weight, string Label)
{
    public static readonly HashSet<string> Types = ["credits", "points", "spin", "item", "badge", "nothing"];
}

public sealed record WheelWin(string Username, string Look, string PrizeLabel);

public sealed class WheelTables : IOlympusTable
{
    public string Name => "olympus_wheel";

    public string CreateStatement => """
        CREATE TABLE IF NOT EXISTS `olympus_wheel_prizes` (
            `id` INT NOT NULL AUTO_INCREMENT,
            `type` VARCHAR(16) NOT NULL DEFAULT 'nothing',
            `value` VARCHAR(64) NOT NULL DEFAULT '' COMMENT 'furniture id for item, badge code for badge',
            `amount` INT NOT NULL DEFAULT 1,
            `points_type` INT NOT NULL DEFAULT 5,
            `weight` INT NOT NULL DEFAULT 1,
            `label` VARCHAR(64) NOT NULL DEFAULT '',
            `enabled` TINYINT(1) NOT NULL DEFAULT 1,
            `sort_order` INT NOT NULL DEFAULT 0,
            PRIMARY KEY (`id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

        INSERT INTO `olympus_wheel_prizes` (type, value, amount, points_type, weight, label, sort_order)
        SELECT * FROM (
            SELECT 'credits' AS type, '' AS value, 100 AS amount, 5 AS points_type, 30 AS weight, '100 credits' AS label, 0 AS sort_order UNION ALL
            SELECT 'points', '', 50, 0, 30, '50 duckets', 1 UNION ALL
            SELECT 'spin', '', 1, 5, 15, 'An extra spin', 2 UNION ALL
            SELECT 'points', '', 10, 5, 10, '10 diamonds', 3 UNION ALL
            SELECT 'credits', '', 500, 5, 5, '500 credits', 4 UNION ALL
            SELECT 'nothing', '', 0, 5, 20, 'Better luck next time', 5
        ) seed WHERE NOT EXISTS (SELECT 1 FROM `olympus_wheel_prizes`);

        CREATE TABLE IF NOT EXISTS `olympus_wheel_user_state` (
            `user_id` INT NOT NULL,
            `free_spins` INT NOT NULL DEFAULT 0,
            `extra_spins` INT NOT NULL DEFAULT 0,
            `last_reset` INT NOT NULL DEFAULT 0 COMMENT 'the day number of the last free spin refill',
            PRIMARY KEY (`user_id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

        CREATE TABLE IF NOT EXISTS `olympus_wheel_recent_wins` (
            `id` INT NOT NULL AUTO_INCREMENT,
            `user_id` INT NOT NULL,
            `username` VARCHAR(64) NOT NULL DEFAULT '',
            `look` VARCHAR(255) NOT NULL DEFAULT '',
            `prize_label` VARCHAR(64) NOT NULL DEFAULT '',
            `won_at` INT NOT NULL DEFAULT 0,
            PRIMARY KEY (`id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci
        """;
}

/// <summary>
/// A weighted prize draw. Everyone gets free spins each day and can buy extra ones; a spin pays its prize on the
/// server, and the client only plays the animation.
/// </summary>
public sealed class FortuneWheelService(IDatabase database, ISettingsManager settings, IItemDataManager items, IUserMaintenanceService currencies,
    IUserGrantService grants, IWebFurniService furni, TimeProvider time)
{
    public const int MaxPrizesPerSave = 64;
    private const int RecentWinsLimit = 50;
    private const int MaxExtraSpins = 10_000;

    private readonly Lock _sync = new();
    private readonly Dictionary<int, DateTimeOffset> _lastSpin = new();
    private IReadOnlyList<WheelPrize> _prizes = [];
    private List<WheelWin> _recentWins = [];

    public IReadOnlyList<WheelPrize> Prizes => _prizes;
    public IReadOnlyList<WheelWin> RecentWins { get { lock (_sync) { return _recentWins.ToList(); } } }
    public int SpinCost => Setting("wheel.spin_cost", 50);
    public int SpinCostType => Setting("wheel.spin_cost_type", 5);

    public void Reload()
    {
        using var connection = database.Connection();
        var prizes = connection.Query<WheelPrize>(
            "SELECT id AS Id, type AS Type, value AS Value, amount AS Amount, points_type AS PointsType, weight AS Weight, label AS Label " +
            "FROM olympus_wheel_prizes WHERE enabled = 1 ORDER BY sort_order, id").ToList();
        var wins = connection.Query<WheelWin>(
            "SELECT username AS Username, look AS Look, prize_label AS PrizeLabel FROM olympus_wheel_recent_wins ORDER BY id DESC LIMIT @RecentWinsLimit",
            new { RecentWinsLimit }).ToList();

        lock (_sync) {
            _prizes = prizes;
            _recentWins = wins;
        }
    }

    public int SpriteId(WheelPrize prize) =>
        prize.Type == "item" && uint.TryParse(prize.Value.Trim(), out var baseId) && items.Items.TryGetValue(baseId, out var definition) ? definition.SpriteId : 0;

    /// <summary>Free spins refill once a day, on the first look after midnight UTC.</summary>
    public (int Free, int Extra) State(int userId)
    {
        using var connection = database.Connection();
        var today = Today();
        var row = connection.QueryFirstOrDefault<SpinRow>(
            "SELECT free_spins, extra_spins, last_reset FROM olympus_wheel_user_state WHERE user_id = @userId", new { userId });

        if (row is not null && row.LastReset == today) {
            return (row.FreeSpins, row.ExtraSpins);
        }

        var refilled = (Free: Setting("wheel.free_spins_per_day", 1), Extra: row?.ExtraSpins ?? 0);
        Save(userId, refilled.Free, refilled.Extra, today);

        return refilled;
    }

    /// <summary>The prize won, or null when the user has no spin left, spins too fast or the wheel has no prizes.</summary>
    public async Task<WheelPrize?> Spin(Habbo habbo)
    {
        WheelPrize? prize;
        int extra;

        lock (_sync) {
            var now = time.GetUtcNow();

            if (_lastSpin.TryGetValue(habbo.Id, out var last) && now - last < TimeSpan.FromMilliseconds(1500)) {
                return null;
            }

            prize = Pick();

            if (prize is null) {
                return null;
            }

            var (free, extraSpins) = State(habbo.Id);

            if (free > 0) {
                free--;
            }
            else if (extraSpins > 0) {
                extraSpins--;
            }
            else {
                return null;
            }

            _lastSpin[habbo.Id] = now;

            if (prize.Type == "spin") {
                extraSpins += Math.Min(Math.Clamp(prize.Amount, 0, 1_000_000), Math.Max(0, MaxExtraSpins - extraSpins));
            }

            Save(habbo.Id, free, extraSpins, Today());
            extra = extraSpins;
            _recentWins.Insert(0, new(habbo.Username, habbo.Look, prize.Label));

            if (_recentWins.Count > RecentWinsLimit) {
                _recentWins.RemoveRange(RecentWinsLimit, _recentWins.Count - RecentWinsLimit);
            }
        }

        await Pay(habbo.Id, prize);
        RecordWin(habbo, prize);

        return prize;
    }

    public async Task<bool> BuySpin(Habbo habbo)
    {
        var cost = SpinCost;

        if (cost <= 0 || Rewards.CurrencyName(SpinCostType) is not { } currency || State(habbo.Id).Extra >= MaxExtraSpins) {
            return false;
        }

        // Taking the currency fails, and nothing is given, when the balance is too low.
        if (!(await currencies.TakeCurrency(habbo.Id, currency, cost)).Succeeded) {
            return false;
        }

        lock (_sync) {
            var (free, extra) = State(habbo.Id);
            Save(habbo.Id, free, extra + 1, Today());
        }

        return true;
    }

    /// <summary>The editor sends the whole list in order: id 0 or less adds a prize, and a prize left out is turned off.</summary>
    public void SavePrizes(IReadOnlyList<WheelPrize> prizes)
    {
        using var connection = database.Connection();
        connection.Open();
        using var transaction = connection.BeginTransaction();
        var kept = new List<int>();

        for (var order = 0; order < prizes.Count; order++) {
            var prize = Clean(prizes[order]);
            var values = new { prize.Id, prize.Type, prize.Value, prize.Amount, prize.PointsType, prize.Weight, prize.Label, order };

            if (prize.Id > 0 && connection.Execute(
                    "UPDATE olympus_wheel_prizes SET type = @Type, value = @Value, amount = @Amount, points_type = @PointsType, weight = @Weight, label = @Label, enabled = 1, sort_order = @order WHERE id = @Id",
                    values, transaction) == 1) {
                kept.Add(prize.Id);

                continue;
            }

            kept.Add(connection.ExecuteScalar<int>(
                "INSERT INTO olympus_wheel_prizes (type, value, amount, points_type, weight, label, enabled, sort_order) VALUES (@Type, @Value, @Amount, @PointsType, @Weight, @Label, 1, @order); SELECT LAST_INSERT_ID();",
                values, transaction));
        }

        connection.Execute("UPDATE olympus_wheel_prizes SET enabled = 0 WHERE id NOT IN @kept", new { kept }, transaction);
        transaction.Commit();
        Reload();
    }

    private WheelPrize? Pick()
    {
        var prizes = _prizes;
        var total = prizes.Sum(prize => Math.Max(0, prize.Weight));

        if (total <= 0) {
            return null;
        }

        var roll = Random.Shared.Next(total);

        foreach (var prize in prizes) {
            roll -= Math.Max(0, prize.Weight);

            if (roll < 0) {
                return prize;
            }
        }

        return prizes[^1];
    }

    private async Task Pay(int userId, WheelPrize prize)
    {
        var amount = Math.Clamp(prize.Amount, 0, 1_000_000);

        switch (prize.Type) {
            case "credits" when amount > 0:
                await currencies.GiveCurrency(userId, "credits", amount);

                break;
            case "points" when amount > 0 && Rewards.CurrencyName(prize.PointsType) is { } currency:
                await currencies.GiveCurrency(userId, currency, amount);

                break;
            case "item" when int.TryParse(prize.Value.Trim(), out var baseId):
                // One delivery holds at most 25 furni.
                for (var left = Math.Min(amount, 100); left > 0; left -= WebFurniService.MaxAmount) {
                    await furni.Deliver(userId, null, baseId, Math.Min(left, WebFurniService.MaxAmount));
                }

                break;
            case "badge" when prize.Value.Length > 0:
                await grants.GiveBadge(userId, prize.Value);

                break;
        }
    }

    private void RecordWin(Habbo habbo, WheelPrize prize)
    {
        using var connection = database.Connection();
        connection.Execute(
            "INSERT INTO olympus_wheel_recent_wins (user_id, username, look, prize_label, won_at) VALUES (@Id, @Username, @Look, @Label, @now)",
            new { habbo.Id, habbo.Username, habbo.Look, prize.Label, now = time.GetUtcNow().ToUnixTimeSeconds() });
        connection.Execute(
            "DELETE FROM olympus_wheel_recent_wins WHERE id < (SELECT id FROM (SELECT id FROM olympus_wheel_recent_wins ORDER BY id DESC LIMIT 1 OFFSET @offset) newest)",
            new { offset = RecentWinsLimit - 1 });
    }

    private void Save(int userId, int free, int extra, int day)
    {
        using var connection = database.Connection();
        connection.Execute(
            """
            INSERT INTO olympus_wheel_user_state (user_id, free_spins, extra_spins, last_reset) VALUES (@userId, @free, @extra, @day)
            ON DUPLICATE KEY UPDATE free_spins = VALUES(free_spins), extra_spins = VALUES(extra_spins), last_reset = VALUES(last_reset)
            """,
            new { userId, free, extra, day });
    }

    private int Today() => (int)(time.GetUtcNow().ToUnixTimeSeconds() / 86400);

    private static WheelPrize Clean(WheelPrize prize) => prize with
    {
        Type = WheelPrize.Types.Contains(prize.Type) ? prize.Type : "nothing",
        Value = Cut(prize.Value),
        Label = Cut(prize.Label),
        Amount = Math.Clamp(prize.Amount, 0, 1_000_000),
        Weight = Math.Clamp(prize.Weight, 0, 1_000_000)
    };

    private static string Cut(string? text) => (text ?? "").Trim() is { Length: > 64 } long_ ? long_[..64] : (text ?? "").Trim();

    private int Setting(string key, int fallback) => int.TryParse(settings.GetOptionalValue(key), out var value) ? value : fallback;

    private sealed class SpinRow
    {
        public int FreeSpins { get; set; }
        public int ExtraSpins { get; set; }
        public int LastReset { get; set; }
    }
}

public sealed class WheelDataComposer(FortuneWheelService wheel, int userId) : IServerPacket
{
    public uint MessageId => Outgoing.WheelData;

    public void Compose(IOutgoingPacket packet)
    {
        var (free, extra) = wheel.State(userId);
        packet.WriteInteger(free);
        packet.WriteInteger(extra);
        packet.WriteInteger(wheel.SpinCost);
        packet.WriteInteger(wheel.SpinCostType);
        packet.WriteInteger(wheel.Prizes.Count);

        foreach (var prize in wheel.Prizes) {
            packet.WriteInteger(prize.Id);
            packet.WriteString(prize.Type);
            packet.WriteInteger(wheel.SpriteId(prize));
            packet.WriteString(prize.Type == "badge" ? prize.Value : "");
            packet.WriteInteger(prize.Amount);
            packet.WriteInteger(prize.PointsType);
            packet.WriteString(prize.Label);
        }
    }
}

public sealed class WheelResultComposer(int prizeId) : IServerPacket
{
    public uint MessageId => Outgoing.WheelResult;

    public void Compose(IOutgoingPacket packet) => packet.WriteInteger(prizeId);
}

public sealed class WheelRecentWinsComposer(IReadOnlyList<WheelWin> wins) : IServerPacket
{
    public uint MessageId => Outgoing.WheelRecentWins;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(wins.Count);

        foreach (var win in wins) {
            packet.WriteString(win.Username);
            packet.WriteString(win.Look);
            packet.WriteString(win.PrizeLabel);
        }
    }
}

/// <summary>The prizes as stored, for the editor.</summary>
public sealed class WheelAdminPrizesComposer(IReadOnlyList<WheelPrize> prizes) : IServerPacket
{
    public uint MessageId => Outgoing.WheelAdminPrizes;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(prizes.Count);

        foreach (var prize in prizes) {
            packet.WriteInteger(prize.Id);
            packet.WriteString(prize.Type);
            packet.WriteString(prize.Value);
            packet.WriteInteger(prize.Amount);
            packet.WriteInteger(prize.PointsType);
            packet.WriteInteger(prize.Weight);
            packet.WriteString(prize.Label);
        }
    }
}

[PacketId(Incoming.WheelOpen)]
public sealed class WheelOpenEvent(FortuneWheelService wheel) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        if (session.GetHabbo() is { } habbo) {
            session.Send(new WheelDataComposer(wheel, habbo.Id));
            session.Send(new WheelRecentWinsComposer(wheel.RecentWins));
        }

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.WheelSpin)]
public sealed class WheelSpinEvent(FortuneWheelService wheel) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        if (session.GetHabbo() is not { } habbo) {
            return;
        }

        var prize = await wheel.Spin(habbo);

        if (prize is not null) {
            session.Send(new WheelResultComposer(prize.Id));
        }

        session.Send(new WheelDataComposer(wheel, habbo.Id));

        if (prize is not null) {
            session.Send(new WheelRecentWinsComposer(wheel.RecentWins));
        }
    }
}

[PacketId(Incoming.WheelBuySpin)]
public sealed class WheelBuySpinEvent(FortuneWheelService wheel) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        if (session.GetHabbo() is not { } habbo) {
            return;
        }

        await wheel.BuySpin(habbo);
        session.Send(new WheelDataComposer(wheel, habbo.Id));
    }
}

[PacketId(Incoming.WheelAdminGetPrizes)]
public sealed class WheelAdminGetPrizesEvent(FortuneWheelService wheel) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        if (session.GetHabbo()?.Access.Can(OlympusPermissions.FortuneWheelManage) == true) {
            session.Send(new WheelAdminPrizesComposer(wheel.Prizes));
        }

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.WheelAdminSavePrizes)]
public sealed class WheelAdminSavePrizesEvent(FortuneWheelService wheel) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        if (session.GetHabbo() is not { } habbo || !habbo.Access.Can(OlympusPermissions.FortuneWheelManage)) {
            return Task.CompletedTask;
        }

        var count = packet.ReadInt();

        if (count is <= 0 or > FortuneWheelService.MaxPrizesPerSave) {
            return Task.CompletedTask;
        }

        var prizes = new List<WheelPrize>(count);

        for (var i = 0; i < count; i++) {
            prizes.Add(new(packet.ReadInt(), packet.ReadString(), packet.ReadString(), packet.ReadInt(), packet.ReadInt(), packet.ReadInt(), packet.ReadString()));
        }

        wheel.SavePrizes(prizes);
        session.Send(new WheelAdminPrizesComposer(wheel.Prizes));
        session.Send(new WheelDataComposer(wheel, habbo.Id));

        return Task.CompletedTask;
    }
}
