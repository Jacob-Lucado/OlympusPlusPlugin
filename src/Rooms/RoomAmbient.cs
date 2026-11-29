using System.Globalization;
using System.Text;
using Dapper;
using OlympusPlus.Database;
using OlympusPlus.Protocol;
using Plus.Communication.Attributes;
using Plus.Communication.Packets;
using Plus.Database;
using Plus.HabboHotel.GameClients;
using Plus.HabboHotel.Rooms;

namespace OlympusPlus.Rooms;

/// <summary>
/// The colour grading of one moment. The colour is a 0xRRGGBB multiplier; brightness, saturation and contrast are
/// percents, and 100 leaves the room as it is.
/// </summary>
public sealed record AmbientGrade
{
    public const int NeutralColor = 0xFFFFFF;

    // The floors keep a room from being graded to black: brightness stops at 30 %, and the brightest channel of a
    // tint stops where the darkest moodlight does.
    private const int MinTintChannel = 76;

    public AmbientGrade(int color, int brightness, int saturation, int contrast)
    {
        Color = LiftTint(color is < 0 or > 0xFFFFFF ? NeutralColor : color);
        Brightness = Math.Clamp(brightness, 30, 150);
        Saturation = Math.Clamp(saturation, 0, 200);
        Contrast = Math.Clamp(contrast, 50, 150);
    }

    public int Color { get; }
    public int Brightness { get; }
    public int Saturation { get; }
    public int Contrast { get; }

    public static AmbientGrade Neutral { get; } = new(NeutralColor, 100, 100, 100);

    // Rounded the same way as the client, so both sides settle on the same colour.
    private static int LiftTint(int color)
    {
        var red = (color >> 16) & 0xFF;
        var green = (color >> 8) & 0xFF;
        var blue = color & 0xFF;
        var max = Math.Max(red, Math.Max(green, blue));

        if (max >= MinTintChannel) {
            return color;
        }

        if (max == 0) {
            return (MinTintChannel << 16) | (MinTintChannel << 8) | MinTintChannel;
        }

        return (Lift(red, max) << 16) | (Lift(green, max) << 8) | Lift(blue, max);
    }

    private static int Lift(int channel, int max) => (int)Math.Round((double)channel * MinTintChannel / max, MidpointRounding.AwayFromZero);
}

public sealed record AmbientKeyframe(int Minute, AmbientGrade Grade);

/// <summary>A room's grading: one fixed grade, or a day cycle the client blends between keyframes on hotel time.</summary>
public sealed class RoomAmbient
{
    public const int ModeFixed = 0;
    public const int ModeSchedule = 1;
    public const int MaxKeyframes = 8;

    public RoomAmbient(bool enabled, int mode, AmbientGrade fixedGrade, IEnumerable<AmbientKeyframe> keyframes)
    {
        Enabled = enabled;
        Fixed = fixedGrade;
        Keyframes = Normalize(keyframes);
        // A cycle without keyframes has nothing to blend.
        Mode = mode == ModeSchedule && Keyframes.Count > 0 ? ModeSchedule : ModeFixed;
    }

    public bool Enabled { get; }
    public int Mode { get; }
    public AmbientGrade Fixed { get; }
    public IReadOnlyList<AmbientKeyframe> Keyframes { get; }

    public static RoomAmbient Default { get; } = new(false, ModeFixed, AmbientGrade.Neutral, []);

    public bool IsDefault => !Enabled && Mode == ModeFixed && Fixed == AmbientGrade.Neutral && Keyframes.Count == 0;

    /// <summary>minute:color:brightness:saturation:contrast;...</summary>
    public string EncodeKeyframes()
    {
        var builder = new StringBuilder();

        foreach (var keyframe in Keyframes) {
            if (builder.Length > 0) {
                builder.Append(';');
            }

            builder.Append(CultureInfo.InvariantCulture, $"{keyframe.Minute}:{keyframe.Grade.Color}:{keyframe.Grade.Brightness}:{keyframe.Grade.Saturation}:{keyframe.Grade.Contrast}");
        }

        return builder.ToString();
    }

