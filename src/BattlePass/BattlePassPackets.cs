using OlympusPlus.Protocol;
using OlympusPlus.Shared;
using Plus.Communication.Attributes;
using Plus.Communication.Packets;
using Plus.HabboHotel.GameClients;
using Plus.HabboHotel.Quests;
using Plus.HabboHotel.Rooms;
using Plus.HabboHotel.Rooms.Chat;
using Plus.HabboHotel.Users;
using Plus.HabboHotel.Users.Authentication;

namespace OlympusPlus.BattlePass;

public sealed class BattlePassComposer(BattlePassService pass, Habbo habbo) : IServerPacket
{
    public uint MessageId => Outgoing.BattlePass;

    public void Compose(IOutgoingPacket packet)
    {
        if (pass.Active() is not { } season) {
            packet.WriteBoolean(false);

            return;
        }

        var state = pass.State(habbo.Id, season);
        var xp = pass.Xp(season, state);
        var premium = BattlePassService.IsPremium(habbo);

        packet.WriteBoolean(true);
        packet.WriteInteger(season.Id);
        packet.WriteString(season.Name);
        packet.WriteString(season.Description);
        packet.WriteInteger(season.EndsAt);
        packet.WriteInteger(xp);
        packet.WriteInteger(state.LoginDays);
        packet.WriteInteger(state.OnlineMinutes);
        packet.WriteInteger(pass.XpPerLogin);
        packet.WriteInteger(pass.XpPerHour);
        packet.WriteBoolean(premium);
        packet.WriteInteger(season.Tiers.Count);

        foreach (var tier in season.Tiers) {
            var claimed = state.Claimed.Contains((tier.Level, tier.Premium));

            packet.WriteInteger(tier.Level);
            packet.WriteBoolean(tier.Premium);
            packet.WriteInteger(tier.XpRequired);
            packet.WriteString(tier.RewardType);
            packet.WriteInteger(tier.Amount);
            packet.WriteInteger(tier.PointsType);
            // The client draws a furni reward from its name.
            packet.WriteString(tier.RewardType == "furni" ? pass.Furni(tier.Data)?.ItemName ?? tier.Data : tier.Data);
            packet.WriteBoolean(!claimed && xp >= tier.XpRequired && (premium || !tier.Premium));
            packet.WriteBoolean(claimed);
        }

        packet.WriteInteger(season.Tasks.Count);

        foreach (var task in season.Tasks) {
            packet.WriteInteger(task.Id);
            packet.WriteString(task.Type);
            packet.WriteString(task.Title);
            packet.WriteString(task.Description);
            packet.WriteInteger(BattlePassService.Progress(task, state));
            WriteLevels(packet, task.Levels);
        }
    }

    public static void WriteLevels(IOutgoingPacket packet, IReadOnlyList<BattlePassLevel> levels)
    {
        packet.WriteInteger(levels.Count);

        foreach (var level in levels) {
            packet.WriteInteger(level.Goal);
            packet.WriteInteger(level.Points);
        }
    }
}

public sealed class BattlePassAdminComposer(int result, IReadOnlyList<BattlePassSeason> seasons) : IServerPacket
{
    public const int Loaded = 0;
    public const int Saved = 1;
    public const int Rejected = 2;

    public uint MessageId => Outgoing.BattlePassAdmin;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(result);
        packet.WriteInteger(seasons.Count);

        foreach (var season in seasons) {
            packet.WriteInteger(season.Id);
            packet.WriteString(season.Name);
            packet.WriteString(season.Description);
            packet.WriteInteger(season.StartsAt);
            packet.WriteInteger(season.EndsAt);
            packet.WriteInteger(season.Tiers.Count);

            foreach (var tier in season.Tiers) {
                packet.WriteInteger(tier.Id);
                packet.WriteInteger(tier.Level);
                packet.WriteBoolean(tier.Premium);
                packet.WriteInteger(tier.XpRequired);
                packet.WriteString(tier.RewardType);
                packet.WriteInteger(tier.Amount);
                packet.WriteInteger(tier.PointsType);
                packet.WriteString(tier.Data);
            }

            packet.WriteInteger(season.Tasks.Count);

            foreach (var task in season.Tasks) {
                packet.WriteInteger(task.Id);
                packet.WriteString(task.Type);
                packet.WriteString(task.Title);
                packet.WriteString(task.Description);
                BattlePassComposer.WriteLevels(packet, task.Levels);
            }
        }
    }
}

[PacketId(Incoming.RequestBattlePass)]
public sealed class RequestBattlePassEvent(BattlePassService pass) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        if (session.GetHabbo() is { } habbo) {
            pass.Touch(habbo.Id);
            session.Send(new BattlePassComposer(pass, habbo));
        }

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.ClaimBattlePassTier)]
public sealed class ClaimBattlePassTierEvent(BattlePassService pass) : IPacketEvent
{
    public async Task Parse(GameClient session, IIncomingPacket packet)
    {
        var level = packet.ReadInt();
        var premium = packet.ReadInt() == 1;

        if (session.GetHabbo() is not { } habbo) {
            return;
        }

        await pass.Claim(habbo, level, premium);
        session.Send(new BattlePassComposer(pass, habbo));
    }
}

