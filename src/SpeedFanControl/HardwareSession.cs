using System.Diagnostics;
using LibreHardwareMonitor.Hardware;

namespace SpeedFanControl;

internal sealed record SensorRow(string Id, string Device, string Name, string Kind,
    float? Value, float? Min, float? Max, string Unit, bool CanBoost, bool BoostActive);
internal sealed record Snapshot(List<SensorRow> Rows, float? CpuMax, string Message, int ActiveCount, bool RestoreFault);

internal sealed class HardwareSession
{
    // All operations are serialized by the UI. No concurrent driver writes.
    private readonly Computer computer = new(new SessionSettings())
    {
        IsCpuEnabled = true, IsGpuEnabled = true, IsMotherboardEnabled = true,
        IsMemoryEnabled = true, IsStorageEnabled = true, IsControllerEnabled = true,
        IsPsuEnabled = true, IsBatteryEnabled = true, IsPowerMonitorEnabled = true,
        IsNetworkEnabled = false
    };
    private sealed record Channel(ISensor Sensor, IControl Control, string Device);
    private sealed record Active(IControl Control, long Started, TimeSpan Duration, DateTimeOffset Until);
    private readonly Dictionary<string, Channel> channels = new();
    private readonly Dictionary<string, Active> active = new();
    private readonly HashSet<string> uncertainRestore = new();
    private bool opened, initializationFailed;
    private Snapshot last = new(new(), null, "Pornire...", 0, false);

    private static IEnumerable<IHardware> Walk(IHardware hardware)
    {
        yield return hardware;
        foreach (var child in hardware.SubHardware)
            foreach (var item in Walk(child))
                yield return item;
    }

    private static string Unit(SensorType type) => type.ToString() switch
    {
        "Temperature" => "°C", "Fan" => "RPM", "Control" or "Load" or "Level" => "%",
        "Voltage" => "V", "Current" => "A", "Power" => "W", "Clock" => "MHz",
        "Data" => "GB", "SmallData" => "MB", "Throughput" => "B/s", _ => ""
    };

    private static bool Eligible(ISensor s, IHardware h)
    {
        // Only documented SuperIO / GPU control channels. Pumps, PSU, USB
        // controllers, embedded controller and unknown channels stay read-only.
        return s.SensorType == SensorType.Control && s.Control is { } c &&
            (h.HardwareType is HardwareType.SuperIO or HardwareType.GpuNvidia
                or HardwareType.GpuAmd or HardwareType.GpuIntel) &&
            !s.Name.Contains("pump", StringComparison.OrdinalIgnoreCase) &&
            !s.Name.Contains("pomp", StringComparison.OrdinalIgnoreCase) &&
            BoostPolicy.RangeAllowsBoost(c.MinSoftwareValue, c.MaxSoftwareValue) &&
            c.SoftwareValue == BoostPolicy.FullDuty &&
            BoostPolicy.ValidDuty(s.Value) &&
            h.Sensors.Any(f => f.SensorType == SensorType.Fan && f.Value is > 0 &&
                (!string.Equals(h.Name, "Fintek F71858", StringComparison.OrdinalIgnoreCase) || f.Index == s.Index));
    }