    /// <summary>A broken entry in a hand-edited row loses that keyframe, not the whole cycle.</summary>
    public static List<AmbientKeyframe> DecodeKeyframes(string? encoded)
    {
        var keyframes = new List<AmbientKeyframe>();

        foreach (var entry in (encoded ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)) {
            var parts = entry.Split(':');

            if (parts.Length != 5 || !parts.All(part => int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))) {
                continue;
            }

            var values = parts.Select(part => int.Parse(part, CultureInfo.InvariantCulture)).ToArray();
            keyframes.Add(new(values[0], new(values[1], values[2], values[3], values[4])));
        }

        return keyframes;
    }

    // Sorted by minute, one keyframe per minute (the last one given wins), and at most eight.
    private static List<AmbientKeyframe> Normalize(IEnumerable<AmbientKeyframe> keyframes)
    {
        var byMinute = new SortedDictionary<int, AmbientKeyframe>();

        foreach (var keyframe in keyframes) {
            var minute = Math.Clamp(keyframe.Minute, 0, 1439);

            if (byMinute.Count >= MaxKeyframes && !byMinute.ContainsKey(minute)) {
                continue;
            }

            byMinute[minute] = keyframe with { Minute = minute };
        }

        return byMinute.Values.ToList();
    }
}

public sealed class RoomAmbientTable : IOlympusTable
{
    public string Name => "olympus_room_ambient";

    public string CreateStatement => """
        CREATE TABLE IF NOT EXISTS `olympus_room_ambient` (
            `room_id` INT(11) NOT NULL,
            `enabled` TINYINT(1) NOT NULL DEFAULT 0,
            `mode` TINYINT(3) UNSIGNED NOT NULL DEFAULT 0 COMMENT '0 = fixed grade, 1 = day cycle',
            `color` INT(11) NOT NULL DEFAULT 16777215 COMMENT 'fixed grade, 0xRRGGBB multiplier',
            `brightness` SMALLINT(5) UNSIGNED NOT NULL DEFAULT 100 COMMENT 'fixed grade, percent',
            `saturation` SMALLINT(5) UNSIGNED NOT NULL DEFAULT 100 COMMENT 'fixed grade, percent',
            `contrast` SMALLINT(5) UNSIGNED NOT NULL DEFAULT 100 COMMENT 'fixed grade, percent',
            `keyframes` VARCHAR(512) NOT NULL DEFAULT '' COMMENT 'minute:color:brightness:saturation:contrast;...',
            `updated_by` INT(11) NOT NULL DEFAULT 0,
            `updated_at` INT(11) NOT NULL DEFAULT 0,
            PRIMARY KEY (`room_id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci
        """;
}

public sealed class RoomAmbientStore(IDatabase database, TimeProvider time)
{
    public RoomAmbient Load(uint roomId)
    {
        using var connection = database.Connection();
        var row = connection.QueryFirstOrDefault<Row>(
            "SELECT enabled, mode, color, brightness, saturation, contrast, keyframes FROM olympus_room_ambient WHERE room_id = @roomId", new { roomId });

        return row is null
            ? RoomAmbient.Default
            : new(row.Enabled, row.Mode, new(row.Color, row.Brightness, row.Saturation, row.Contrast), RoomAmbient.DecodeKeyframes(row.Keyframes));
    }

