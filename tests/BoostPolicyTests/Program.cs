using SpeedFanControl;
int checks = 0;
void Check(bool test, string reason) { checks++; if (!test) throw new Exception(reason); }
Check(BoostPolicy.IsActualTemperature("CPU Core #1"), "Actual core temperature");
Check(BoostPolicy.IsActualTemperature("CPU Package"), "Actual package temperature");
Check(!BoostPolicy.IsActualTemperature("CPU Core #1 Distance to TjMax"), "Thermal headroom is not core temperature");
Check(!BoostPolicy.IsActualTemperature("CPU Core #1 distance to tj max"), "Alternative headroom label");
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
// Synthetic register report, no hardware or real user data.
string Report(string type, string mode) => "LPC F718XX\nHardware Monitor Registers\n" +
    "      00 01 02 03 04 05 06 07 08 09 0A 0B 0C 0D 0E 0F\n" +
    " 90  00 00 00 00 " + type + " 00 " + mode + " 00 00 00 00 00 00 00 00 00\n";
var diagnostic = FintekDiagnostics.Parse(Report("24", "24"));
Check(diagnostic.Count == 3, "Only three documented control channels");
Check(diagnostic[0] == new FintekChannel(1,0,0), "First channel independent bits");
Check(diagnostic[1] == new FintekChannel(2,1,1), "Second channel independent bits");
Check(diagnostic[2] == new FintekChannel(3,2,2), "Third channel independent bits");
Check(FintekDiagnostics.Parse(Report("FF","24")).Count == 0, "Reserved type bits invalid");
Check(FintekDiagnostics.Parse(Report("24","FF")).Count == 0, "Reserved mode bits invalid");
Check(FintekDiagnostics.Parse(Report("XX","24")).Count == 0, "Malformed hex rejected");
Check(FintekDiagnostics.Parse(Report("24","24").Replace("LPC F718XX","LPC Other")).Count == 0, "Other chip report rejected");
Check(FintekDiagnostics.Parse("LPC F718XX").Count == 0, "Missing report rejected");
Check(FintekDiagnostics.Parse(Report("24","24").Replace(" 90 "," 80 ")).Count == 0, "Missing register row rejected");
Console.WriteLine($"PASS: {checks} cooling-only policy and diagnostic checks (no physical hardware access)");
