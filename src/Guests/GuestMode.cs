using System.Collections.Concurrent;
using Dapper;
using Microsoft.Extensions.Logging;
using OlympusPlus.Protocol;
using Plus.Communication.Packets;
using Plus.Database;
using Plus.HabboHotel.GameClients;
using Plus.HabboHotel.Quests;
using Plus.HabboHotel.Users;
using Plus.HabboHotel.Users.Authentication;

namespace OlympusPlus.Guests;

/// <summary>
/// Guest players come from the website's guest visits: the CMS makes the player and writes when the visit ends in
/// website_guest_accounts. In the hotel a guest is counted down, held back from what only members can do, reminded at
/// good moments to make a real account and sent out when the visit is over. The CMS deletes it afterwards.
/// </summary>
public sealed class GuestService(IDatabase database, IGameClientManager clients, TimeProvider time, ILogger<GuestService> logger) : IDisposable
{
    public const string ClaimPath = "/guest/claim";

    // Seconds left at which a guest is told its visit is running out.
    private static readonly int[] TimeWarnings = [3600, 1800, 900, 300, 60];

    // Seconds into a session at which a guest is asked how it likes the hotel.
    private static readonly int[] Nudges = [600, 2700];

    // A guest is shown the same kind of prompt at most this often, so clicking a held-back button twice stays quiet.
    private static readonly TimeSpan PromptCooldown = TimeSpan.FromSeconds(20);

    private readonly ConcurrentDictionary<int, Visit> _online = new();
    private Timer? _timer;
    private bool _tableMissingLogged;

    public void Start() => _timer = new Timer(_ => Tick(), null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(15));

    public void Dispose() => _timer?.Dispose();

    public bool IsGuest(int userId) => _online.ContainsKey(userId);

    public void LoggedIn(Habbo habbo)
    {
        if (Load(habbo.Id) is not { } row) {
            return;
        }

        var visit = new Visit(DateTimeOffset.FromUnixTimeSeconds(row.ExpiresAt), time.GetUtcNow(), (int)(row.ExpiresAt - row.CreatedAt));
        _online[habbo.Id] = visit;

        var left = visit.SecondsLeft(time.GetUtcNow());

        // Warnings already behind this session would only pile up at login.
        foreach (var warning in TimeWarnings.Where(warning => warning >= left)) {
            visit.Sent.TryAdd("time:" + warning, 0);
        }

        if (left <= 0) {
            SendOut(habbo.Id, visit);

            return;
        }

        habbo.Client?.Send(new GuestStatusComposer(left, visit.VisitSeconds, ClaimPath, StartCredits()));
    }

    public void LoggedOut(int userId) => _online.TryRemove(userId, out _);

    /// <summary>Shows the guest why it should make an account now. Returns false when it was shown a moment ago.</summary>
    public bool Prompt(int userId, string reason, string detail = "")
    {
        if (!_online.TryGetValue(userId, out var visit) || clients.GetClientByUserId(userId) is not { } client) {
            return false;
        }

        var now = time.GetUtcNow();

        if (visit.LastPrompt.TryGetValue(reason, out var last) && now - last < PromptCooldown) {
            return false;
        }

        visit.LastPrompt[reason] = now;
        client.Send(new GuestPromptComposer(reason, visit.SecondsLeft(now), detail));

        return true;
    }

    private void Tick()
    {
        try {
            var now = time.GetUtcNow();

            foreach (var (userId, visit) in _online) {
                var left = visit.SecondsLeft(now);

                if (left <= 0) {
                    SendOut(userId, visit);

                    continue;
                }

                if (TimeWarnings.FirstOrDefault(warning => left <= warning && visit.Sent.TryAdd("time:" + warning, 0)) is > 0) {
                    Prompt(userId, "time");

                    continue;
                }

                var played = (now - visit.LoggedInAt).TotalSeconds;

                if (Nudges.FirstOrDefault(nudge => played >= nudge && visit.Sent.TryAdd("nudge:" + nudge, 0)) is > 0) {
                    Prompt(userId, "nudge");
                }
            }
        }
        catch (Exception exception) {
            logger.LogError(exception, "OlympusPlus could not count down guest visits.");
        }
    }

    // Tells the guest its visit is over, then closes the connection once it had a moment to read why.
    private void SendOut(int userId, Visit visit)
    {
        if (!visit.Sent.TryAdd("expired", 0)) {
            return;
        }

        if (clients.GetClientByUserId(userId) is not { } client) {
            return;
        }

        client.Send(new GuestPromptComposer("expired", 0, ""));
        _ = Task.Delay(TimeSpan.FromSeconds(8)).ContinueWith(_ => clients.GetClientByUserId(userId)?.Disconnect());
    }

    private GuestRow? Load(int userId)
    {
        try {
            using var connection = database.Connection();

            return connection.QueryFirstOrDefault<GuestRow>(
                "SELECT expires_at AS ExpiresAt, created_at AS CreatedAt FROM website_guest_accounts WHERE user_id = @userId", new { userId });
        }
        catch (Exception exception) when (exception.Message.Contains("website_guest_accounts")) {
            // A hotel without the website's guest visits has no guests.
            if (!_tableMissingLogged) {
                _tableMissingLogged = true;
                logger.LogInformation("OlympusPlus found no website_guest_accounts table, so guest visits are off.");
            }

            return null;
        }
    }

