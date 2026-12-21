using System.Security.Cryptography;
using System.Text;
namespace SpeedFanControl;

internal sealed record FanPair(string Role, SensorRow Fan, SensorRow Control);
internal static class DashboardMapping
{
    internal static bool IsGpu(SensorRow row) => row.Id.StartsWith("/gpu", StringComparison.OrdinalIgnoreCase);
    internal static bool IsCpu(SensorRow row) => row.Id.StartsWith("/intelcpu/",StringComparison.OrdinalIgnoreCase) ||
        row.Id.StartsWith("/amdcpu/",StringComparison.OrdinalIgnoreCase) || row.Id.StartsWith("/cpu/",StringComparison.OrdinalIgnoreCase);
    internal static bool IsBoard(SensorRow row) => row.Id.StartsWith("/lpc/",StringComparison.OrdinalIgnoreCase) ||
        row.Id.StartsWith("/motherboard/",StringComparison.OrdinalIgnoreCase);
    internal static bool IsFintek(SensorRow row) => row.Device.EndsWith(" / Fintek F71858",StringComparison.OrdinalIgnoreCase);

    internal static FanPair? Match(IEnumerable<SensorRow> source, string role)
    {
        var rows = source.ToArray();
        var fans = rows.Where(x => x.Kind == "Fan" && (role switch
        {
            "CPU" => IsFintek(x) && x.Name == "Fan #1",
            "CASE" => IsFintek(x) && x.Name == "Fan #2",
            "GPU" => IsGpu(x) && x.Name == "GPU Fan",
            _ => false
        })).ToArray();
        if (fans.Length != 1) return null;
        var fan = fans[0];
        var controls = rows.Where(x => x.Kind == "Control" && x.Device == fan.Device &&
            x.Name == (role == "GPU" ? "GPU Fan" : fan.Name + " PWM")).ToArray();
        if (controls.Length != 1) return null;
        return new(role, fan, controls[0]);
    }

    internal static string? Fingerprint(IEnumerable<FanPair?> source)
    {
        var pairs = source.ToArray();
        if (pairs.Length != 3 || pairs.Any(x=>x is null) ||
            pairs.Select(x=>x!.Control.Id).Distinct().Count()!=3 ||
            pairs.Select(x=>x!.Fan.Id).Distinct().Count()!=3) return null;
        string input = string.Join("\n", pairs.OrderBy(x=>x!.Role).Select(x =>
            x!.Role + "|" + x.Fan.Device + "|" + x.Fan.Id + "|" + x.Control.Id));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("SpeedFanControl/map-v1\n" + input)));
    }
}
