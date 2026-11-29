namespace OlympusPlus.Shared;

/// <summary>
/// The PlusEMU permission key each Olympus staff tool checks. PlusEMU only knows its own keys, so every tool uses the
/// existing key closest to its job.
/// </summary>
public static class OlympusPermissions
{
    /// <summary>Edit the hotel view landing page.</summary>
    public const string HotelViewEdit = "command.update_promotions";

    /// <summary>See the emulator status panel.</summary>
    public const string EmuStats = "command.stats";

    /// <summary>Mention everyone online with <c>@everyone</c>.</summary>
    public const string MentionEveryone = "command.alert";

    /// <summary>Mention every online friend with <c>@friends</c>.</summary>
    public const string MentionFriends = "command.roomalert";

    /// <summary>Edit the fortune wheel prizes.</summary>
    public const string FortuneWheelManage = "fortune_wheel.manage";

    /// <summary>Edit Battle Pass seasons, rewards and tasks.</summary>
    public const string BattlePassManage = "rewardtrack.manage";

    /// <summary>Edit the soundboard's list of sounds.</summary>
    public const string SoundboardManage = "command.update_configuration";
}
