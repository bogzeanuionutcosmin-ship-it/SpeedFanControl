namespace SpeedFanControl;

// Monotonic time. Zero represents BIOS control, never zero PWM.
internal sealed class SmartCoolingPolicy
{
    internal int CurrentDuty { get; private set; }
    private int candidate = -1;
    private double since, previous = double.NaN;

    internal static int Tier(float t) => t >= 75 ? 90 : t >= 70 ? 80 : t >= 65 ? 70 : t >= 60 ? 60 : 0;

    internal void Reset()
    {
        CurrentDuty = 0;
        candidate = -1;
        previous = double.NaN;
        since = 0;
    }

    internal int Update(float? temperature, double seconds)
    {
        if (!BoostPolicy.ValidTemperature(temperature) || !double.IsFinite(seconds))
        {
            Reset();
            return 0;
        }
        // A missing observation interval must not count as stable time.
        if (double.IsFinite(previous) && (seconds < previous || seconds - previous > 10))
            candidate = -1;
        previous = seconds;

        int raw = Tier(temperature!.Value);
        int wanted = raw > CurrentDuty ? raw : Math.Min(CurrentDuty, Tier(temperature.Value + 4));
        if (wanted == CurrentDuty)
        {
            candidate = -1;
            return CurrentDuty;
        }
        if (candidate != wanted)
        {
            candidate = wanted;
            since = seconds;
            return CurrentDuty;
        }
        if (seconds - since >= (wanted > CurrentDuty ? 5 : 60))
        {
            CurrentDuty = wanted;
            candidate = -1;
        }
        return CurrentDuty;
    }
}
