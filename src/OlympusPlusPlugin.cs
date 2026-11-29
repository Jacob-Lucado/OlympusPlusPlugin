using Microsoft.Extensions.Logging;
using OlympusPlus.Database;
using OlympusPlus.FortuneWheel;
using OlympusPlus.HotelView;
using Plus.Plugins;

namespace OlympusPlus;

/// <summary>The server side of the OlympusPlus client: creates its tables when the emulator starts.</summary>
public sealed class OlympusPlusPlugin(OlympusSchema schema, HotelViewLanding landing, FortuneWheelService wheel, ILogger<OlympusPlusPlugin> logger) : IPlugin
{
    public void Start()
    {
        schema.Prepare();
        landing.Start();
        wheel.Reload();
        logger.LogInformation("OlympusPlus is ready.");
    }
}