    internal Snapshot Poll()
    {
        try
        {
            if (initializationFailed)
                throw new InvalidOperationException("Inițializarea hardware a eșuat. Verifică driverul și repornește aplicația.");
            if (!opened)
            {
                try { computer.Open(); opened = true; }
                catch { initializationFailed = true; throw; }
            }
            var rows = new List<SensorRow>();
            channels.Clear();
            float? cpuMax = null;
            foreach (var root in computer.Hardware)
            foreach (var hardware in Walk(root))
            {
                hardware.Update();
                string device = hardware == root ? root.Name : root.Name + " / " + hardware.Name;
                foreach (var s in hardware.Sensors)
                {
                    if (s.SensorType == SensorType.Temperature && hardware.HardwareType == HardwareType.Cpu
                        && BoostPolicy.IsActualTemperature(s.Name)
                        && BoostPolicy.ValidTemperature(s.Value))
                        cpuMax = Math.Max(cpuMax ?? 0, s.Value!.Value);
                    string id = s.Identifier.ToString();
                    bool eligible = Eligible(s, hardware);
                    if (eligible && s.Control is { } c)
                        channels.TryAdd(id, new(s, c, device));
                    rows.Add(new(id, device, s.Name, s.SensorType.ToString(),
                        s.Value, s.Min, s.Max, Unit(s.SensorType), eligible, false));
                }
            }

            var now = DateTimeOffset.UtcNow;
            foreach (var (id, boost) in active.ToArray())
            {
                if (now >= boost.Until || Stopwatch.GetElapsedTime(boost.Started) >= boost.Duration ||
                    cpuMax is null || !channels.TryGetValue(id, out var channel) ||
                    !ReferenceEquals(channel.Control, boost.Control))
                    Restore(id);
            }
            bool fault = uncertainRestore.Count > 0;
            rows = rows.Select(row => row with
            {
                CanBoost = row.CanBoost && cpuMax.HasValue && !fault,
                BoostActive = active.ContainsKey(row.Id)
            }).ToList();
            string message = fault
                ? "ATENȚIE: Auto nu a putut fi confirmat de bibliotecă. Verifică ventilatoarele și controlul din BIOS."
                : active.Count > 0
                    ? $"Boost 100% solicitat pe {active.Count} canal(e). Verifică RPM real. Prima expirare: {active.Values.Min(x => x.Until).ToLocalTime():HH:mm:ss}."
                    : cpuMax is null ? "Monitorizare; temperatură CPU indisponibilă, boost blocat."
                    : channels.Count == 0 ? "Monitorizare; niciun canal compatibil detectat."
                    : "Monitorizare activă. Nicio comandă manuală de boost.";
            return last = new(rows, cpuMax, message, active.Count, fault);
        }
        catch (Exception ex)
        {
            RestoreAll();
            return last = new(last.Rows.Select(x => x with { Value = null, CanBoost = false }).ToList(),
                null, "Citire hardware eșuată: " + ex.Message +
                (uncertainRestore.Count > 0 ? " | ATENȚIE: Auto incert." : ""),
                active.Count, uncertainRestore.Count > 0);
        }
    }

    internal Snapshot Boost(string id, int minutes)
    {
        Poll();
        if (uncertainRestore.Count > 0 || !channels.TryGetValue(id, out var channel) ||
            !last.Rows.Any(r => r.Id == id && r.CanBoost) ||
            !BoostPolicy.CanEnterSoftware(channel.Control.SoftwareValue, channel.Sensor.Value,
                channel.Control.MinSoftwareValue, channel.Control.MaxSoftwareValue, last.CpuMax))
            throw new InvalidOperationException("Canal indisponibil sau control incompatibil.");
        if (active.ContainsKey(id))
            throw new InvalidOperationException("Boost deja activ pe acest canal. Revino întâi la Auto.");
        if (channel.Control.ControlMode == ControlMode.Software)
            throw new InvalidOperationException("Canalul este deja în mod software. Închide alte aplicații de control.");
        var duration = BoostPolicy.Duration(minutes);
        active[id] = new(channel.Control, Stopwatch.GetTimestamp(), duration, DateTimeOffset.UtcNow.Add(duration));
        try
        {
            channel.Control.SetSoftware(BoostPolicy.FullDuty);
            if (channel.Control.ControlMode != ControlMode.Software ||
                channel.Control.SoftwareValue != BoostPolicy.FullDuty)
                throw new InvalidOperationException("Comanda 100% nu a fost acceptată de bibliotecă.");
        }
        catch
        {
            Restore(id);
            throw;
        }
        return Poll();
    }

