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
// Test intermediate floors preserve all original firmware demands.
fintek.Set(0,178,Read,Write);
Check(regs[0xAA..0xAF].SequenceEqual(original[0xAA..0xAF].Select(v=>Math.Max(v,(byte)178))),"Intermediate duty preserves higher BIOS demand");
Check(regs[0xBA..0xBF].SequenceEqual(original[0xBA..0xBF]),"Intermediate CPU floor does not touch case");
Reject(()=>fintek.Set(0,204,Read,Write),"Stop before changing floor");
fintek.Set(0,null,Read,Write);
Check(regs.SequenceEqual(original),"Intermediate exact Auto restoration");
foreach(int duty in new[]{60,70,80,90}) Check(BoostPolicy.CanStartDuty(duty,40,0,100,65),"Allowed bounded boost "+duty);
foreach(int duty in new[]{0,50,59,61,95,100,101}) Check(!BoostPolicy.CanStartDuty(duty,40,0,100,65),"Reject duty "+duty);
Check(!BoostPolicy.CanStartDuty(60,70,0,100,65),"Never request below current auto");
Check(!BoostPolicy.CanStartDuty(70,null,0,100,65),"Missing duty");
Check(BoostPolicy.GpuMayStart(50)&&!BoostPolicy.GpuMayStart(61),"GPU start thermal gate");
Check(BoostPolicy.GpuMayContinue(55,50)&&!BoostPolicy.GpuMayContinue(60,50)&&!BoostPolicy.GpuMayContinue(70,65)&&!BoostPolicy.GpuMayContinue(null,50),"GPU fallback thermal gates");
// Synthetic device names only, never actual personal sensor inventory.
SensorRow R(string id,string device,string name,string kind) => new(id,device,name,kind,40,null,null,"",true,false);
SensorRow[] sample=[
 R("/lpc/test/fan/0","Test Board / Fintek F71858","Fan #1","Fan"),
 R("/lpc/test/control/0","Test Board / Fintek F71858","Fan #1 PWM","Control"),
 R("/lpc/test/fan/1","Test Board / Fintek F71858","Fan #2","Fan"),
 R("/lpc/test/control/1","Test Board / Fintek F71858","Fan #2 PWM","Control"),
 R("/gpu-nvidia/0/fan/0","Test GPU","GPU Fan","Fan"),
 R("/gpu-nvidia/0/control/0","Test GPU","GPU Fan","Control")];
