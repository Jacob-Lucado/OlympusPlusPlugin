using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Plus.Communication.Http;
using Plus.Core.Settings;

namespace OlympusPlus.Shared;

/// <summary>
/// Files players upload: voice messages, Gram photos, custom badges and hotel view images. They are saved under the
/// emulator's folder and served by its web server at /usercontent/{kind}/{file}.
/// </summary>
public sealed partial class UserContent(ISettingsManager settings, ILogger<UserContent> logger)
{
    public static readonly IReadOnlyDictionary<string, string> Kinds = new Dictionary<string, string>
    {
        ["voice"] = "audio/webm",
        ["gram"] = "image/png",
        ["badges"] = "image/gif",
        ["reception"] = "image/png"
    };

    [GeneratedRegex("^[A-Za-z0-9_-]{1,80}\\.(webm|png|gif|jpg)$")]
    private static partial Regex FileNamePattern();

    public static bool IsFileName(string name) => FileNamePattern().IsMatch(name);

    public string Root => Path.GetFullPath(settings.GetOptionalValue("olympus.usercontent.directory") is { Length: > 0 } directory ? directory : "usercontent");

    /// <summary>The address players load files from. Set it to the public address when the web server sits behind a proxy.</summary>
    public string BaseUrl
    {
        get {
            var url = settings.GetOptionalValue("olympus.usercontent.url") is { Length: > 0 } configured ? configured : "http://127.0.0.1:8080/usercontent/";

            return url.EndsWith('/') ? url : url + "/";
        }
    }

    public string Url(string kind, string fileName) => $"{BaseUrl}{kind}/{fileName}";

    public string? PathFor(string kind, string fileName)
    {
        if (!Kinds.ContainsKey(kind) || !IsFileName(fileName)) return null;

        return Path.Combine(Root, kind, fileName);
    }

    public async Task<bool> Save(string kind, string fileName, ReadOnlyMemory<byte> data)
    {
        if (PathFor(kind, fileName) is not { } path) return false;

        try {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, data.ToArray());

            return true;
        }
        catch (Exception exception) {
            logger.LogWarning(exception, "OlympusPlus could not save {kind}/{file}", kind, fileName);

            return false;
        }
    }

    public void Delete(string kind, string fileName)
    {
        if (PathFor(kind, fileName) is { } path && File.Exists(path)) {
            try { File.Delete(path); }
            catch (IOException) { }
        }
    }

    /// <summary>Removes files of a kind older than the given age.</summary>
    public void Prune(string kind, TimeSpan age)
    {
        var folder = Path.Combine(Root, kind);

        if (!Directory.Exists(folder)) return;

        foreach (var file in Directory.EnumerateFiles(folder)) {
            try {
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > age) File.Delete(file);
            }
            catch (IOException) { }
        }
    }

    public static bool IsWebm(ReadOnlySpan<byte> data) => data.Length > 4 && data[0] == 0x1A && data[1] == 0x45 && data[2] == 0xDF && data[3] == 0xA3;

    public static bool IsPng(ReadOnlySpan<byte> data) => data.Length > 8 && data[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });

    public static bool IsGif(ReadOnlySpan<byte> data) => data.Length > 6 && data[0] == 'G' && data[1] == 'I' && data[2] == 'F' && data[3] == '8';

    public static bool IsJpeg(ReadOnlySpan<byte> data) => data.Length > 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF;
}

public sealed class UserContentEndpoints(UserContent content) : IWebEndpoints
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/usercontent/{kind}/{file}", (string kind, string file, HttpContext context) =>
        {
            if (content.PathFor(kind, file) is not { } path || !File.Exists(path)) {
                return Results.NotFound();
            }

            var type = Path.GetExtension(file) switch
            {
                ".webm" => "audio/webm",
                ".gif" => "image/gif",
                ".jpg" => "image/jpeg",
                _ => "image/png"
            };

            // Files are named once and never change, and other sites may show them.
            context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
            context.Response.Headers.AccessControlAllowOrigin = "*";

            return Results.File(path, type);
        });
    }
}
