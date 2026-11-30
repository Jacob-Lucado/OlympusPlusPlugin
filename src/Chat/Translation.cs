using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using OlympusPlus.Protocol;
using Plus.Communication.Attributes;
using Plus.Communication.Packets;
using Plus.Core.Settings;
using Plus.HabboHotel.GameClients;

namespace OlympusPlus.Chat;

/// <summary>
/// Translates chat through the Google Cloud Translation API. The hotel sets its key in olympus.translation.google.key.
/// </summary>
public sealed class TranslationService(ISettingsManager settings, TimeProvider time)
{
    public const int MaxLength = 500;

    // A player may ask for this many translations in each window.
    private const int Burst = 20;
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(10);

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(6) };

    private readonly ConcurrentDictionary<string, IReadOnlyList<(string Code, string Name)>> _languages = new();
    private readonly ConcurrentDictionary<int, Queue<DateTimeOffset>> _recent = new();

    private string? Key => settings.GetOptionalValue("olympus.translation.google.key") is { Length: > 0 } key ? key.Trim() : null;

    private string BaseUrl =>
        (settings.GetOptionalValue("olympus.translation.google.url") is { Length: > 0 } url ? url : "https://translation.googleapis.com/language/translate/v2").TrimEnd('/');

    public async Task<(string Error, IReadOnlyList<(string Code, string Name)> Languages)> Languages(string displayLanguage)
    {
        if (Key is not { } key) return ("Translation is not set up on this hotel.", []);

        var display = Code(displayLanguage) is { Length: > 0 } code ? code : "en";

        if (_languages.TryGetValue(display, out var cached)) return ("", cached);

        try {
            using var response = await Http.GetAsync($"{BaseUrl}/languages?target={Uri.EscapeDataString(display)}&key={Uri.EscapeDataString(key)}");

            if (!response.IsSuccessStatusCode) return ("The translation service did not answer.", []);

            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());

            var list = json.RootElement.GetProperty("data").GetProperty("languages").EnumerateArray()
                .Select(language => (Code: language.GetProperty("language").GetString() ?? "", Name: language.TryGetProperty("name", out var name) ? name.GetString() ?? "" : ""))
                .Where(language => language.Code.Length > 0)
                .Select(language => (language.Code, language.Name.Length > 0 ? language.Name : language.Code))
                .OrderBy(language => language.Item2, StringComparer.OrdinalIgnoreCase)
                .ToList();

            _languages[display] = list;

            return ("", list);
        } catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException) {
            return ("The translation service did not answer.", []);
        }
    }

    public async Task<(string Error, string Translated, string Detected)> Translate(int userId, string text, string target)
    {
        if (Key is not { } key) return ("Translation is not set up on this hotel.", "", "");

        text = text.Trim();
        target = Code(target);

        if (text.Length == 0 || target.Length == 0) return ("Nothing to translate.", "", "");
        if (text.Length > MaxLength) return ("That text is too long to translate.", "", "");
        if (!Allow(userId)) return ("You are translating too fast. Wait a moment.", "", "");

        try {
            using var response = await Http.PostAsync($"{BaseUrl}?key={Uri.EscapeDataString(key)}", new FormUrlEncodedContent([
                new("q", text),
                new("target", target),
                new("format", "text")
            ]));

            if (!response.IsSuccessStatusCode) return ("The translation service did not answer.", "", "");

            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());

            var result = json.RootElement.GetProperty("data").GetProperty("translations")[0];
            var translated = result.GetProperty("translatedText").GetString() ?? "";
            var detected = result.TryGetProperty("detectedSourceLanguage", out var source) ? source.GetString() ?? "" : "";

            return ("", translated, detected);
        } catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException) {
            return ("The translation service did not answer.", "", "");
        }
    }

    private bool Allow(int userId)
    {
        var now = time.GetUtcNow();
        var queue = _recent.GetOrAdd(userId, _ => new Queue<DateTimeOffset>());

        lock (queue) {
            while (queue.Count > 0 && now - queue.Peek() > Window) queue.Dequeue();

            if (queue.Count >= Burst) return false;

            queue.Enqueue(now);

            return true;
        }
    }

    // Language codes are letters with an optional region, as in "pt-BR".
    private static string Code(string value)
    {
        value = value.Trim().Replace('_', '-');

        return value.Length is > 0 and <= 12 && value.All(c => char.IsAsciiLetter(c) || c == '-') ? value : "";
    }
}

public sealed class TranslationLanguagesComposer(string error, IReadOnlyList<(string Code, string Name)> languages) : IServerPacket
{
    public uint MessageId => Outgoing.TranslationLanguages;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteBoolean(error.Length == 0);
        packet.WriteString(error);
        packet.WriteInteger(languages.Count);

        foreach (var (code, name) in languages) {
            packet.WriteString(code);
            packet.WriteString(name);
        }
    }
}

public sealed class TranslationResultComposer(int requestId, string error, string original, string translated, string detected, string target) : IServerPacket
{
    public uint MessageId => Outgoing.TranslationResult;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(requestId);
        packet.WriteBoolean(error.Length == 0);
        packet.WriteString(error);
        packet.WriteString(original);
        packet.WriteString(translated);
        packet.WriteString(detected);
        packet.WriteString(target);
    }
}

[PacketId(Incoming.TranslationLanguagesRequest)]
public sealed class TranslationLanguagesRequestEvent(TranslationService translation) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var display = packet.ReadString();

        if (session.GetHabbo() == null) return;

        var (error, languages) = await translation.Languages(display);

        session.Send(new TranslationLanguagesComposer(error, languages));
    }
}

[PacketId(Incoming.TranslationTextRequest)]
public sealed class TranslationTextRequestEvent(TranslationService translation) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var requestId = packet.ReadInt();
        var text = packet.ReadString();
        var target = packet.ReadString();

        if (session.GetHabbo() is not { } habbo) return;

        var (error, translated, detected) = await translation.Translate(habbo.Id, text, target);

        session.Send(new TranslationResultComposer(requestId, error, text, translated, detected, target));
    }
}
