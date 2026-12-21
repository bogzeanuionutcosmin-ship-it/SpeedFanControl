// This Source Code Form is subject to the Mozilla Public License, v. 2.0.
// https://mozilla.org/MPL/2.0/
// SpeedFanControl extension for pinned LibreHardwareMonitor 0.9.6.
using System;
using System.Collections.Generic;

namespace LibreHardwareMonitor.Hardware.Motherboard.Lpc;

// Only the F71858 (chip ID 0507), channels 1 and 2, PWM open-drain,
// automatic duty curve. Caller holds the upstream ISA-bus mutex.
// No changes to electrical type, mode, thresholds, mapping, alarms, or other fans.
internal sealed class F71858CoolingCurve
{
    private sealed class Backup
    {
        internal readonly byte[] Values;
        internal readonly byte Mapping;
        internal readonly byte Floor;
        internal Backup(byte[] values, byte mapping, byte floor) { Values = values; Mapping = mapping; Floor = floor; }
        internal byte Target(int point) => Math.Max(Values[point], Floor);
    }

    private readonly Dictionary<int, Backup> backups = new();

    internal bool HasBackup(int index) => backups.ContainsKey(index);

    private static void CheckIndex(int index)
    {
        if (index is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(index));
    }

    private static byte Register(int index, int point) => (byte)(0xAA + 0x10 * index + point);
    private static byte Mapping(int index, Func<byte,byte> read) => read((byte)(0xAF + 0x10 * index));

    private static bool ConfigurationValid(int index, Func<byte,byte> read)
    {
        int type = read(0x94), mode = read(0x96);
        return (type & 0xC0) == 0 && (mode & 0xC0) == 0 &&
            ((type >> (index * 2)) & 3) == 2 &&
            ((mode >> (index * 2)) & 3) == 1 &&
            (Mapping(index, read) & 3) != 3;
    }

    private static bool Rotating(int index, Func<byte,byte> read)
    {
        byte reg = (byte)(0xA0 + 0x10 * index);
        int count = (read(reg) << 8) | read((byte)(reg + 1));
        return count > 0 && count < 0x0FFF;
    }

    internal float? ReadDuty(int index, Func<byte,byte> read)
    {
        CheckIndex(index);
        if (!ConfigurationValid(index, read) || !Rotating(index, read)) return null;
        return read((byte)(0xA3 + 0x10 * index)) * 100f / 255f;
    }

    private static void VerifyConfiguration(int index, Backup backup, Func<byte,byte> read)
    {
        if (!ConfigurationValid(index, read) || Mapping(index, read) != backup.Mapping)
            throw new InvalidOperationException("Fintek fan configuration changed; refusing curve writes.");
    }

    private static void WriteVerified(byte register, byte value, Func<byte,byte> read, Action<byte,byte> write)
    {
        if (read(register) == value) return;
        write(register, value);
        if (read(register) != value)
            throw new InvalidOperationException("Fintek fan curve readback mismatch.");
    }

    internal void Set(int index, byte? value, Func<byte,byte> read, Action<byte,byte> write)
    {
        CheckIndex(index);
        if (!value.HasValue)
        {
            Restore(index, read, write);
            return;
        }
        // 60% floor or higher. App caps newly requested settings at 90%;
        // full duty remains supported internally for regression tests.
        if (value.Value < 152)
            throw new InvalidOperationException("Fintek cooling floor must be at least 60 percent.");
        if (!ConfigurationValid(index, read) || !Rotating(index, read))
            throw new InvalidOperationException("Fintek channel is not a rotating automatic open-drain PWM fan.");

        if (!backups.TryGetValue(index, out var saved))
        {
            byte mapping = Mapping(index, read);
            byte[] original = new byte[5];
            for (int p = 0; p < original.Length; p++) original[p] = read(Register(index,p));
            saved = new Backup(original, mapping, value.Value);
            VerifyConfiguration(index, saved, read);
            // Capture before the first write, including a possible partial failure.
            backups.Add(index, saved);
        }
        else if (saved.Floor != value.Value)
            throw new InvalidOperationException("Restore original curve before changing the boost floor.");

        try
        {
            VerifyConfiguration(index, saved, read);
            // External changes are not silently overwritten.
            for (int p = 0; p < 5; p++)
            {
                byte current = read(Register(index,p));
                if (current != saved.Values[p] && current != saved.Target(p))
                    throw new InvalidOperationException("Fintek fan curve was modified by another controller.");
            }
            for (int p = 0; p < 5; p++)
            {
                VerifyConfiguration(index, saved, read);
                WriteVerified(Register(index,p), saved.Target(p), read, write);
            }
            VerifyConfiguration(index, saved, read);
            for (int p = 0; p < 5; p++)
                if (read(Register(index,p)) != saved.Target(p))
                    throw new InvalidOperationException("Fintek raised-duty curve verification failed.");
        }
        catch (Exception original)
        {
            try { Restore(index, read, write); }
            catch (Exception restoration) { throw new AggregateException("Fintek boost and rollback failed. Keep firmware cooling verified.", original, restoration); }
            throw;
        }
    }

    internal void Restore(int index, Func<byte,byte> read, Action<byte,byte> write)
    {
        CheckIndex(index);
        if (!backups.TryGetValue(index, out var saved)) return;
        VerifyConfiguration(index, saved, read);
        // Preflight ALL points before restoring any. Do not write into a
        // different mode or overwrite unrelated concurrent modifications.
        for (int p = 0; p < 5; p++)
        {
            byte current = read(Register(index,p));
            if (current != saved.Values[p] && current != saved.Target(p))
                throw new InvalidOperationException("Fintek curve changed externally; automatic restore blocked.");
        }
        for (int p = 0; p < 5; p++)
        {
            VerifyConfiguration(index, saved, read);
            WriteVerified(Register(index,p), saved.Values[p], read, write);
        }
        VerifyConfiguration(index, saved, read);
        for (int p = 0; p < 5; p++)
            if (read(Register(index,p)) != saved.Values[p])
                throw new InvalidOperationException("Fintek original curve verification failed.");
        backups.Remove(index);
    }
}