[PacketId(Incoming.RequestBattlePassAdmin)]
public sealed class RequestBattlePassAdminEvent(BattlePassService pass) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        if (session.GetHabbo()?.Access.Can(OlympusPermissions.BattlePassManage) == true) {
            session.Send(new BattlePassAdminComposer(BattlePassAdminComposer.Loaded, pass.Seasons));
        }

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.SaveBattlePassSeason)]
public sealed class SaveBattlePassSeasonEvent(BattlePassService pass) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var id = packet.ReadInt();
        var name = packet.ReadString();
        var description = packet.ReadString();
        var startsAt = packet.ReadInt();
        var endsAt = packet.ReadInt();

        if (session.GetHabbo() is { } habbo && habbo.Access.Can(OlympusPermissions.BattlePassManage)) {
            BattlePassAdmin.Answer(session, pass, habbo, pass.SaveSeason(id, name, description, startsAt, endsAt) > 0);
        }

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.SaveBattlePassTiers)]
public sealed class SaveBattlePassTiersEvent(BattlePassService pass) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var seasonId = packet.ReadInt();
        var count = packet.ReadInt();

        if (session.GetHabbo() is not { } habbo || !habbo.Access.Can(OlympusPermissions.BattlePassManage)) {
            return Task.CompletedTask;
        }

        if (count is < 0 or > BattlePassService.MaxTiers) {
            BattlePassAdmin.Answer(session, pass, habbo, false);

            return Task.CompletedTask;
        }

        var tiers = new List<BattlePassTier>(count);

        for (var i = 0; i < count; i++) {
            tiers.Add(new(packet.ReadInt(), packet.ReadInt(), packet.ReadInt() == 1, packet.ReadInt(), packet.ReadString(), packet.ReadInt(), packet.ReadInt(), packet.ReadString()));
        }

        BattlePassAdmin.Answer(session, pass, habbo, pass.SaveTiers(seasonId, tiers));

        return Task.CompletedTask;
    }
}

[PacketId(Incoming.SaveBattlePassTasks)]
public sealed class SaveBattlePassTasksEvent(BattlePassService pass) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        var seasonId = packet.ReadInt();
        var count = packet.ReadInt();

        if (session.GetHabbo() is not { } habbo || !habbo.Access.Can(OlympusPermissions.BattlePassManage)) {
            return Task.CompletedTask;
        }

        if (count is < 0 or > BattlePassService.MaxTasks) {
            BattlePassAdmin.Answer(session, pass, habbo, false);

            return Task.CompletedTask;
        }

        var tasks = new List<BattlePassTask>(count);

        for (var i = 0; i < count; i++) {
            var id = packet.ReadInt();
            var type = packet.ReadString();
            var title = packet.ReadString();
            var description = packet.ReadString();
            var levelCount = packet.ReadInt();

            if (levelCount is < 0 or > BattlePassService.MaxTaskLevels) {
                BattlePassAdmin.Answer(session, pass, habbo, false);

                return Task.CompletedTask;
            }

            var levels = new List<BattlePassLevel>(levelCount);

            for (var j = 0; j < levelCount; j++) {
                levels.Add(new(packet.ReadInt(), packet.ReadInt()));
            }

            tasks.Add(new(id, type, title, description, levels));
        }

        BattlePassAdmin.Answer(session, pass, habbo, pass.SaveTasks(seasonId, tasks));

        return Task.CompletedTask;
    }
}

internal static class BattlePassAdmin
{
    /// <summary>The editor reloads from the answer, and the staff member's own window shows the change at once.</summary>
    public static void Answer(GameClient session, BattlePassService pass, Habbo habbo, bool saved)
    {
        session.Send(new BattlePassAdminComposer(saved ? BattlePassAdminComposer.Saved : BattlePassAdminComposer.Rejected, pass.Seasons));

        if (saved) {
            session.Send(new BattlePassComposer(pass, habbo));
        }
    }
}

/// <summary>Counts login days and online time from the moment a player logs in until they leave.</summary>
public sealed class BattlePassSessions(BattlePassService pass) : IAuthenticationTask
{
    public Task UserLoggedIn(Habbo habbo)
    {
        pass.LoggedIn(habbo.Id);

        return Task.CompletedTask;
    }

    public void UserLoggedOut(Habbo habbo) => pass.LoggedOut(habbo.Id);
}

public sealed class BattlePassProgress(BattlePassService pass) : IProgressListener
{
    private static readonly Dictionary<string, string> TaskTypes = new()
    {
        [RewardTrackActions.Dance] = "dance",
        [RewardTrackActions.Wave] = "wave",
        [RewardTrackActions.GiveRespect] = "respect",
        [RewardTrackActions.BuyFromCatalogue] = "purchase",
        [RewardTrackActions.AcceptFriend] = "add_friend",
        [RewardTrackActions.CompleteTrade] = "trade",
        [RewardTrackActions.PurchasePhoto] = "photo",
        [RewardTrackActions.RateRoom] = "vote_room",
        [RewardTrackActions.UnlockAchievement] = "achievement"
    };

    public void Progressed(GameClient session, string actionType, int amount, string? parameter)
    {
        if (TaskTypes.TryGetValue(actionType, out var type) && session.GetHabbo() is { } habbo && pass.Count(habbo.Id, type, amount)) {
            session.Send(new BattlePassComposer(pass, habbo));
        }
    }
}

public sealed class BattlePassChat(BattlePassService pass) : IRoomChatListener
{
    public void Said(GameClient session, Room room, string message, bool shout)
    {
        if (session.GetHabbo() is { } habbo && pass.Count(habbo.Id, "chat")) {
            session.Send(new BattlePassComposer(pass, habbo));
        }
    }
}

public sealed class BattlePassRoomEntry(BattlePassService pass) : IRoomEntryListener
{
    public void Entered(GameClient session, Room room)
    {
        if (session.GetHabbo() is { } habbo && pass.CountRoomVisit(habbo.Id, (int)room.RoomId)) {
            session.Send(new BattlePassComposer(pass, habbo));
        }
    }
}
