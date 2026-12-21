namespace SpeedFanControl;

internal static class BoostPolicy
{
    internal const float FullDuty = 100;
    internal const int MaximumMinutes = 30;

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
