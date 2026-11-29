using System.Collections.Concurrent;
using OlympusPlus.Protocol;
using OlympusPlus.Shared;
using Plus.Communication.Attributes;
using Plus.Communication.Packets;
using Plus.HabboHotel.GameClients;
using Plus.HabboHotel.Rooms.Chat;

namespace OlympusPlus.Chat;

/// <summary>
/// GIFs and voice messages reach the room as a normal chat line that starts with a marker, so mutes, flood control and
/// the chat log all apply. The client draws the media only for Klipy GIFs and the hotel's own voice files.
/// </summary>
public static class ChatAttachments
{
    public const string GifMarker = "[gif]";
    public const string VoiceMarker = "[voice]";
    public const int MaxVoiceBytes = 400 * 1024;

    private static readonly string[] KlipyHosts = ["static.klipy.com", "static1.klipy.com", "static2.klipy.com"];

    public static bool IsKlipyUrl(string raw) =>
        raw.Length <= 180 && Uri.TryCreate(raw, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps &&
        string.IsNullOrEmpty(url.UserInfo) && KlipyHosts.Contains(url.Host.ToLowerInvariant());
}

[PacketId(Incoming.SendChatGif)]
public sealed class SendChatGifEvent(IRoomChatService chat) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var url = packet.ReadString().Trim();
        var style = packet.ReadInt();

        if (session.GetHabbo()?.CurrentRoom == null || !ChatAttachments.IsKlipyUrl(url)) {
            return;
        }

        await chat.Chat(session, ChatAttachments.GifMarker + url, style);
    }
}

[PacketId(Incoming.SaveVoice)]
public sealed class SaveVoiceMessageEvent(IRoomChatService chat, UserContent content, TimeProvider time) : IPacketEvent
{
    private static readonly ConcurrentDictionary<int, DateTimeOffset> LastSent = new();
    private static DateTimeOffset _lastPrune;

    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var style = packet.ReadInt();
        var length = packet.ReadInt();

        if (length is <= 0 or > ChatAttachments.MaxVoiceBytes || session.GetHabbo() is not { CurrentRoom: not null } habbo) {
            return;
        }

        var data = new byte[length];
        packet.ReadBytes(data);

        var now = time.GetUtcNow();

        // One voice message every few seconds keeps the disk from filling up.
        if (LastSent.TryGetValue(habbo.Id, out var last) && now - last < TimeSpan.FromSeconds(5) || !UserContent.IsWebm(data)) {
            return;
        }

        LastSent[habbo.Id] = now;

        if (now - _lastPrune > TimeSpan.FromHours(1)) {
            _lastPrune = now;
            content.Prune("voice", TimeSpan.FromDays(7));
        }

        var fileName = $"{habbo.Id}_{now.ToUnixTimeMilliseconds()}.webm";

        if (await content.Save("voice", fileName, data)) {
            await chat.Chat(session, ChatAttachments.VoiceMarker + content.Url("voice", fileName), style);
        }
    }
}
