using System.Globalization;
namespace SpeedFanControl;

// Parse the documented LHM F718XX diagnostic report. No direct port access or
// hardware control. Fintek F71858 DG datasheet V0.26P §§7.4.3.25–26.
// Only FAN1–3 have documented control fields; FAN4 is not controllable here.
internal sealed record FintekChannel(int Number, int ElectricalType, int Mode);
internal static class FintekDiagnostics
{
    internal static IReadOnlyList<FintekChannel> Parse(string report)
    {
        if (!report.Contains("LPC F718XX", StringComparison.Ordinal))
            return Array.Empty<FintekChannel>();
        var lines = report.Split('\n');
        int header = Array.FindIndex(lines, line => line.Trim() == "Hardware Monitor Registers");
        if (header < 0) return Array.Empty<FintekChannel>();
        byte[]? row = null;
        for (int i = header + 1; i < lines.Length && i < header + 23; i++)
        {
            var fields = lines[i].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length != 17 || fields[0] != "90") continue;
            if (row is not null) return Array.Empty<FintekChannel>();
            row = new byte[16];
            for (int j = 0; j < 16; j++)
                if (fields[j+1].Length != 2 || !byte.TryParse(fields[j+1],
                    NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out row[j]))
                    return Array.Empty<FintekChannel>();
        }
        // Reserved top bits are documented zero; reject invalid or bus-error data.
        if (row is null || (row[4] & 0xC0) != 0 || (row[6] & 0xC0) != 0)
            return Array.Empty<FintekChannel>();
        return Enumerable.Range(0, 3).Select(i => new FintekChannel(i+1,
            (row[4] >> (2*i)) & 3, (row[6] >> (2*i)) & 3)).ToArray();
    }
}