    public void Save(uint roomId, RoomAmbient ambient, int byUserId)
    {
        using var connection = database.Connection();

        if (ambient.IsDefault) {
            connection.Execute("DELETE FROM olympus_room_ambient WHERE room_id = @roomId", new { roomId });

            return;
        }

        connection.Execute(
            """
            INSERT INTO olympus_room_ambient (room_id, enabled, mode, color, brightness, saturation, contrast, keyframes, updated_by, updated_at)
            VALUES (@roomId, @enabled, @mode, @color, @brightness, @saturation, @contrast, @keyframes, @byUserId, @now)
            ON DUPLICATE KEY UPDATE enabled = VALUES(enabled), mode = VALUES(mode), color = VALUES(color), brightness = VALUES(brightness),
                saturation = VALUES(saturation), contrast = VALUES(contrast), keyframes = VALUES(keyframes), updated_by = VALUES(updated_by), updated_at = VALUES(updated_at)
            """,
            new
            {
                roomId, enabled = ambient.Enabled, mode = ambient.Mode, color = ambient.Fixed.Color, brightness = ambient.Fixed.Brightness,
                saturation = ambient.Fixed.Saturation, contrast = ambient.Fixed.Contrast, keyframes = ambient.EncodeKeyframes(), byUserId,
                now = (int)time.GetUtcNow().ToUnixTimeSeconds()
            });
    }

    private sealed class Row
    {
        public bool Enabled { get; set; }
        public int Mode { get; set; }
        public int Color { get; set; }
        public int Brightness { get; set; }
        public int Saturation { get; set; }
        public int Contrast { get; set; }
        public string? Keyframes { get; set; }
    }
}

public sealed class RoomAmbientComposer(RoomAmbient ambient, HotelClock clock) : IServerPacket
{
    public uint MessageId => Outgoing.RoomAmbient;

    public void Compose(IOutgoingPacket packet)
    {
        packet.WriteInteger(ambient.Enabled ? 1 : 0);
        packet.WriteInteger(ambient.Mode);
        WriteGrade(packet, ambient.Fixed);
        packet.WriteInteger(ambient.Keyframes.Count);

        foreach (var keyframe in ambient.Keyframes) {
            packet.WriteInteger(keyframe.Minute);
            WriteGrade(packet, keyframe.Grade);
        }

        // The clock the day cycle runs on.
        packet.WriteInteger(clock.NowSeconds());
        packet.WriteString(clock.TimeZone());
    }

    private static void WriteGrade(IOutgoingPacket packet, AmbientGrade grade)
    {
        packet.WriteInteger(grade.Color);
        packet.WriteInteger(grade.Brightness);
        packet.WriteInteger(grade.Saturation);
        packet.WriteInteger(grade.Contrast);
    }
}

[PacketId(Incoming.SetRoomAmbient)]
public sealed class SetRoomAmbientEvent(RoomAmbientStore store, HotelClock clock) : IPacketEvent
{
    public Task Parse(GameClient session, IIncomingPacket packet)
    {
        if (session.GetHabbo()?.CurrentRoom is not { } room || !room.CheckRights(session)) {
            return Task.CompletedTask;
        }

        var enabled = packet.ReadInt() == 1;
        var mode = packet.ReadInt();
        var fixedGrade = ReadGrade(packet);
        // The count comes from the client: never read past the cap.
        var count = Math.Clamp(packet.ReadInt(), 0, RoomAmbient.MaxKeyframes);
        var keyframes = new List<AmbientKeyframe>(count);

        for (var i = 0; i < count; i++) {
            var minute = packet.ReadInt();
            keyframes.Add(new(minute, ReadGrade(packet)));
        }

        var ambient = new RoomAmbient(enabled, mode, fixedGrade, keyframes);

        store.Save(room.RoomId, ambient, session.GetHabbo().Id);
        room.SendPacket(new RoomAmbientComposer(ambient, clock));

        return Task.CompletedTask;
    }

    private static AmbientGrade ReadGrade(IIncomingPacket packet)
    {
        var color = packet.ReadInt();
        var brightness = packet.ReadInt();
        var saturation = packet.ReadInt();

        return new(color, brightness, saturation, packet.ReadInt());
    }
}

public sealed class RoomAmbientEntry(RoomAmbientStore store, HotelClock clock) : IRoomEntryListener
{
    public void Entered(GameClient session, Room room)
    {
        var ambient = store.Load(room.RoomId);

        if (!ambient.IsDefault) {
            session.Send(new RoomAmbientComposer(ambient, clock));
        }
    }
}
