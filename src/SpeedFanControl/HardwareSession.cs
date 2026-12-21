using System.Diagnostics;
using LibreHardwareMonitor.Hardware;

namespace SpeedFanControl;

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
    private sealed record Active(IControl Control, long Started, TimeSpan Duration, DateTimeOffset Until,
        int Duty, bool IsGpu, string Device, float? GpuBaseline);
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
            ((h.HardwareType == HardwareType.SuperIO &&
                string.Equals(h.Name, "Fintek F71858", StringComparison.OrdinalIgnoreCase) && s.Index is 0 or 1)
                || (h.HardwareType == HardwareType.GpuNvidia && s.Name == "GPU Fan")) &&
            !s.Name.Contains("pump", StringComparison.OrdinalIgnoreCase) &&
            !s.Name.Contains("pomp", StringComparison.OrdinalIgnoreCase) &&
            BoostPolicy.RangeAllowsBoost(c.MinSoftwareValue, c.MaxSoftwareValue) &&
            BoostPolicy.ValidDuty(s.Value) &&
            h.Sensors.Any(f => f.SensorType == SensorType.Fan && f.Value is > 0 &&
                (!string.Equals(h.Name, "Fintek F71858", StringComparison.OrdinalIgnoreCase) || f.Index == s.Index));
    }

    private static bool IsGpuChannel(SensorRow row) =>
        row.Id.StartsWith("/gpu", StringComparison.OrdinalIgnoreCase);

    private static float? GpuTemperature(IEnumerable<SensorRow> rows, string device)
    {
        var values = rows.Where(x => x.Device == device && x.Kind == "Temperature" &&
            BoostPolicy.IsActualTemperature(x.Name) && BoostPolicy.ValidTemperature(x.Value))
            .Select(x => x.Value!.Value).ToArray();
        return values.Length == 0 ? null : values.Max();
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
            bool thermalReturn = false;
            foreach (var (id, boost) in active.ToArray())
            {
                bool gpuHot = boost.IsGpu && !BoostPolicy.GpuMayContinue(GpuTemperature(rows, boost.Device), boost.GpuBaseline);
                if (gpuHot) thermalReturn = true;
                if (gpuHot || now >= boost.Until || Stopwatch.GetElapsedTime(boost.Started) >= boost.Duration ||
                    cpuMax is null || !channels.TryGetValue(id, out var channel) ||
                    !ReferenceEquals(channel.Control, boost.Control))
                    Restore(id);
            }
            bool fault = uncertainRestore.Count > 0;
            rows = rows.Select(row => row with
            {
                CanBoost = row.CanBoost && cpuMax.HasValue && !fault &&
                    (!IsGpuChannel(row) || BoostPolicy.GpuMayStart(GpuTemperature(rows, row.Device))),
                BoostActive = active.ContainsKey(row.Id),
                RequestedDuty = active.TryGetValue(row.Id, out var request) ? request.Duty : null
            }).ToList();
            string message = fault
                ? "ATENȚIE: Auto nu a putut fi confirmat de bibliotecă. Verifică ventilatoarele și controlul din BIOS."
                : active.Count > 0
                    ? $"Boost activ pe {active.Count} canal(e). Prima expirare: {active.Values.Min(x => x.Until).ToLocalTime():HH:mm:ss}."
                    : cpuMax is null ? "Monitorizare; temperatură CPU indisponibilă, boost blocat."
                    : channels.Count == 0 ? "Monitorizare; niciun canal compatibil detectat."
                    : "Monitorizare activă. Nicio comandă manuală de boost.";
            if (thermalReturn) message += " | GPU: revenire la Auto solicitată din cauza temperaturii sau telemetriei.";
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

    internal Snapshot Boost(string id, int minutes, int duty)
    {
        Poll();
        var row = last.Rows.SingleOrDefault(r => r.Id == id && r.CanBoost);
        if (row is null || uncertainRestore.Count > 0 || !channels.TryGetValue(id, out var channel) ||
            !BoostPolicy.CanStartDuty(duty, channel.Sensor.Value,
                channel.Control.MinSoftwareValue, channel.Control.MaxSoftwareValue, last.CpuMax))
            throw new InvalidOperationException("Canal indisponibil sau treapta aleasă nu depășește reglajul Auto actual.");
        if (active.ContainsKey(id) || channel.Control.ControlMode == ControlMode.Software)
            throw new InvalidOperationException("Oprește mai întâi boost-ul canalului și verifică Auto.");
        bool gpu = IsGpuChannel(row);
        float? gpuBaseline = gpu ? GpuTemperature(last.Rows, row.Device) : null;
        if (gpu && !BoostPolicy.GpuMayStart(gpuBaseline))
            throw new InvalidOperationException("GPU cald sau temperatură indisponibilă; controlul rămâne Auto.");
        var duration = BoostPolicy.Duration(minutes);
        active[id] = new(channel.Control, Stopwatch.GetTimestamp(), duration, DateTimeOffset.UtcNow.Add(duration),
            duty, gpu, row.Device, gpuBaseline);
        try
        {
            channel.Control.SetSoftware(duty);
            if (channel.Control.ControlMode != ControlMode.Software || channel.Control.SoftwareValue != duty)
                throw new InvalidOperationException("Treapta nu a fost acceptată de bibliotecă.");
        }
        catch
        {
            Restore(id);
            throw;
        }
        return Poll();
    }

    internal Snapshot Stop(string id)
    {
        Restore(id);
        return Poll();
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
