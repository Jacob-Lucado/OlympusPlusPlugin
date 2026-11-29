using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Dapper;
using OlympusPlus.Database;
using OlympusPlus.Shared;
using Plus.Core.Settings;
using Plus.Database;
using Plus.HabboHotel.GameClients;
using Plus.HabboHotel.Rooms;
using Plus.HabboHotel.Rooms.Chat.Filter;
using Plus.HabboHotel.Users;

namespace OlympusPlus.Identity;

public sealed record NickIcon(int Id, string Key, string DisplayName, int Points, int PointsType);

public sealed record CatalogPrefix(int Id, string DisplayName, string Text, string Color, string Icon, string Effect, string Font, int Points, int PointsType);

public sealed record OwnedPrefix(int Id, string Text, string Color, string Icon, string Effect, string Font, string DisplayName, int CatalogPrefixId, bool Custom,
    int Points, int PointsType, bool Active)
{
    public static OwnedPrefix None { get; } = new(0, "", "", "", "", "", "", 0, false, 0, 0, false);
}

public sealed record InfostandDecoration(int Background, int Stand, int Overlay, int CardBackground, int Border)
{
    public static InfostandDecoration None { get; } = new(0, 0, 0, 0, 0);

    public bool IsDefault => this == None;
}

public sealed record UserIcons(HashSet<int> Owned, int ActiveId, string DisplayOrder);

/// <summary>The price and limits of a custom prefix, read from the server settings on every use.</summary>
public sealed record PrefixPricing(int MaxLength, int MaxOwned, int Credits, int Points, int PointsType, int FontCredits, int FontPoints, int FontPointsType)
{
    /// <summary>Credits plus points by currency type, with the font's price added when a font is picked.</summary>
    public (int Credits, Dictionary<int, int> Points) Cost(bool withFont)
    {
        var points = new Dictionary<int, int>();

        if (Points > 0) {
            points[PointsType] = Points;
        }

        if (withFont && FontPoints > 0) {
            points[FontPointsType] = points.GetValueOrDefault(FontPointsType) + FontPoints;
        }

        return (Credits + (withFont ? FontCredits : 0), points);
    }
}

public sealed class IdentityTables : IOlympusTable
{
    public string Name => "olympus_identity";

