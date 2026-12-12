using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using BotControllerApi;
using CounterStrikeSharp.API.Core;

namespace CsScenario;

// CSSREC01 binds the binary layout and signed subticks to BotController MM v0.9.2, 64 Hz.
// Arrays are sequential, pack=4, little endian. History is the original length-prefixed protobuf stream.
internal sealed partial record ScenarioTrack(ReplayTick[] Ticks, SubtickMove[] Subticks, ReplayCommandFrame[] Commands, byte[] History)
{
    internal const int MaximumTicks = 64 * 120;
    private const int SubticksPerTick = 36;
    private const int MaximumHistory = 16 * 1024 * 1024;
    private const int HeaderSize = 8 + 32 + 3 * sizeof(int);
    private const uint WeaponSelectField = 1u << 6;

    internal ScenarioPoint Start
    {
        get
        {
            var pre = Ticks[0].Pre;
            return new ScenarioPoint(pre.OriginX, pre.OriginY, pre.OriginZ, pre.Pitch, pre.Yaw, pre.Roll);
        }
    }

    internal IEnumerable<string> RecordedEquipment(bool terrorist) => RecordedWeaponDefinitions()
        .Select(definition => ReplayEquipmentName(definition, terrorist))
        .OfType<string>()
        .Distinct(StringComparer.Ordinal);

    internal IEnumerable<int> RecordedWeaponDefinitions()
    {
        for (int i = 0; i < Ticks.Length; i++)
        {
            yield return Ticks[i].WeaponDefIndex;
            if ((Commands[i].Fields & WeaponSelectField) != 0) yield return Commands[i].WeaponSelect;
            if (Ticks[i].EventFlags != 0) yield return Ticks[i].EventWeaponDefIndex;
        }
    }

    // BotController captures the shared knife ID and resolves either team's fire grenade.
    internal static string? ReplayEquipmentName(int definition, bool terrorist) => definition switch
    {
        BotController.KnifeDef => terrorist ? "weapon_knife_t" : "weapon_knife",
        43 => "weapon_flashbang",
        44 => "weapon_hegrenade",
        45 => "weapon_smokegrenade",
        46 or 48 => terrorist ? "weapon_molotov" : "weapon_incgrenade",
        47 => "weapon_decoy",
        _ => null
    };

    private static void VerifyCounts(int ticks, int subticks, int history)
    {
        if (ticks is < 1 or > MaximumTicks || subticks < 0 || subticks > ticks * SubticksPerTick ||
            history < 0 || history > MaximumHistory)
            throw new InvalidDataException("Recording size is invalid or exceeds the two-minute or 16 MiB history limit.");
    }

    internal static ScenarioTrack CaptureStopped(int slot)
    {
        int count = BotController.RecordedTickCount(slot);
        int subticks = BotController.RecordedSubtickCount(slot);
        VerifyCounts(count, subticks, 0);
        if (BotController.RecordedCommandCount(slot) != count)
            throw new InvalidDataException("Recording has incomplete command frames.");

        var ticks = new ReplayTick[count];
        var subs = new SubtickMove[subticks];
        var commands = new ReplayCommandFrame[count];
        if (BotController.CopyRecordedTicksRange(slot, 0, ticks) != count ||
            subticks > 0 && BotController.CopyRecordedSubticksRange(slot, 0, subs) != subticks ||
            BotController.CopyRecordedCommandsRange(slot, 0, commands) != count)
            throw new InvalidDataException("Native recording changed while copying its frames.");

        var track = new ScenarioTrack(ticks, subs, commands, BotController.GetRecordedInputHistory(slot, MaximumHistory));
        track.Validate();
        return track;
    }

