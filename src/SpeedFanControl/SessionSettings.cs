using LibreHardwareMonitor.Hardware;
namespace SpeedFanControl;

// Never persist a software-mode setting across process restarts. On the pinned
// backend an unset mode is Undefined; a new software value must start at 100,
// not zero, because SetSoftware sets the mode first.
internal sealed class SessionSettings : ISettings
{
    private readonly Dictionary<string, string> values = new(StringComparer.Ordinal);
    public bool Contains(string name) => values.ContainsKey(name);
    public string GetValue(string name, string value) =>
        values.TryGetValue(name, out var saved) ? saved :
        name.EndsWith("/control/value", StringComparison.Ordinal) ? "100" : value;
    public void SetValue(string name, string value) => values[name] = value;
    public void Remove(string name) => values.Remove(name);
}