    public string CreateStatement => """
        CREATE TABLE IF NOT EXISTS `olympus_nick_icons` (
            `id` INT NOT NULL AUTO_INCREMENT,
            `icon_key` VARCHAR(64) NOT NULL COMMENT 'the gif name the client ships',
            `display_name` VARCHAR(64) NOT NULL DEFAULT '',
            `points` INT NOT NULL DEFAULT 0,
            `points_type` INT NOT NULL DEFAULT 0 COMMENT '-1 credits, 0 duckets, 5 diamonds',
            `enabled` TINYINT(1) NOT NULL DEFAULT 1,
            PRIMARY KEY (`id`),
            UNIQUE KEY `icon_key` (`icon_key`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

        INSERT IGNORE INTO `olympus_nick_icons` (icon_key, display_name, points, points_type) VALUES
            ('1', 'Lollipop', 250, 0), ('2', 'Moon', 250, 0), ('3', 'Sun', 250, 0),
            ('4', 'UFO', 500, 0), ('5', 'Pinwheel', 500, 0), ('6', 'Bluebird', 500, 0);

        CREATE TABLE IF NOT EXISTS `olympus_users_nick_icons` (
            `user_id` INT NOT NULL,
            `icon_id` INT NOT NULL,
            `active` TINYINT(1) NOT NULL DEFAULT 0,
            `purchased_at` INT NOT NULL DEFAULT 0,
            PRIMARY KEY (`user_id`, `icon_id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

        CREATE TABLE IF NOT EXISTS `olympus_users_display_order` (
            `user_id` INT NOT NULL,
            `display_order` VARCHAR(32) NOT NULL DEFAULT 'icon-prefix-name',
            PRIMARY KEY (`user_id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

        CREATE TABLE IF NOT EXISTS `olympus_prefixes_catalog` (
            `id` INT NOT NULL AUTO_INCREMENT,
            `display_name` VARCHAR(64) NOT NULL DEFAULT '',
            `text` VARCHAR(64) NOT NULL,
            `color` VARCHAR(255) NOT NULL DEFAULT '#FFFFFF',
            `icon` VARCHAR(32) NOT NULL DEFAULT '',
            `effect` VARCHAR(32) NOT NULL DEFAULT '',
            `font` VARCHAR(32) NOT NULL DEFAULT '',
            `points` INT NOT NULL DEFAULT 0,
            `points_type` INT NOT NULL DEFAULT 0,
            `enabled` TINYINT(1) NOT NULL DEFAULT 1,
            `sort_order` INT NOT NULL DEFAULT 0,
            PRIMARY KEY (`id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

        INSERT INTO `olympus_prefixes_catalog` (display_name, text, color, effect, points, points_type, sort_order)
        SELECT * FROM (
            SELECT 'Rookie' AS display_name, 'Rookie' AS text, '#4CAF50' AS color, '' AS effect, 150 AS points, 0 AS points_type, 1 AS sort_order UNION ALL
            SELECT 'VIP', 'VIP', '#FFC107', 'gold', 600, 0, 2 UNION ALL
            SELECT 'Legend', 'Legend', '#E91E63', 'rainbow', 1000, 0, 3
        ) seed WHERE NOT EXISTS (SELECT 1 FROM `olympus_prefixes_catalog`);

        CREATE TABLE IF NOT EXISTS `olympus_users_prefixes` (
            `id` INT NOT NULL AUTO_INCREMENT,
            `user_id` INT NOT NULL,
            `text` VARCHAR(64) NOT NULL,
            `color` VARCHAR(255) NOT NULL DEFAULT '#FFFFFF',
            `icon` VARCHAR(32) NOT NULL DEFAULT '',
            `effect` VARCHAR(32) NOT NULL DEFAULT '',
            `font` VARCHAR(32) NOT NULL DEFAULT '',
            `display_name` VARCHAR(64) NOT NULL DEFAULT '',
            `catalog_prefix_id` INT NOT NULL DEFAULT 0,
            `is_custom` TINYINT(1) NOT NULL DEFAULT 0,
            `points` INT NOT NULL DEFAULT 0,
            `points_type` INT NOT NULL DEFAULT 0,
            `active` TINYINT(1) NOT NULL DEFAULT 0,
            `purchased_at` INT NOT NULL DEFAULT 0,
            PRIMARY KEY (`id`),
            KEY `user_id` (`user_id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

        CREATE TABLE IF NOT EXISTS `olympus_users_infostand` (
            `user_id` INT NOT NULL,
            `background` INT NOT NULL DEFAULT 0,
            `stand` INT NOT NULL DEFAULT 0,
            `overlay` INT NOT NULL DEFAULT 0,
            `card_background` INT NOT NULL DEFAULT 0,
            `border` INT NOT NULL DEFAULT 0,
            PRIMARY KEY (`user_id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci
        """;
}

