using SpeedFanControl;
using LibreHardwareMonitor.Hardware.Motherboard.Lpc;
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
// Test the exact Fintek source compiled into the patched backend using fake I/O.
byte[] regs = new byte[256];
regs[0x94] = 0x0A; // channels 1/2 open-drain
regs[0x96] = 0x05; // channels 1/2 automatic duty
regs[0xAF] = 1; regs[0xBF] = 2;
regs[0xA0] = 3; regs[0xA1] = 0x00;
regs[0xB0] = 3; regs[0xB1] = 0x50;
regs[0xA3] = 100; regs[0xB3] = 110;
for(int p=0;p<5;p++) { regs[0xAA+p]=(byte)(200-p*15); regs[0xBA+p]=(byte)(210-p*15); }
var original = regs.ToArray();
var writes = new List<(byte Register,byte Value)>();
byte Read(byte reg) => regs[reg];
void Write(byte reg, byte value) { writes.Add((reg,value)); regs[reg]=value; }
void Reject(Action work, string reason) { bool rejected=false; try { work(); } catch(InvalidOperationException) { rejected=true; } catch(ArgumentOutOfRangeException) { rejected=true; } Check(rejected,reason); }
var fintek = new F71858CoolingCurve();
Check(fintek.ReadDuty(0,Read) > 0, "Valid duty read");
fintek.Set(0,255,Read,Write);
Check(regs[0xAA..0xAF].All(v=>v==255), "CPU curve at full duty");
Check(regs[0xBA..0xBF].SequenceEqual(original[0xBA..0xBF]), "Other channel untouched");
Check(writes.All(w=>w.Register>=0xAA && w.Register<=0xAE && w.Value==255), "Only five documented duty points");
fintek.Set(1,255,Read,Write);
Check(regs[0xBA..0xBF].All(v=>v==255), "Second fan full duty");
fintek.Set(0,null,Read,Write);
Check(regs[0xAA..0xAF].SequenceEqual(original[0xAA..0xAF]), "Exact first fan restore");
Check(regs[0xBA..0xBF].All(v=>v==255), "Second fan stays boosted");
fintek.Set(1,null,Read,Write);
Check(regs.SequenceEqual(original), "Exact full restore including unchanged BIOS settings");
int nWrites=writes.Count;
fintek.Set(0,null,Read,Write);
Check(writes.Count==nWrites,"Untouched channel default is no-op");
Reject(()=>fintek.Set(0,128,Read,Write),"Reject intermediate duty");
Reject(()=>fintek.Set(2,255,Read,Write),"Reject unconfirmed third channel");
regs[0x96]=4; // first in automatic RPM, 255 would mean LOW rpm
Reject(()=>fintek.Set(0,255,Read,Write),"Reject RPM mode before any writes");
regs[0x96]=5; regs[0x94]=9; // first DAC
Reject(()=>fintek.Set(0,255,Read,Write),"Reject DAC mode");
regs[0x94]=10; regs[0xAF]=3;
Reject(()=>fintek.Set(0,255,Read,Write),"Reject unmapped automatic fan");
regs[0xAF]=1; regs[0xA0]=0; regs[0xA1]=0;
Reject(()=>fintek.Set(0,255,Read,Write),"Reject missing tachometer");
regs[0xA0]=3;
Check(writes.Count==nWrites,"Unsupported inputs cause zero writes");
bool ignored=false;
void IgnoreOnce(byte reg,byte value) { if(reg==0xAC && value==255 && !ignored) { ignored=true; return; } Write(reg,value); }
Reject(()=>fintek.Set(0,255,Read,IgnoreOnce),"Readback failure triggers rollback");
Check(regs.SequenceEqual(original) && !fintek.HasBackup(0),"Rollback restores exact curve after partial failure");
fintek.Set(0,255,Read,Write);
regs[0x96]=4; nWrites=writes.Count;
Reject(()=>fintek.Set(0,null,Read,Write),"Reject restore into changed mode");
Check(writes.Count==nWrites && fintek.HasBackup(0),"Retain backup on configuration conflict");
regs[0x96]=5; regs[0xAB]=42;
Reject(()=>fintek.Set(0,null,Read,Write),"Reject externally changed curve");
Check(writes.Count==nWrites && fintek.HasBackup(0),"No partial restore on conflict");
regs[0xAB]=255; fintek.Set(0,null,Read,Write);
Check(regs.SequenceEqual(original) && !fintek.HasBackup(0),"Retry restore after verified configuration");
Console.WriteLine($"PASS: {checks} cooling-only policy, diagnostic and Fintek simulated I/O checks (no physical hardware access)");
