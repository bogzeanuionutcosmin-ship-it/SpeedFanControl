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
        int Duty, bool IsGpu, string Device, float? GpuBaseline, bool Smart = false);
    private readonly Dictionary<string, Channel> channels = new();
    private readonly Dictionary<string, Active> active = new();
    private readonly HashSet<string> uncertainRestore = new();
    private bool opened, initializationFailed;
    private readonly SmartCoolingPolicy smartPolicy = new();
    private readonly Stopwatch smartClock = Stopwatch.StartNew();
    private string? smartCpuKey, smartCaseKey;
    private HashSet<string>? smartCoreIds;
    private string smartStatus = "SMART OFF";
    private bool SmartEnabled => smartCpuKey is not null && smartCaseKey is not null;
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

    private FanPair[] SmartPairs(List<SensorRow> rows, string cpuKey, string caseKey)
    {
        var cpu = DashboardMapping.Match(rows, "CPU");
        var enclosure = DashboardMapping.Match(rows, "CASE");
        if (cpu is null || enclosure is null || cpu.Control.Id == enclosure.Control.Id ||
            DashboardMapping.PairFingerprint(cpu) != cpuKey ||
            DashboardMapping.PairFingerprint(enclosure) != caseKey)
            throw new InvalidOperationException("Identitatea ventilatoarelor CPU/carcasă nu mai este confirmată.");
        FanPair[] pairs = [cpu, enclosure];
        foreach (var pair in pairs)
        {
            if (!DashboardMapping.IsFintek(pair.Control) || IsGpuChannel(pair.Control) ||
                !pair.Control.CanBoost || pair.Fan.Value is not > 0 ||
                !channels.TryGetValue(pair.Control.Id, out var channel) ||
                !BoostPolicy.RangeAllowsBoost(channel.Control.MinSoftwareValue, channel.Control.MaxSoftwareValue) ||
                channel.Control.MinSoftwareValue > 60)
                throw new InvalidOperationException("Canal Fintek indisponibil sau incompatibil.");
            if (active.TryGetValue(pair.Control.Id, out var running))
            {
                if (!running.Smart || !ReferenceEquals(running.Control, channel.Control) ||
                    channel.Control.ControlMode != ControlMode.Software)
                    throw new InvalidOperationException("Oprește boost-ul manual CPU/carcasă înainte de SMART.");
            }
            else if (channel.Control.ControlMode == ControlMode.Software)
                throw new InvalidOperationException("Canalul este deja în mod software.");
        }
        return pairs;
    }

    private static HashSet<string> ValidCoreIds(List<SensorRow> rows)
    {
        var cores = rows.Where(x => x.Kind == "Temperature" && DashboardMapping.IsCpu(x) &&
            BoostPolicy.IsActualTemperature(x.Name) &&
            x.Name.StartsWith("CPU Core #", StringComparison.OrdinalIgnoreCase)).ToArray();
        return cores.Length > 0 && cores.All(x => BoostPolicy.ValidTemperature(x.Value))
            ? cores.Select(x => x.Id).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
    }

    internal Snapshot EnableSmart(string cpuKey, string caseKey)
    {
        Poll();
        var cores = ValidCoreIds(last.Rows);
        if (SmartEnabled || uncertainRestore.Count > 0 || cores.Count == 0 || !BoostPolicy.ValidTemperature(last.CpuMax))
            throw new InvalidOperationException("SMART necesită temperaturi CPU valide și Auto confirmat.");
        var pairs = SmartPairs(last.Rows, cpuKey, caseKey);
        if (pairs.Any(p => active.ContainsKey(p.Control.Id)))
            throw new InvalidOperationException("Oprește boost-ul manual CPU/carcasă.");
        smartPolicy.Reset();
        smartCpuKey = cpuKey;
        smartCaseKey = caseKey;
        smartCoreIds = cores;
        smartStatus = "SMART ON • BIOS";
        return Poll();
    }

    private void DisarmSmart(string reason)
    {
        smartCpuKey = smartCaseKey = null;
        smartCoreIds = null;
        smartPolicy.Reset();
        // Only restore overrides owned by SMART, never a manual GPU override.
        foreach (string id in active.Where(x => x.Value.Smart).Select(x => x.Key).ToArray())
            Restore(id);
        smartStatus = reason;
    }

    internal Snapshot DisableSmart()
    {
        DisarmSmart("SMART OFF • revenire BIOS solicitată");
        return Poll();
    }

    private void ApplySmart(List<SensorRow> rows, float? cpuMax)
    {
        if (!SmartEnabled) return;
        try
        {
            var cores = ValidCoreIds(rows);
            if (uncertainRestore.Count > 0 || !BoostPolicy.ValidTemperature(cpuMax) ||
                cores.Count == 0 || smartCoreIds is null || !smartCoreIds.SetEquals(cores))
                throw new InvalidOperationException("Telemetrie CPU indisponibilă sau restaurare incertă.");
            var ids = SmartPairs(rows, smartCpuKey!, smartCaseKey!).Select(p => p.Control.Id).ToArray();
            int previous = smartPolicy.CurrentDuty;
            if (previous != 0 && ids.Any(id => !active.TryGetValue(id, out var x) ||
                !x.Smart || x.Duty != previous))
                throw new InvalidOperationException("Un canal SMART și-a pierdut controlul.");
            int target = smartPolicy.Update(cpuMax, smartClock.Elapsed.TotalSeconds);
            if (target == previous) return;

            // Reuse the validated backend. Restore original curve before
            // changing the floor; every point is always at least the BIOS value.
            foreach (string id in ids) Restore(id);
            if (uncertainRestore.Count > 0 || ids.Any(active.ContainsKey))
                throw new InvalidOperationException("Restaurarea curbei precedente a eșuat.");
            if (target != 0)
            {
                if (!BoostPolicy.AllowedDuty(target)) throw new InvalidOperationException("Treaptă SMART invalidă.");
                foreach (string id in ids)
                {
                    var channel = channels[id];
                    if (channel.Control.ControlMode == ControlMode.Software)
                        throw new InvalidOperationException("Canal ocupat de alt control.");
                    // Only confirmed Fintek channels are admitted here.
                    active.Add(id, new(channel.Control, Stopwatch.GetTimestamp(), TimeSpan.Zero,
                        DateTimeOffset.MaxValue, target, false, channel.Device, null, Smart: true));
                    channel.Control.SetSoftware(target);
                    if (channel.Control.ControlMode != ControlMode.Software || channel.Control.SoftwareValue != target)
                        throw new InvalidOperationException("Treapta SMART nu a fost acceptată.");
                }
            }
            smartStatus = target == 0 ? "SMART ON • BIOS" : $"SMART ON • minim {target}% PWM";
        }
        catch (Exception ex)
        {
            DisarmSmart("SMART OFF • " + ex.Message);
        }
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
                if (gpuHot || (!boost.Smart && (now >= boost.Until ||
                    Stopwatch.GetElapsedTime(boost.Started) >= boost.Duration)) ||
                    cpuMax is null || !channels.TryGetValue(id, out var channel) ||
                    !ReferenceEquals(channel.Control, boost.Control))
                    Restore(id);
            }
            ApplySmart(rows, cpuMax);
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
                    ? $"Boost activ pe {active.Count} canal(e)." +
                        (active.Values.Any(x => !x.Smart) ?
                            $" Prima expirare manuală: {active.Values.Where(x => !x.Smart).Min(x => x.Until).ToLocalTime():HH:mm:ss}." : "")
                    : cpuMax is null ? "Monitorizare; temperatură CPU indisponibilă, boost blocat."
                    : channels.Count == 0 ? "Monitorizare; niciun canal compatibil detectat."
                    : "Monitorizare activă. Nicio comandă manuală de boost.";
            if (thermalReturn) message += " | GPU: revenire la Auto solicitată din cauza temperaturii sau telemetriei.";
            return last = new(rows, cpuMax, message, active.Count, fault,
                SmartEnabled, smartPolicy.CurrentDuty, smartStatus);
        }
        catch (Exception ex)
        {
            bool wasSmart = SmartEnabled;
            RestoreAll();
            if (wasSmart) smartStatus = "SMART OFF • citire hardware eșuată";
            return last = new(last.Rows.Select(x => x with { Value = null, CanBoost = false,
                    BoostActive = active.ContainsKey(x.Id),
                    RequestedDuty = active.TryGetValue(x.Id, out var request) ? request.Duty : null }).ToList(),
                null, "Citire hardware eșuată: " + ex.Message +
                (uncertainRestore.Count > 0 ? " | ATENȚIE: Auto incert." : ""),
                active.Count, uncertainRestore.Count > 0, false, 0, smartStatus);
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
        if (SmartEnabled && !gpu)
            throw new InvalidOperationException("Dezactivează SMART pentru control manual CPU/carcasă.");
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
        if (active.TryGetValue(id, out var running) && running.Smart)
            return DisableSmart();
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
        DisarmSmart("SMART OFF");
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