    internal static ScenarioTrack FromBotReplay(byte[] ticks, byte[] subticks, byte[] commands, byte[] history)
    {
        VerifyLayout();
        if (ticks.Length % 256 != 0 || subticks.Length % 32 != 0 || commands.Length != ticks.Length / 256 * 68)
            throw new InvalidDataException("BotReplay exported an incompatible recording layout.");
        VerifyCounts(ticks.Length / 256, subticks.Length / 32, history.Length);

        var track = new ScenarioTrack(MemoryMarshal.Cast<byte, ReplayTick>(ticks.AsSpan()).ToArray(),
            MemoryMarshal.Cast<byte, SubtickMove>(subticks.AsSpan()).ToArray(),
            MemoryMarshal.Cast<byte, ReplayCommandFrame>(commands.AsSpan()).ToArray(), history);
        track.Validate();
        return track;
    }

    internal static ScenarioTrack Read(string path, string map)
    {
        using var file = File.OpenRead(path);
        Span<byte> header = stackalloc byte[HeaderSize];
        file.ReadExactly(header);
        if (!header[..8].SequenceEqual("CSSREC01"u8) || !header.Slice(8, 32).SequenceEqual(MapDigest(map)))
            throw new InvalidDataException("Recording has the wrong format or was captured on another map.");
        int count = BinaryPrimitives.ReadInt32LittleEndian(header[40..]);
        int subticks = BinaryPrimitives.ReadInt32LittleEndian(header[44..]);
        int history = BinaryPrimitives.ReadInt32LittleEndian(header[48..]);
        VerifyCounts(count, subticks, history);
        if (file.Length != HeaderSize + (long)count * (256 + 68) + (long)subticks * 32 + history)
            throw new InvalidDataException("Recording length does not match its header.");
        VerifyLayout();

        var track = new ScenarioTrack(new ReplayTick[count], new SubtickMove[subticks], new ReplayCommandFrame[count], new byte[history]);
        file.ReadExactly(MemoryMarshal.AsBytes(track.Ticks.AsSpan()));
        file.ReadExactly(MemoryMarshal.AsBytes(track.Subticks.AsSpan()));
        file.ReadExactly(MemoryMarshal.AsBytes(track.Commands.AsSpan()));
        file.ReadExactly(track.History);
        track.Validate();
        return track;
    }

    private static byte[] MapDigest(string map) => SHA256.HashData(Encoding.UTF8.GetBytes(map.ToLowerInvariant()));

