using Plus.Core.Settings;

namespace OlympusPlus;

/// <summary>
/// The hotel time the client resolves day cycles on. The zone comes from the server setting
/// <c>olympus.hotel.timezone</c> and falls back to US Eastern time.
/// </summary>
public sealed class HotelClock(ISettingsManager settings, TimeProvider time)
{
    public const string DefaultTimeZone = "America/New_York";

    public int NowSeconds() => (int)time.GetUtcNow().ToUnixTimeSeconds();

    public string TimeZone()
    {
        var configured = settings.GetOptionalValue("olympus.hotel.timezone");

        if (string.IsNullOrWhiteSpace(configured)) {
            return DefaultTimeZone;
        }

        return TimeZoneInfo.TryFindSystemTimeZoneById(configured.Trim(), out _) ? configured.Trim() : DefaultTimeZone;
    }
}