    private int StartCredits()
    {
        try {
            using var connection = database.Connection();
            var value = connection.ExecuteScalar<string?>("SELECT `value` FROM website_settings WHERE `key` = 'start_credits'");

            return int.TryParse(value, out var credits) && credits > 0 ? credits : 1000;
        }
        catch (Exception) {
            return 1000;
        }
    }

    // Unix seconds, as the CMS writes them.
    private sealed class GuestRow
    {
        public long ExpiresAt { get; init; }
        public long CreatedAt { get; init; }
    }

    private sealed class Visit(DateTimeOffset expiresAt, DateTimeOffset loggedInAt, int visitSeconds)
    {
        private readonly DateTimeOffset _expiresAt = expiresAt;

        public DateTimeOffset LoggedInAt { get; } = loggedInAt;

        public int VisitSeconds { get; } = Math.Max(1, visitSeconds);

        public ConcurrentDictionary<string, byte> Sent { get; } = new();

        public ConcurrentDictionary<string, DateTimeOffset> LastPrompt { get; } = new();

        public int SecondsLeft(DateTimeOffset now) => (int)Math.Max(0, Math.Ceiling((_expiresAt - now).TotalSeconds));
    }
}

public sealed class GuestLogins(GuestService guests) : IAuthenticationTask
{
    public Task UserLoggedIn(Habbo habbo)
    {
        guests.LoggedIn(habbo);

        return Task.CompletedTask;
    }

    public void UserLoggedOut(Habbo habbo) => guests.LoggedOut(habbo.Id);
}

/// <summary>Holds a guest back from what only members can do, and shows it how to become one instead.</summary>
public sealed class GuestPacketFilter(GuestService guests) : IIncomingPacketFilter
{
    // Handler name => the reason the client explains.
    private static readonly Dictionary<string, string> MembersOnly = new()
    {
        ["CreateFlatEvent"] = "room",
        ["InitTradeEvent"] = "trade",
        ["PurchaseFromCatalogEvent"] = "catalog",
        ["PurchaseFromCatalogAsGiftEvent"] = "gift",
        ["PurchaseGroupEvent"] = "group",
        ["MakeOfferEvent"] = "marketplace",
        ["BuyOfferEvent"] = "marketplace",
        ["RequestFriendEvent"] = "friends",
        ["AcceptFriendEvent"] = "friends",
        ["SendRoomInviteEvent"] = "friends",
        ["PurchasePhotoEvent"] = "photo",
        ["PublishPhotoEvent"] = "photo",
        ["RedeemVoucherEvent"] = "voucher",
        ["ChangeUserNameEvent"] = "name",
        ["SaveWardrobeOutfitEvent"] = "wardrobe",
        ["PurchaseBasicMembershipExtensionEvent"] = "club",
        ["PurchaseVipMembershipExtensionEvent"] = "club",
        ["PurchasePrefixEvent"] = "style",
        ["PurchaseCatalogPrefixEvent"] = "style",
        ["PurchaseNickIconEvent"] = "style",
        ["WheelSpinEvent"] = "wheel",
        ["WheelBuySpinEvent"] = "wheel",
        ["ClaimBattlePassTierEvent"] = "battlepass",
        ["GramPublishPhotoEvent"] = "gram",
        ["GramPublishTextEvent"] = "gram",
        ["GramCommentEvent"] = "gram",
        ["CustomBadgeSaveEvent"] = "badges",
        ["SaveVoiceMessageEvent"] = "voice"
    };

    public bool Allows(GameClient session, IPacketEvent packetEvent)
    {
        if (session.GetHabbo() is not { } habbo || !guests.IsGuest(habbo.Id) || !MembersOnly.TryGetValue(packetEvent.GetType().Name, out var reason)) {
            return true;
        }

        guests.Prompt(habbo.Id, reason);

        return false;
    }
}

/// <summary>An unlocked achievement is a good moment to say a guest loses it when the visit ends.</summary>
public sealed class GuestAchievements(GuestService guests) : IProgressListener
{
    public void Progressed(GameClient session, string actionType, int amount, string? parameter)
    {
        if (actionType == RewardTrackActions.UnlockAchievement && session.GetHabbo() is { } habbo && guests.IsGuest(habbo.Id)) {
            guests.Prompt(habbo.Id, "achievement", parameter ?? "");
        }
    }
}

public sealed class GuestStatusComposer(int secondsLeft, int visitSeconds, string claimPath, int startCredits) : IServerPacket
{
    public uint MessageId => Outgoing.GuestStatus;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(secondsLeft);
        packet.WriteInteger(visitSeconds);
        packet.WriteString(claimPath);
        packet.WriteInteger(startCredits);
    }
}

public sealed class GuestPromptComposer(string reason, int secondsLeft, string detail) : IServerPacket
{
    public uint MessageId => Outgoing.GuestPrompt;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteString(reason);
        packet.WriteInteger(secondsLeft);
        packet.WriteString(detail);
    }
}