    internal void Save(string path, string map)
    {
        VerifyLayout();
        string folder = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(folder);
        if (!File.Exists(path) && Directory.EnumerateFiles(folder, "*.csrec").Take(128).Count() >= 128)
            throw new IOException("This map already has 128 recordings. Remove an unused recording or replace an existing name.");
        string temporary = Path.Combine(folder, $".{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                Span<byte> header = stackalloc byte[HeaderSize];
                "CSSREC01"u8.CopyTo(header);
                MapDigest(map).AsSpan().CopyTo(header[8..40]);
                BinaryPrimitives.WriteInt32LittleEndian(header[40..], Ticks.Length);
                BinaryPrimitives.WriteInt32LittleEndian(header[44..], Subticks.Length);
                BinaryPrimitives.WriteInt32LittleEndian(header[48..], History.Length);
                file.Write(header);
                file.Write(MemoryMarshal.AsBytes(Ticks.AsSpan()));
                file.Write(MemoryMarshal.AsBytes(Subticks.AsSpan()));
                file.Write(MemoryMarshal.AsBytes(Commands.AsSpan()));
                file.Write(History);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static void VerifyLayout()
    {
        if (!BitConverter.IsLittleEndian || Marshal.SizeOf<ReplayTick>() != 256 ||
            Marshal.SizeOf<SubtickMove>() != 32 || Marshal.SizeOf<ReplayCommandFrame>() != 68)
            throw new PlatformNotSupportedException("Unsupported BotController recording layout.");
    }

    private static bool Finite(float x, float y, float z) => float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(z);

    private static bool ValidSnapshot(in MovementSnapshot s) =>
        Finite(s.OriginX, s.OriginY, s.OriginZ) && Finite(s.VelX, s.VelY, s.VelZ) && Finite(s.Pitch, s.Yaw, s.Roll) &&
        Finite(s.LadderNormalX, s.LadderNormalY, s.LadderNormalZ) && float.IsFinite(s.DuckSpeed) &&
        s.DuckAmount is >= 0 and <= 1 && s.MoveType < (byte)MoveType_t.MOVETYPE_LAST &&
        s.ActualMoveType < (byte)MoveType_t.MOVETYPE_LAST && s.Ducked <= 1 && s.Ducking <= 1 && s.DesiresDuck <= 1;

    private static bool ValidDrop(in ReplayTick t)
    {
        if (t.EventFlags == 0) return true;
        if (t.EventFlags != 1 || t.EventWeaponDefIndex is < 0 or > ushort.MaxValue ||
            (t.EventDropVectorFlags & ~15u) != 0 || (t.EventDropVectorFlags & 8) == 0) return false;
        if ((t.EventDropVectorFlags & 1) != 0 && !Finite(t.EventDropTargetX, t.EventDropTargetY, t.EventDropTargetZ) ||
            (t.EventDropVectorFlags & 4) != 0 && !float.IsFinite(t.EventDropTargetX) ||
            (t.EventDropVectorFlags & 2) != 0 && !Finite(t.EventDropVelocityX, t.EventDropVelocityY, t.EventDropVelocityZ)) return false;
        float norm = t.EventDropReleaseQuatX * t.EventDropReleaseQuatX + t.EventDropReleaseQuatY * t.EventDropReleaseQuatY +
            t.EventDropReleaseQuatZ * t.EventDropReleaseQuatZ + t.EventDropReleaseQuatW * t.EventDropReleaseQuatW;
        return Finite(t.EventDropReleaseX, t.EventDropReleaseY, t.EventDropReleaseZ) && norm is > 0.5f and < 1.5f;
    }

    private void Validate()
    {
        int total = 0;
        foreach (ref readonly var t in Ticks.AsSpan())
        {
            if (!ValidSnapshot(t.Pre) || !ValidSnapshot(t.Post) || t.WeaponDefIndex is < -1 or > ushort.MaxValue ||
                t.NumSubtick > SubticksPerTick || !ValidDrop(t))
                throw new InvalidDataException("Invalid movement snapshot or weapon event in recording.");
            total += (int)t.NumSubtick;
        }
        if (total != Subticks.Length) throw new InvalidDataException("Recording subtick totals do not match.");
        foreach (ref readonly var s in Subticks.AsSpan())
            if (!(s.When >= -1 && s.When < 1) || !Finite(s.Pressed, s.AnalogForward, s.AnalogLeft) ||
                !float.IsFinite(s.PitchDelta) || !float.IsFinite(s.YawDelta) || s.Button != 0 && s.Pressed is not (0 or 1))
                throw new InvalidDataException("Invalid subtick movement in recording.");
        foreach (ref readonly var c in Commands.AsSpan())
            if ((c.Fields & ~0x1ffu) != 0 || !Finite(c.ForwardMove, c.LeftMove, c.UpMove) || !Finite(c.Pitch, c.Yaw, c.Roll) ||
                (c.Fields & 128) != 0 && c.LeftHandDesired > 1 || (c.Fields & WeaponSelectField) != 0 && (c.WeaponSelect is < -1 or > ushort.MaxValue))
                throw new InvalidDataException("Invalid user command in recording.");
        if (History.Length == 0) return;
        ReadOnlySpan<byte> history = History;
        for (int i = 0; i < Ticks.Length; i++)
        {
            if (history.Length < 4) throw new InvalidDataException("Truncated input history.");
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(history);
            if (size > 65536 || size > history.Length - 4) throw new InvalidDataException("Invalid input history frame size.");
            history = history[(4 + (int)size)..];
        }
        if (!history.IsEmpty) throw new InvalidDataException("Unexpected data after the last input history frame.");
        // BotController validates each protobuf's internal input history as part of LoadReplay.
    }
}