    internal Snapshot BoostAll(string[] ids, int minutes)
    {
        Poll();
        if (active.Count != 0 || uncertainRestore.Count != 0 ||
            ids.Length < 2 || ids.Distinct().Count() != ids.Length ||
            !ids.Order().SequenceEqual(last.Rows.Where(x => x.CanBoost && !x.BoostActive).Select(x => x.Id).Order()))
            throw new InvalidOperationException("Canalele eligibile s-au schimbat. Verifică lista și reîncearcă.");
        try
        {
            foreach (string id in ids)
            {
                Boost(id, minutes);
                if (!active.ContainsKey(id) || uncertainRestore.Count != 0)
                    throw new InvalidOperationException("Boost-ul nu a rămas activ pe fiecare canal.");
            }
            return Poll();
        }
        catch { RestoreAll(); throw; }
    }

    private void Restore(string id)
    {
        if (!active.TryGetValue(id, out var boost)) return;
        if (uncertainRestore.Contains(id)) return;
        try
        {
            boost.Control.SetDefault();
            if (boost.Control.ControlMode != ControlMode.Default)
                throw new InvalidOperationException("Default mode not confirmed");
            active.Remove(id);
        }
        catch
        {
            // The library may set its mode before its hardware callback fails.
            // Never report a later no-op SetDefault as confirmed recovery.
            uncertainRestore.Add(id);
        }
    }

    internal List<SensorRow> CollectFintekDiagnostics()
    {
        var result = new List<SensorRow>();
        // An explicitly requested CSV export only; no background register report,
        // no access during manual fan override, no persisted raw register dump.
        if (!opened || active.Count != 0 || uncertainRestore.Count != 0)
        {
            string reason = !opened ? "Hardware not initialized" :
                uncertainRestore.Count != 0 ? "Auto restoration uncertain" : "Boost active; return to Auto before exporting";
            result.Add(new("diagnostic/skip", "Fintek diagnostics", reason, "Diagnostic",
                null, null, null, "", false, false));
            return result;
        }
        foreach (var root in computer.Hardware)
        foreach (var hardware in Walk(root))
        {
            if (hardware.HardwareType != HardwareType.SuperIO ||
                !string.Equals(hardware.Name, "Fintek F71858", StringComparison.OrdinalIgnoreCase))
                continue;
            string device = root.Name + " / " + hardware.Name;
            string id = hardware.Identifier.ToString() + "/diagnostic";
            IReadOnlyList<FintekChannel> channels;
            try { channels = FintekDiagnostics.Parse(hardware.GetReport()); }
            catch { channels = Array.Empty<FintekChannel>(); }
            if (channels.Count == 0)
            {
                result.Add(new(id, device, "Fan mode diagnostic unavailable", "Diagnostic", null, null, null, "code", false, false));
                continue;
            }
            foreach (var c in channels)
            {
                string electrical = c.ElectricalType switch
                {
                    0 => "PWM push-pull", 2 => "PWM open-drain", _ => "DAC/DC"
                };
                string mode = c.Mode switch
                {
                    0 => "Auto RPM", 1 => "Auto duty", 2 => "Manual RPM", _ => "Reserved / unsupported"
                };
                result.Add(new(id + "/type/" + c.Number, device, $"Fan #{c.Number} type: {electrical}",
                    "Diagnostic", c.ElectricalType, null, null, "code", false, false));
                result.Add(new(id + "/mode/" + c.Number, device, $"Fan #{c.Number} mode: {mode}",
                    "Diagnostic", c.Mode, null, null, "code", false, false));
            }
        }
        return result;
    }

    internal bool RestoreAll()
    {
        foreach (string id in active.Keys.ToArray()) Restore(id);
        return active.Count == 0 && uncertainRestore.Count == 0;
    }

    internal void Close()
    {
        bool restored = RestoreAll();
        if (opened)
        {
            computer.Close(); // backend also attempts its documented cleanup
            opened = false;
        }
        if (!restored)
            throw new InvalidOperationException("Revenirea hardware la Auto nu este confirmată. Verifică BIOS și repornește normal PC-ul dacă este necesar.");
    }
}
