using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Plus.HabboHotel.Users;
using Plus.HabboHotel.Users.Grants;

namespace OlympusPlus.Shared;

/// <summary>
/// Gives a reward described in staff-written JSON: <c>badgeCode</c>, <c>furniId</c> (a furniture id) and
/// <c>currencyType</c> with <c>currencyAmount</c>. Currency types are Habbo's: -1 credits, 0 duckets, 5 diamonds,
/// 103 or 105 GOTW points. A field that is missing or of the wrong type gives nothing.
/// </summary>
public sealed class Rewards(IUserGrantService grants, IWebFurniService furni, IUserMaintenanceService currencies, ILogger<Rewards> logger)
{
    public async Task Give(int userId, JsonObject? reward, string reason)
    {
        if (reward is null || userId <= 0) {
            return;
        }

        if (Text(reward, "badgeCode") is { Length: > 0 } badge) {
            Log(await grants.GiveBadge(userId, badge), "badge", reason);
        }

        if (PositiveInt(reward, "furniId") is > 0 and var baseId) {
            Log(await furni.Deliver(userId, null, baseId, 1), "furni", reason);
        }

        if (PositiveInt(reward, "currencyAmount") is > 0 and var amount && CurrencyName(Int(reward, "currencyType")) is { } currency) {
            Log(await currencies.GiveCurrency(userId, currency, amount), "currency", reason);
        }
    }

    public static string? CurrencyName(int? type) => type switch
    {
        -1 => "credits",
        0 => "duckets",
        5 => "diamonds",
        103 or 105 => "gotw",
        _ => null
    };

    public static string Text(JsonObject? node, string key) =>
        node?[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text.Trim() : "";

    public static int? Int(JsonObject? node, string key)
    {
        if (node?[key] is not JsonValue value) {
            return null;
        }

        if (value.TryGetValue<int>(out var number)) {
            return number;
        }

        return value.TryGetValue<double>(out var real) ? (int)real : value.TryGetValue<string>(out var text) && int.TryParse(text, out var parsed) ? parsed : null;
    }

    public static int PositiveInt(JsonObject? node, string key) => Math.Max(0, Int(node, key) ?? 0);

    private void Log(GrantOutcome outcome, string kind, string reason)
    {
        if (!outcome.Succeeded) {
            logger.LogWarning("OlympusPlus could not give a {kind} for {reason}: {error}", kind, reason, outcome.Detail ?? outcome.Code);
        }
    }
}
