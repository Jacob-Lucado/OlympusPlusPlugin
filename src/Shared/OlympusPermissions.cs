namespace OlympusPlus.Shared;

/// <summary>
/// The PlusEMU permission key each Olympus staff tool checks. PlusEMU only knows its own keys, so every tool uses the
/// existing key closest to its job.
/// </summary>
public static class OlympusPermissions
{
    /// <summary>Edit the hotel view landing page.</summary>
    public const string HotelViewEdit = "command.update_promotions";
}
