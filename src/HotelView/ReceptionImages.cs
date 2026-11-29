using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using OlympusPlus.Protocol;
using OlympusPlus.Shared;
using Plus.Communication.Attributes;
using Plus.Communication.Packets;
using Plus.Core.Settings;
using Plus.HabboHotel.GameClients;

namespace OlympusPlus.HotelView;

/// <summary>
/// The artwork staff pick for the hotel view lives in the client's images/reception folder. Staff who edit the hotel
/// view can list it and upload new images in chunks that fit a game packet.
/// </summary>
public sealed partial class ReceptionImageService(ISettingsManager settings)
{
    public const int MaxBytes = 5 * 1024 * 1024;

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_-]{0,63}\\.(png|gif|jpg|jpeg|webp)$")]
    private static partial Regex NamePattern();

    private readonly ConcurrentDictionary<(int UserId, string Name), MemoryStream> _uploads = new();

    /// <summary>The images/reception folder on the machine that serves the client's images.</summary>
    public string? Directory =>
        settings.GetOptionalValue("olympus.reception.directory") is { Length: > 0 } directory && System.IO.Directory.Exists(directory) ? directory : null;

    public static bool IsName(string name) => NamePattern().IsMatch(name);

    public IReadOnlyList<string> Names() =>
        Directory is { } folder
            ? System.IO.Directory.EnumerateFiles(folder).Select(Path.GetFileName).OfType<string>().Where(IsName).Order(StringComparer.OrdinalIgnoreCase).ToList()
            : [];

    /// <summary>Adds one chunk and returns the error code, the bytes held and whether the file is now written.</summary>
    public async Task<(string Error, int Received, bool Complete)> Upload(int userId, string name, int total, int offset, byte[] chunk)
    {
        if (Directory is not { } folder) return ("not_configured", 0, false);
        if (!IsName(name)) return ("invalid_name", 0, false);
        if (total is <= 0 or > MaxBytes) return ("too_large", 0, false);

        var key = (userId, name);

        if (offset == 0) {
            if (File.Exists(Path.Combine(folder, name))) return ("name_taken", 0, false);

            _uploads[key] = new MemoryStream(total);
        }

        if (!_uploads.TryGetValue(key, out var buffer) || buffer.Length != offset || offset + chunk.Length > total) {
            _uploads.TryRemove(key, out _);

            return ("upload_interrupted", 0, false);
        }

        buffer.Write(chunk);

        if (buffer.Length < total) return ("", (int)buffer.Length, false);

        _uploads.TryRemove(key, out _);

        var data = buffer.ToArray();

        if (!(UserContent.IsPng(data) || UserContent.IsGif(data) || UserContent.IsJpeg(data) || IsWebp(data))) return ("invalid_image", 0, false);

        await File.WriteAllBytesAsync(Path.Combine(folder, name), data);
        await WriteManifest(folder);

        return ("", total, true);
    }

    private static bool IsWebp(byte[] data) => data.Length > 12 && data[0] == 'R' && data[1] == 'I' && data[2] == 'F' && data[3] == 'F' && data[8] == 'W' && data[9] == 'E';

    /// <summary>The client falls back to manifest.json when it cannot ask the emulator, so it lists every image too.</summary>
    private async Task WriteManifest(string folder) => await File.WriteAllTextAsync(Path.Combine(folder, "manifest.json"), JsonSerializer.Serialize(Names()));
}

public sealed class ReceptionImagesComposer(bool available, bool uploadEnabled, IReadOnlyList<string> names) : IServerPacket
{
    public uint MessageId => Outgoing.ReceptionImages;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteBoolean(available);
        packet.WriteBoolean(uploadEnabled);
        packet.WriteInteger(ReceptionImageService.MaxBytes);
        packet.WriteInteger(names.Count);

        foreach (var name in names) packet.WriteString(name);
    }
}

public sealed class ReceptionImageResultComposer(string error, string name, int received, bool complete) : IServerPacket
{
    public uint MessageId => Outgoing.ReceptionImageResult;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteBoolean(error.Length == 0);
        packet.WriteString(error);
        packet.WriteString(error switch
        {
            "not_configured" => "The hotel view image folder is not set up on this hotel.",
            "invalid_name" => "Use letters, numbers, - and _ in the file name.",
            "too_large" => "The image is larger than 5 MB.",
            "name_taken" => "An image with that name already exists.",
            "invalid_image" => "That file is not an image.",
            "forbidden" => "You can't upload hotel view images.",
            "upload_interrupted" => "The upload was interrupted.",
            _ => ""
        });
        packet.WriteString(name);
        packet.WriteInteger(received);
        packet.WriteBoolean(complete);
    }
}

[PacketId(Incoming.ReceptionImagesRequest)]
public sealed class ReceptionImagesRequestEvent(ReceptionImageService service) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var available = service.Directory != null;
        var canUpload = available && session.GetHabbo()?.Access.Can(OlympusPermissions.HotelViewEdit) == true;

        session.Send(new ReceptionImagesComposer(available, canUpload, service.Names()));

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.ReceptionImageUpload)]
public sealed class ReceptionImageUploadEvent(ReceptionImageService service) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var name = packet.ReadString().Trim();
        var total = packet.ReadInt();
        var offset = packet.ReadInt();
        var length = packet.ReadInt();

        if (session.GetHabbo() is not { } habbo) return;

        if (!habbo.Access.Can(OlympusPermissions.HotelViewEdit)) {
            session.Send(new ReceptionImageResultComposer("forbidden", name, 0, false));

            return;
        }

        if (length is <= 0 or > 410_000) {
            session.Send(new ReceptionImageResultComposer("upload_interrupted", name, 0, false));

            return;
        }

        var chunk = new byte[length];
        packet.ReadBytes(chunk);

        var (error, received, complete) = await service.Upload(habbo.Id, name, total, offset, chunk);

        session.Send(new ReceptionImageResultComposer(error, name, received, complete));
    }
}
