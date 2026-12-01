using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using OlympusPlus.Protocol;
using Plus.Communication.Attributes;
using Plus.Communication.Packets;
using Plus.HabboHotel.GameClients;
using Plus.HabboHotel.Users;
using Plus.HabboHotel.Users.Authentication;

namespace OlympusPlus.Credits;

/// <summary>
/// Keeps the Olympus UI credits in the client. Right after login the server sends a random nonce and the client
/// answers with HMAC-SHA256 of it, keyed with the SHA-256 of its credits. A client whose credits were changed or
/// removed answers with the wrong key and is disconnected. Other clients on the hotel don't know the packet and stay
/// silent, so a missing answer is left alone.
/// </summary>
public sealed class CreditsCheck(ILogger<CreditsCheck> logger)
{
    /// <summary>The SHA-256 of the canonical JSON of the credits in the client's credits.ts.</summary>
    public const string ExpectedDigest = "b5c69e2837a62ab5e80cab2ba4d573a6d9b75888f7d5d053d6cd84989a9e7efe";

    private readonly ConcurrentDictionary<int, string> _pending = new();

    public void Challenge(Habbo habbo)
    {
        if (habbo.Client is not { } client) {
            return;
        }

        var nonce = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        _pending[habbo.Id] = nonce;
        client.Send(new CreditsChallengeComposer(nonce));
    }

    public void Forget(int userId) => _pending.TryRemove(userId, out _);

    /// <summary>True when the answer matches. Each nonce is answered once.</summary>
    public bool Verify(int userId, string answer)
    {
        if (!_pending.TryRemove(userId, out var nonce)) {
            return false;
        }

        var expected = Encoding.ASCII.GetBytes(Answer(nonce));

        return CryptographicOperations.FixedTimeEquals(expected, Encoding.ASCII.GetBytes(answer.Trim().ToLowerInvariant()));
    }

    public static string Answer(string nonce) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(ExpectedDigest), Encoding.UTF8.GetBytes(nonce)));

    public void Passed(Habbo habbo) => logger.LogDebug("{user} passed the Olympus UI credits check.", habbo.Username);

    public void Failed(GameClient session)
    {
        logger.LogWarning("OlympusPlus disconnected {user}: the client's Olympus UI credits were changed.", session.GetHabbo()?.Username ?? "?");
        session.Disconnect();
    }
}

public sealed class CreditsLogins(CreditsCheck check) : IAuthenticationTask
{
    public Task UserLoggedIn(Habbo habbo)
    {
        check.Challenge(habbo);

        return Task.CompletedTask;
    }

    public void UserLoggedOut(Habbo habbo) => check.Forget(habbo.Id);
}

public sealed class CreditsChallengeComposer(string nonce) : IServerPacket
{
    public uint MessageId => Outgoing.CreditsChallenge;

    public void Compose(IOutgoingPacket packet) => packet.WriteString(nonce);
}

[PacketId(Incoming.CreditsResponse)]
public sealed class CreditsResponseEvent(CreditsCheck check) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var answer = packet.ReadString();

        // An answer without a pending challenge is a replay or a second answer: neither proves the credits are there.
        if (session.GetHabbo() is not { } habbo) {
            return Task.CompletedTask;
        }

        if (check.Verify(habbo.Id, answer)) {
            check.Passed(habbo);
        }
        else {
            check.Failed(session);
        }

        return Task.CompletedTask;
    }
}
