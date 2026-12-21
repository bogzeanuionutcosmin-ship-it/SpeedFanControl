using SpeedFanControl;
int checks = 0;
void Check(bool test, string reason) { checks++; if (!test) throw new Exception(reason); }
Check(BoostPolicy.CanEnterSoftware(100, 40, 0, 100, 65), "Valid full boost");
Check(!BoostPolicy.CanEnterSoftware(0, 40, 0, 100, 65), "Never enter software with initial zero duty");
Check(!BoostPolicy.CanEnterSoftware(90, 40, 0, 100, 65), "Reject stale non-full software value");
Check(!BoostPolicy.CanEnterSoftware(100, null, 0, 100, 65), "Missing control reading");
Check(!BoostPolicy.CanEnterSoftware(100, float.NaN, 0, 100, 65), "Invalid control reading");
Check(!BoostPolicy.CanEnterSoftware(100, 40, 0, 90, 65), "Unsupported maximum");
Check(!BoostPolicy.CanEnterSoftware(100, 40, -1, 100, 65), "Invalid range");
Check(!BoostPolicy.CanEnterSoftware(100, 40, 0, 100, null), "Missing CPU temperature");
Check(!BoostPolicy.CanEnterSoftware(100, 40, 0, 100, float.PositiveInfinity), "Invalid temperature");
Check(BoostPolicy.Duration(30) == TimeSpan.FromMinutes(30), "Duration maximum");
foreach (int n in new[] { 0, 31, -1 })
{
    bool rejected = false;
    try { BoostPolicy.Duration(n); } catch (ArgumentOutOfRangeException) { rejected = true; }
    Check(rejected, "Reject duration " + n);
}
var settings = new SessionSettings();
const string key = "/lpc/test/control/0/control/value";
Check(settings.GetValue(key, "0") == "100", "Seed full duty before mode change");
Check(settings.GetValue("/lpc/test/control/0/control/mode", "0") == "0", "Undefined initial mode");
settings.SetValue(key, "50");
Check(settings.GetValue(key, "0") == "50", "In-session values retained");
Check(new SessionSettings().GetValue(key, "0") == "100", "No persistence across sessions");
Console.WriteLine($"PASS: {checks} cooling-only policy checks (no physical hardware access)");
