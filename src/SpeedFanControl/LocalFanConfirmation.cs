namespace SpeedFanControl;

internal sealed class LocalFanConfirmation
{
    private readonly string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SpeedFanControl", "confirmed-map-v1.txt");
    private string? saved;

    internal LocalFanConfirmation()
    {
        try { saved = File.Exists(path) ? File.ReadAllText(path).Trim() : null; }
        catch { saved = null; }
    }

    internal bool IsConfirmed(string? fingerprint) => fingerprint is not null &&
        string.Equals(fingerprint, saved, StringComparison.Ordinal);

    internal void Confirm(string fingerprint)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, fingerprint);
        File.Move(temporary, path, true);
        saved = fingerprint;
    }
}
