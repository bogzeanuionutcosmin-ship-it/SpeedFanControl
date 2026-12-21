namespace SpeedFanControl;

internal static class BoostPolicy
{
    internal const float FullDuty = 100;
    internal const int MaximumMinutes = 30;
    internal static readonly int[] DutySteps = [60, 70, 80, 90];

    internal static bool AllowedDuty(int duty) => duty is 60 or 70 or 80 or 90;

    internal static bool CanStartDuty(int requested, float? reportedDuty, float min, float max, float? cpuTemperature) =>
        AllowedDuty(requested) && ValidDuty(reportedDuty) && requested > reportedDuty!.Value &&
        RangeAllowsBoost(min, max) && requested >= min && ValidTemperature(cpuTemperature);

    // GPU manual duty cannot preserve the firmware curve. Only permit it
    // while cool, and return to firmware promptly if it warms or telemetry fails.
    internal static bool GpuMayStart(float? temperature) => ValidTemperature(temperature) && temperature <= 60;
    internal static bool GpuMayContinue(float? temperature, float? baseline) =>
        ValidTemperature(temperature) && ValidTemperature(baseline) &&
        temperature < 70 && temperature < baseline!.Value + 10;

    internal static bool ValidDuty(float? duty) =>
        duty.HasValue && float.IsFinite(duty.Value) && duty.Value >= 0 && duty.Value <= 100;

    // The upstream library reports distance to the thermal limit in °C,
    // but that is a headroom value, not an actual temperature.
    internal static bool IsActualTemperature(string sensorName) =>
        !sensorName.Contains("Distance to TjMax", StringComparison.OrdinalIgnoreCase) &&
        !sensorName.Contains("Distance to Tj Max", StringComparison.OrdinalIgnoreCase);

    internal static bool ValidTemperature(float? temperature) =>
        temperature.HasValue && float.IsFinite(temperature.Value) &&
        temperature.Value > 0 && temperature.Value <= 125;

    internal static bool RangeAllowsBoost(float min, float max) =>
        float.IsFinite(min) && float.IsFinite(max) && min >= 0 && min <= max && max == FullDuty;

    // The pinned LHM Control.SetSoftware changes mode before assigning the value.
    // Seed the initial software duty to 100 and check it before switching modes.
    internal static bool CanEnterSoftware(float priorSoftwareDuty, float? reportedDuty,
        float min, float max, float? cpuTemperature) =>
        priorSoftwareDuty == FullDuty && ValidDuty(reportedDuty) &&
        RangeAllowsBoost(min, max) && ValidTemperature(cpuTemperature);

    internal static TimeSpan Duration(int minutes)
    {
        if (minutes is < 1 or > MaximumMinutes)
            throw new ArgumentOutOfRangeException(nameof(minutes));
        return TimeSpan.FromMinutes(minutes);
    }
}
