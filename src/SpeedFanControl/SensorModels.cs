namespace SpeedFanControl;

internal sealed record SensorRow(string Id, string Device, string Name, string Kind,
    float? Value, float? Min, float? Max, string Unit, bool CanBoost, bool BoostActive, int? RequestedDuty = null);
internal sealed record Snapshot(List<SensorRow> Rows, float? CpuMax, string Message, int ActiveCount, bool RestoreFault, bool SmartEnabled = false, int SmartDuty = 0, string SmartStatus = "SMART OFF");