var pairs=new[]{"CPU","GPU","CASE"}.Select(role=>DashboardMapping.Match(sample,role)).ToArray();
Check(pairs.All(x=>x is not null),"Explicit paired dashboard controls");
string? fp=DashboardMapping.Fingerprint(pairs);
Check(fp is not null&&fp==DashboardMapping.Fingerprint(pairs.Reverse()),"Stable local fingerprint");
Check(DashboardMapping.Match(sample.Append(sample[0]),"CPU")==null,"Reject ambiguous fan");
Check(DashboardMapping.Fingerprint(new[]{pairs[0],null,pairs[2]})==null,"Missing channel invalidates confirmation");
var changed=sample.Select(x=>x.Id=="/gpu-nvidia/0/control/0"?x with {Id="/gpu-nvidia/1/control/0"}:x).ToArray();
Check(fp!=DashboardMapping.Fingerprint(new[]{"CPU","GPU","CASE"}.Select(role=>DashboardMapping.Match(changed,role))),"Changed hardware identity invalidates confirmation");
// Legacy NVAPI reports the single tachometer as "GPU", not "GPU Fan".
var legacy=sample.Select(x=>x.Id=="/gpu-nvidia/0/fan/0"?x with {Name="GPU",Id="/gpu-nvidia/0/fan/1"}:x).ToArray();
var legacyGpu=DashboardMapping.Match(legacy,"GPU");
Check(legacyGpu is not null && legacyGpu.Fan.Name=="GPU","Legacy NVIDIA tachometer/control pair");
var noGpu=sample.Where(x=>!DashboardMapping.IsGpu(x)).ToArray();
Check(DashboardMapping.PairFingerprint(DashboardMapping.Match(noGpu,"CPU"))==DashboardMapping.PairFingerprint(pairs[0]),"CPU confirmation independent of GPU");
Check(DashboardMapping.PairFingerprint(DashboardMapping.Match(noGpu,"CASE"))==DashboardMapping.PairFingerprint(pairs[2]),"Case confirmation independent of GPU");
Check(DashboardMapping.PairFingerprint(DashboardMapping.Match(noGpu,"GPU"))==null,"Missing GPU does not fabricate control");
var readOnlyGpu=legacy.Where(x=>x.Id!="/gpu-nvidia/0/control/0").ToArray();
Check(DashboardMapping.FindFan(readOnlyGpu,"GPU") is not null && DashboardMapping.Match(readOnlyGpu,"GPU") is null,"RPM shown independently of controllability");
Check(DashboardMapping.Match(legacy.Append(R("/gpu-nvidia/0/fan/2","Test GPU","GPU Fan 2","Fan")),"GPU")==null,"Do not guess multiple GPU fan mappings");
Check(DashboardMapping.Match(legacy.Append(R("/gpu-nvidia/0/control/1","Test GPU","GPU Fan 2","Control")),"GPU")==null,"Do not guess multiple GPU controls");
Check(DashboardMapping.PairFingerprint(legacyGpu)!=DashboardMapping.PairFingerprint(pairs[1]),"Changed pair identity requires own confirmation");
// SMART uses a monotonic test clock and zero represents firmware Auto.
var smartPolicy = new SmartCoolingPolicy();
Check(SmartCoolingPolicy.Tier(59.9f)==0 && SmartCoolingPolicy.Tier(60)==60 &&
    SmartCoolingPolicy.Tier(65)==70 && SmartCoolingPolicy.Tier(70)==80 &&
    SmartCoolingPolicy.Tier(75)==90,"SMART exact thresholds");
Check(smartPolicy.Update(62,0)==0 && smartPolicy.Update(62,4)==0 &&
    smartPolicy.Update(62,5)==60,"Rise requires five seconds");
Check(smartPolicy.Update(72,6)==60 && smartPolicy.Update(72,11)==80,"Raise to hotter tier");
Check(smartPolicy.Update(67,12)==80,"Four degree hysteresis");
Check(smartPolicy.Update(65,13)==80,"Begin slow fall");
for (int tick=15;tick<=71;tick+=2) Check(smartPolicy.Update(65,tick)==80,"No early reduction");
Check(smartPolicy.Update(65,73)==70,"Fall after sixty seconds");
Check(smartPolicy.Update(54,74)==70,"Start return to BIOS delay");
for(int tick=76;tick<134;tick+=2) smartPolicy.Update(54,tick);
Check(smartPolicy.Update(54,134)==0,"Return to BIOS, not zero duty");
smartPolicy.Reset();
Check(smartPolicy.Update(76,0)==0 && smartPolicy.Update(76,20)==0 &&
    smartPolicy.Update(76,25)==90,"Unobserved interval cannot satisfy rise");
Check(smartPolicy.Update(null,26)==0 && smartPolicy.CurrentDuty==0,"Invalid telemetry resets policy");
Check(smartPolicy.Update(90,27)==0 && smartPolicy.Update(50,29)==0 &&
    smartPolicy.Update(90,32)==0 && smartPolicy.Update(90,37)==90,"Transient temperature spike resets timing");
Check(smartPolicy.Update(float.NaN,38)==0,"Invalid temperature returns to Auto");
Console.WriteLine($"PASS: {checks} cooling-only policy, SMART cooling, dashboard mapping, diagnostic and Fintek simulated I/O checks (no physical hardware access)");
