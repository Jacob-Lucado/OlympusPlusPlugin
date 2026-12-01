using Microsoft.Extensions.DependencyInjection;
using OlympusPlus.Database;
using Plus.Plugins;

namespace OlympusPlus;

public sealed class OlympusPlusDefinition : IPluginDefinition
{
    public string Name => "OlympusPlus";
    public string Author => "Jacob Lucado";
    public Version Version => new(0, 1, 0);
    public Type PluginClass => typeof(OlympusPlusPlugin);

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<OlympusSchema>();
        services.AddSingleton<HotelClock>();
        services.AddSingleton<Rooms.RoomSurfaceStyleStore>();
        services.AddSingleton<Rooms.RoomAmbientStore>();
        services.AddSingleton<Rooms.FurniStyleStore>();
        services.AddSingleton<Shared.Rewards>();
        services.AddSingleton<HotelView.HotelViewLanding>();
        services.AddSingleton<Catalog.RareValues>();
        services.AddSingleton<Badges.BadgeLeaderboard>();
        services.AddSingleton<Staff.EmuStats>();
        services.AddSingleton<Mentions.MentionService>();
        services.AddSingleton<FortuneWheel.FortuneWheelService>();
        services.AddSingleton<Identity.IdentityService>();
        services.AddSingleton<Identity.IdentitySync>();
        services.AddSingleton<BattlePass.BattlePassService>();
        services.AddSingleton<Rooms.RoomYouTubeService>();
        services.AddSingleton<Rooms.SoundboardService>();
        services.AddSingleton<Shared.UserContent>();
        services.AddSingleton<Gram.GramService>();
        services.AddSingleton<Gram.GramBroadcaster>();
        services.AddSingleton<Badges.CustomBadgeService>();
        services.AddSingleton<HotelView.ReceptionImageService>();
        services.AddSingleton<Shared.StaffGrants>();
        services.AddSingleton<Chat.TranslationService>();
        services.AddSingleton<Identity.DiscordLinkService>();
        services.AddSingleton<Staff.HousekeepingService>();
        services.AddSingleton<Catalog.CatalogAdminService>();
        services.AddSingleton<Catalog.FurniEditorService>();
        services.AddSingleton<Badges.BadgeAdminService>();
        services.AddSingleton<Rooms.WalkTileService>();
        services.AddSingleton<Credits.CreditsCheck>();
        services.AddSingleton<Guests.GuestService>();
    }
}
