namespace SpeedFanControl;

internal sealed class LocalFanConfirmation
{
    private readonly string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SpeedFanControl", "confirmed-pairs-v2.txt");
    private HashSet<string> saved = new(StringComparer.Ordinal);

    internal LocalFanConfirmation()
    {
        try
        {
            if (File.Exists(path))
                saved = File.ReadAllLines(path).Select(x=>x.Trim())
                    .Where(x=>x.Length==64 && x.All(Uri.IsHexDigit)).ToHashSet(StringComparer.Ordinal);
        }
        catch { saved.Clear(); }
    }

    internal bool IsConfirmed(string? fingerprint) => fingerprint is not null && saved.Contains(fingerprint);

    internal void Confirm(IEnumerable<string> fingerprints)
    {
        var next = saved.Concat(fingerprints).ToHashSet(StringComparer.Ordinal);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + ".tmp";
        File.WriteAllLines(temporary, next.Order());
        File.Move(temporary, path, true);
        saved = next;
    }
}
