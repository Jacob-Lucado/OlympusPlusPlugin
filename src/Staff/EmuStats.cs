using System.Diagnostics;
using OlympusPlus.Protocol;
using OlympusPlus.Shared;
using Plus.Communication.Attributes;
using Plus.Communication.Packets;
using Plus.HabboHotel.GameClients;
using Plus.HabboHotel.Rooms;

namespace OlympusPlus.Staff;

/// <summary>
/// The emulator status panel: memory, CPU, threads, players, rooms and the thread pool. PlusEMU has no connection pool
/// numbers and no wired load meter to share, so those parts are sent empty.
/// </summary>
public sealed class EmuStats(IGameClientManager clients, IRoomManager rooms, TimeProvider time)
{
    private const int MemoryHistoryLimit = 90;
    private const int UsersLimit = 500;
    private const int RoomsLimit = 200;

    private readonly Lock _sync = new();
    private readonly Queue<(int Seconds, int UsedMb, int MaxMb)> _memory = new();
    private readonly DateTimeOffset _startedAt = time.GetUtcNow();
    private int _peakPlayers;
    private int _peakSessions;
    private int _lastGcCount;
    private long _lastGcMs;
    private TimeSpan _lastCpu;
    private DateTimeOffset _lastCpuAt;

    public void Write(IOutgoingPacket packet)
    {
        var process = Process.GetCurrentProcess();
        var now = time.GetUtcNow();
        var memory = GC.GetGCMemoryInfo();
        var usedMb = (int)(GC.GetTotalMemory(false) / (1024 * 1024));
        var maxMb = (int)(memory.TotalAvailableMemoryBytes / (1024 * 1024));
        var allocatedMb = (int)(process.WorkingSet64 / (1024 * 1024));
        var sessions = clients.GetClients.Count;
        var players = clients.GetClients.Count(client => client.GetHabbo() is not null);
        var loaded = rooms.GetRooms().ToList();
        var gcCount = GC.CollectionCount(0) + GC.CollectionCount(1) + GC.CollectionCount(2);
        var gcMs = (long)GC.GetTotalPauseDuration().TotalMilliseconds;
        ThreadPool.GetAvailableThreads(out var freeWorkers, out _);
        ThreadPool.GetMaxThreads(out var maxWorkers, out _);

        List<(int Seconds, int UsedMb, int MaxMb)> history;
        int cpuPermille, gcSince, gcMsSince, peakPlayers, peakSessions;

        lock (_sync) {
            if (_memory.Count == 0 || now.ToUnixTimeSeconds() - _memory.Last().Seconds >= 2) {
                _memory.Enqueue(((int)now.ToUnixTimeSeconds(), usedMb, maxMb));

                while (_memory.Count > MemoryHistoryLimit) {
                    _memory.Dequeue();
                }
            }

            history = _memory.ToList();
            var cpu = process.TotalProcessorTime;
            var elapsed = (now - _lastCpuAt).TotalMilliseconds;
            cpuPermille = _lastCpuAt == default || elapsed <= 0 ? 0
                : (int)Math.Clamp((cpu - _lastCpu).TotalMilliseconds / (elapsed * Environment.ProcessorCount) * 1000, 0, 1000);
            _lastCpu = cpu;
            _lastCpuAt = now;
            gcSince = gcCount - _lastGcCount;
            gcMsSince = (int)(gcMs - _lastGcMs);
            _lastGcCount = gcCount;
            _lastGcMs = gcMs;
            peakPlayers = _peakPlayers = Math.Max(_peakPlayers, players);
            peakSessions = _peakSessions = Math.Max(_peakSessions, sessions);
        }

        packet.WriteBoolean(true);
        packet.WriteInteger((int)now.ToUnixTimeSeconds());
        packet.WriteInteger((int)(now - _startedAt).TotalSeconds);
        packet.WriteInteger(usedMb);
        packet.WriteInteger(maxMb);
        packet.WriteInteger(allocatedMb);
        packet.WriteInteger(cpuPermille);
        packet.WriteInteger(process.Threads.Count);
        packet.WriteInteger(players);
        packet.WriteInteger(peakPlayers);
        packet.WriteInteger(loaded.Count);
        packet.WriteInteger(sessions);
        packet.WriteInteger(peakSessions);

        // Connection pool: active, idle, total, waiting, max.
        for (var i = 0; i < 5; i++) {
            packet.WriteInteger(0);
        }

        // The .NET thread pool stands in for the scheduler.
        packet.WriteInteger((int)ThreadPool.PendingWorkItemCount);
        packet.WriteInteger(maxWorkers - freeWorkers);
        packet.WriteInteger(ThreadPool.ThreadCount);
        packet.WriteInteger((int)Math.Min(int.MaxValue, ThreadPool.CompletedWorkItemCount));
        packet.WriteBoolean(true);

        packet.WriteInteger(gcCount);
        packet.WriteInteger((int)gcMs);
        packet.WriteInteger(gcSince);
        packet.WriteInteger(gcMsSince);

        packet.WriteInteger(history.Count);

        foreach (var point in history) {
            packet.WriteInteger(point.Seconds);
            packet.WriteInteger(point.UsedMb);
            packet.WriteInteger(point.MaxMb);
        }

        var users = clients.GetClients.Select(client => client.GetHabbo()).OfType<Plus.HabboHotel.Users.Habbo>().Take(UsersLimit).ToList();
        packet.WriteInteger(users.Count);

        foreach (var habbo in users) {
            packet.WriteInteger(habbo.Id);
            packet.WriteString(habbo.Username);
            packet.WriteString(habbo.Access.PrimaryRole?.Name ?? "");
            packet.WriteInteger(habbo.Credits);
            packet.WriteInteger((int)(habbo.CurrentRoom?.RoomId ?? 0));
        }

        var busiest = loaded.OrderByDescending(room => room.UserCount).Take(RoomsLimit).ToList();
        packet.WriteInteger(busiest.Count);

        foreach (var room in busiest) {
            packet.WriteInteger((int)room.RoomId);
            packet.WriteString(room.Name);
            packet.WriteInteger(room.UserCount);
            packet.WriteInteger(room.GetRoomItemHandler().GetFloor.Count + room.GetRoomItemHandler().GetWall.Count);
        }

        // Wired load: no cap and no rows.
        packet.WriteInteger(0);
        packet.WriteInteger(0);
    }
}

public sealed class EmuStatsComposer(EmuStats? stats) : IServerPacket
{
    public uint MessageId => Outgoing.EmuStats;

    public void Compose(IOutgoingPacket packet)
    {
        if (stats is null) {
            packet.WriteBoolean(false);

            return;
        }

        stats.Write(packet);
    }
}

[PacketId(Incoming.EmuStatsRequest)]
public sealed class EmuStatsRequestEvent(EmuStats stats) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        if (session.GetHabbo() is { } habbo) {
            session.Send(new EmuStatsComposer(habbo.Access.Can(OlympusPermissions.EmuStats) ? stats : null));
        }

        return Task.CompletedTask;
    }
}