/// <summary>
/// What shows around a player's name: a nick icon, a prefix (bought from the hotel's list or made by the player) and
/// the order of the two, plus the decoration of their infostand. Every change is shown to the room at once.
/// </summary>
public sealed partial class IdentityService(IDatabase database, ISettingsManager settings, IWordFilterManager filter, IUserMaintenanceService currencies,
    TimeProvider time)
{
    public const string DefaultDisplayOrder = "icon-prefix-name";

    public static readonly HashSet<string> DisplayOrders =
        ["icon-prefix-name", "prefix-icon-name", "name-icon-prefix", "name-prefix-icon", "icon-name-prefix", "prefix-name-icon"];

    // The effect and font names the client lists.
    private static readonly HashSet<string> Fonts = ["", "pixel", "cherry", "vampiro"];

    private static readonly HashSet<string> Effects =
    [
        "", "glow", "shadow", "italic", "outline", "underline", "pulse", "bounce", "wave", "shake", "discord-neon", "cartoon", "toon", "pop", "bold-glow",
        "rainbow", "frost", "gold", "glitch", "fire", "matrix", "sparkle"
    ];

    // One buy at a time per player: a purchase reads the balance and the owned list before it writes.
    private readonly HashSet<int> _buying = [];

    public IReadOnlyList<NickIcon> Icons()
    {
        using var connection = database.Connection();

        return connection.Query<NickIcon>(
            "SELECT id AS Id, icon_key AS `Key`, display_name AS DisplayName, points AS Points, points_type AS PointsType FROM olympus_nick_icons WHERE enabled = 1 ORDER BY id").ToList();
    }

    public IReadOnlyList<CatalogPrefix> PrefixCatalog()
    {
        using var connection = database.Connection();

        return connection.Query<CatalogPrefix>(
            """
            SELECT id AS Id, display_name AS DisplayName, text AS Text, color AS Color, icon AS Icon, effect AS Effect, font AS Font, points AS Points,
                points_type AS PointsType FROM olympus_prefixes_catalog WHERE enabled = 1 ORDER BY sort_order, id
            """).ToList();
    }

    public UserIcons UserIcons(int userId)
    {
        using var connection = database.Connection();
        var icons = Icons().Select(icon => icon.Id).ToHashSet();
        var owned = connection.Query<(int IconId, bool Active)>("SELECT icon_id, active FROM olympus_users_nick_icons WHERE user_id = @userId", new { userId }).ToList();
        var order = connection.ExecuteScalar<string?>("SELECT display_order FROM olympus_users_display_order WHERE user_id = @userId", new { userId });

        return new(owned.Select(row => row.IconId).ToHashSet(), owned.FirstOrDefault(row => row.Active && icons.Contains(row.IconId)).IconId,
            order is not null && DisplayOrders.Contains(order) ? order : DefaultDisplayOrder);
    }

    /// <summary>Newest first, the order the inventory lists them in.</summary>
    public IReadOnlyList<OwnedPrefix> Prefixes(int userId)
    {
        using var connection = database.Connection();

        return connection.Query<OwnedPrefix>(PrefixSelect + " WHERE user_id = @userId ORDER BY id DESC", new { userId }).ToList();
    }

    public OwnedPrefix ActivePrefix(int userId)
    {
        using var connection = database.Connection();

        return connection.QueryFirstOrDefault<OwnedPrefix>(PrefixSelect + " WHERE user_id = @userId AND active = 1 ORDER BY id DESC LIMIT 1", new { userId }) ?? OwnedPrefix.None;
    }

    public InfostandDecoration Decoration(int userId)
    {
        using var connection = database.Connection();

        return connection.QueryFirstOrDefault<InfostandDecoration>(
            "SELECT background AS Background, stand AS Stand, overlay AS Overlay, card_background AS CardBackground, border AS Border FROM olympus_users_infostand WHERE user_id = @userId",
            new { userId }) ?? InfostandDecoration.None;
    }

    public string ActiveIconKey(UserIcons icons) => Icons().FirstOrDefault(icon => icon.Id == icons.ActiveId)?.Key ?? "";

    public PrefixPricing Pricing() => new(
        Math.Clamp(Setting("olympus.prefix.max.length", 15), 1, 50),
        Math.Max(0, Setting("olympus.prefix.max.owned", 60)),
        Math.Max(0, Setting("olympus.prefix.price.credits", 0)),
        Math.Max(0, Setting("olympus.prefix.price.points", 500)),
        Setting("olympus.prefix.price.points.type", 0),
        Math.Max(0, Setting("olympus.prefix.font.price.credits", 0)),
        Math.Max(0, Setting("olympus.prefix.font.price.points", 250)),
        Setting("olympus.prefix.font.price.points.type", 0));

    /// <summary>Buys an icon, or makes an owned one active. Null on success, otherwise what to tell the player.</summary>
    public async Task<string?> BuyIcon(Habbo habbo, string key)
    {
        if (Icons().FirstOrDefault(icon => string.Equals(icon.Key, key, StringComparison.OrdinalIgnoreCase)) is not { } icon) {
            return "That icon is not available.";
        }

        if (UserIcons(habbo.Id).Owned.Contains(icon.Id)) {
            return SetActiveIcon(habbo.Id, icon.Id);
        }

        if (!Begin(habbo.Id)) {
            return null;
        }

        try {
            if (!await Take(habbo.Id, icon.PointsType == -1 ? icon.Points : 0, icon.PointsType == -1 || icon.Points <= 0 ? [] : new() { [icon.PointsType] = icon.Points })) {
                return "You don't have enough to buy this.";
            }

            using (var connection = database.Connection()) {
                connection.Execute("INSERT IGNORE INTO olympus_users_nick_icons (user_id, icon_id, active, purchased_at) VALUES (@Id, @iconId, 0, @now)",
                    new { habbo.Id, iconId = icon.Id, now = Now() });
            }

            return SetActiveIcon(habbo.Id, icon.Id);
        }
        finally {
            End(habbo.Id);
        }
    }

    /// <summary>Icon 0 clears the active icon.</summary>
    public string? SetActiveIcon(int userId, int iconId)
    {
        using var connection = database.Connection();

        if (iconId > 0 && connection.ExecuteScalar<int>("SELECT COUNT(*) FROM olympus_users_nick_icons WHERE user_id = @userId AND icon_id = @iconId", new { userId, iconId }) == 0) {
            return "You don't own that icon.";
        }

        // One statement moves the flag, so a failure never leaves the player without the icon they had.
        connection.Execute("UPDATE olympus_users_nick_icons SET active = (icon_id = @iconId) WHERE user_id = @userId", new { userId, iconId });

        return null;
    }

    public void SetDisplayOrder(int userId, string order)
    {
        using var connection = database.Connection();
        connection.Execute(
            "INSERT INTO olympus_users_display_order (user_id, display_order) VALUES (@userId, @order) ON DUPLICATE KEY UPDATE display_order = VALUES(display_order)",
            new { userId, order = DisplayOrders.Contains(order) ? order : DefaultDisplayOrder });
    }

    public async Task<(OwnedPrefix? Prefix, string? Error)> BuyCustomPrefix(Habbo habbo, string text, string color, string icon, string effect, string font)
    {
        var pricing = Pricing();

        if (CleanText(text, pricing.MaxLength) is not { } clean) {
            return (null, $"A prefix needs 1 to {pricing.MaxLength} characters and no special symbols.");
        }

        if (!ValidColor(color, clean) || !ValidIcon(icon) || !Effects.Contains(effect) || !Fonts.Contains(font)) {
            return (null, "That prefix is not valid.");
        }

        if (Blocked(clean)) {
            return (null, "That text can't be used as a prefix.");
        }

        var (credits, points) = pricing.Cost(font.Length > 0);

        return await Buy(habbo, pricing, credits, points, new(0, clean, color, icon, effect, font, "", 0, true, 0, 0, false));
    }

    public async Task<(OwnedPrefix? Prefix, string? Error)> BuyCatalogPrefix(Habbo habbo, int catalogId)
    {
        if (PrefixCatalog().FirstOrDefault(offer => offer.Id == catalogId) is not { } offer) {
            return (null, "That prefix is no longer available.");
        }

        if (Prefixes(habbo.Id).Any(prefix => prefix.CatalogPrefixId == offer.Id)) {
            return (null, null);
        }

        var credits = offer.PointsType == -1 ? Math.Max(0, offer.Points) : 0;
        var points = offer.PointsType == -1 || offer.Points <= 0 ? new Dictionary<int, int>() : new() { [offer.PointsType] = offer.Points };

        return await Buy(habbo, Pricing(), credits, points, new(0, offer.Text, offer.Color, offer.Icon, offer.Effect, offer.Font, offer.DisplayName, offer.Id, false, 0, 0, false));
    }

    /// <summary>Prefix 0 clears the active prefix.</summary>
    public string? SetActivePrefix(int userId, int prefixId)
    {
        using var connection = database.Connection();

        if (prefixId > 0 && connection.ExecuteScalar<int>("SELECT COUNT(*) FROM olympus_users_prefixes WHERE user_id = @userId AND id = @prefixId", new { userId, prefixId }) == 0) {
            return "You don't own that prefix.";
        }

        connection.Execute("UPDATE olympus_users_prefixes SET active = (id = @prefixId) WHERE user_id = @userId", new { userId, prefixId });

        return null;
    }

    public bool DeletePrefix(int userId, int prefixId)
    {
        using var connection = database.Connection();

        return connection.Execute("DELETE FROM olympus_users_prefixes WHERE user_id = @userId AND id = @prefixId", new { userId, prefixId }) > 0;
    }

    public void SaveDecoration(int userId, InfostandDecoration decoration)
    {
        using var connection = database.Connection();
        connection.Execute(
            """
            INSERT INTO olympus_users_infostand (user_id, background, stand, overlay, card_background, border) VALUES (@userId, @Background, @Stand, @Overlay, @CardBackground, @Border)
            ON DUPLICATE KEY UPDATE background = VALUES(background), stand = VALUES(stand), overlay = VALUES(overlay), card_background = VALUES(card_background), border = VALUES(border)
            """,
            new { userId, decoration.Background, decoration.Stand, decoration.Overlay, decoration.CardBackground, decoration.Border });
    }

    private async Task<(OwnedPrefix? Prefix, string? Error)> Buy(Habbo habbo, PrefixPricing pricing, int credits, Dictionary<int, int> points, OwnedPrefix look)
    {
        if (!Begin(habbo.Id)) {
            return (null, null);
        }

        try {
            using var connection = database.Connection();

            if (connection.ExecuteScalar<int>("SELECT COUNT(*) FROM olympus_users_prefixes WHERE user_id = @Id", new { habbo.Id }) >= pricing.MaxOwned) {
                return (null, "You have the most prefixes you can own. Delete one from your inventory first.");
            }

            if (!await Take(habbo.Id, credits, points)) {
                return (null, "You don't have enough to buy this.");
            }

            // The price the inventory shows: the main currency, or credits when the prefix costs only credits.
            var (shown, shownType) = points.Count > 0 ? (points.First().Value, points.First().Key) : (credits, -1);
            var id = connection.ExecuteScalar<int>(
                """
                INSERT INTO olympus_users_prefixes (user_id, text, color, icon, effect, font, display_name, catalog_prefix_id, is_custom, points, points_type, active, purchased_at)
                VALUES (@userId, @Text, @Color, @Icon, @Effect, @Font, @DisplayName, @CatalogPrefixId, @Custom, @shown, @shownType, 0, @now);
                SELECT LAST_INSERT_ID();
                """,
                new { userId = habbo.Id, look.Text, look.Color, look.Icon, look.Effect, look.Font, look.DisplayName, look.CatalogPrefixId, look.Custom, shown, shownType, now = Now() });

            SetActivePrefix(habbo.Id, id);

            return (look with { Id = id, Points = shown, PointsType = shownType }, null);
        }
        finally {
            End(habbo.Id);
        }
    }

    /// <summary>Takes every part of a price or nothing: a part that fails gives back the parts already taken.</summary>
    private async Task<bool> Take(int userId, int credits, Dictionary<int, int> points)
    {
        var parts = new List<(string Currency, int Amount)>();

        if (credits > 0) {
            parts.Add(("credits", credits));
        }

        foreach (var (type, amount) in points.Where(point => point.Value > 0)) {
            if (Rewards.CurrencyName(type) is not { } currency) {
                return false;
            }

            parts.Add((currency, amount));
        }

        var taken = new List<(string Currency, int Amount)>();

        foreach (var part in parts) {
            if (!(await currencies.TakeCurrency(userId, part.Currency, part.Amount)).Succeeded) {
                foreach (var back in taken) {
                    await currencies.GiveCurrency(userId, back.Currency, back.Amount);
                }

                return false;
            }

            taken.Add(part);
        }

        return true;
    }

    private bool Begin(int userId)
    {
        lock (_buying) {
            return _buying.Add(userId);
        }
    }

    private void End(int userId)
    {
        lock (_buying) {
            _buying.Remove(userId);
        }
    }

    // The hotel's word filter, plus words that would pass a player off as staff.
    private bool Blocked(string text)
    {
        if (filter.IsFiltered(text) || filter.CheckBannedWords(text)) {
            return true;
        }

        var blacklist = (settings.GetOptionalValue("olympus.prefix.blacklist") ?? "admin;staff;moderator;supermod;super mod;owner;founder;support")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var lower = text.ToLowerInvariant();
        var folded = Fold(text);

        return blacklist.Any(word => lower.Contains(word.ToLowerInvariant()) || Fold(word) is { Length: > 0 } key && folded.Contains(key));
    }

    // Lower case, accents taken off and invisible characters removed.
    private static string Fold(string text)
    {
        var builder = new StringBuilder();

        foreach (var c in text.Normalize(NormalizationForm.FormKD)) {
            var category = CharUnicodeInfo.GetUnicodeCategory(c);

            if (category is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format)) {
                builder.Append(char.ToLowerInvariant(c));
            }
        }

        return builder.ToString();
    }

    // Invisible format characters could hide a blocked word or fake an empty prefix.
    private static string? CleanText(string? raw, int maxLength)
    {
        var text = (raw ?? "").Trim();

        if (text.Length == 0 || text.Length > maxLength || text.Any(c => IsMarkup(c) || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.Format)) {
            return null;
        }

        return text;
    }

    private static bool ValidIcon(string? icon) => icon is not null && icon.Length <= 16 && !icon.Any(IsMarkup);

    // One colour for the whole text, or one per character.
    private static bool ValidColor(string? color, string text)
    {
        if (string.IsNullOrEmpty(color) || color.Length > 255) {
            return false;
        }

        var parts = color.Split(',');

        return parts.Length <= new StringInfo(text).LengthInTextElements && parts.All(part => HexColor().IsMatch(part));
    }

    private static bool IsMarkup(char c) => char.IsControl(c) || c is '<' or '>';

    private const string PrefixSelect = """
        SELECT id AS Id, text AS Text, color AS Color, icon AS Icon, effect AS Effect, font AS Font, display_name AS DisplayName, catalog_prefix_id AS CatalogPrefixId,
            is_custom AS Custom, points AS Points, points_type AS PointsType, active AS Active FROM olympus_users_prefixes
        """;

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex HexColor();

    private int Now() => (int)time.GetUtcNow().ToUnixTimeSeconds();

    private int Setting(string key, int fallback) => int.TryParse(settings.GetOptionalValue(key), out var value) ? value : fallback;
}
