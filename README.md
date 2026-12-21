# SpeedFanControl

Aplicație desktop Windows x64 pentru monitorizare locală hardware și boost de răcire.
Versiune 0.2.2, interfață simplificată, în validare. Nu este încă un release hardware-validat.

## Funcții
- Detectează senzorii raportați de LibreHardwareMonitor 0.9.6: temperaturi CPU per nucleu și package unde disponibile, GPU, placă de bază, stocare, RAM, tensiuni, sarcină, putere, RPM și PWM.
- Ecran principal: numai temperaturi și turații RPM, grupate după dispozitiv, trei indicatori CPU/GPU/ventilatoare active, actualizare la aproximativ 3 secunde fără resetarea scrollului. Datele tehnice complete (inclusiv min/max, tensiuni, sarcină, frecvențe și PWM) rămân în exportul CSV local la cerere. Canalele de boost sunt separate de senzorii RPM.
- Boost temporar **100%** pe fiecare canal compatibil și identificat de operator; 1–30 minute, implicit 10. Revenire la Auto/Default la expirare, la cerere și la închiderea normală; încercare la schimbare suspend/resume. Nu există profiluri de sub-turare, control tensiune, overclock, dezactivare protecții sau autostart.
- Pornire fără comenzi manuale de boost; controlul necesită Administrator, date CPU valide, control 0–100 compatibil, confirmare manuală a ventilatorului și absența altui software de control.
- Selectează un canal Control; RPM real este un senzor separat. Un procent solicitat nu garantează turația fizică. Numai operatorul poate valida corespondența canalului cu ventilatorul; nu se ghicește după nume. Pompe, controllere USB/EC și canale necunoscute nu sunt autorizate. Canalele fără suport sunt doar de citire.

## Rulare și build
Necesită Windows x64 și .NET Desktop Runtime 10. Descărcă artifactul Windows-x64 din Actions după un build verde; extrage **întregul** ZIP într-un folder și pornește SpeedFanControl.exe. Pentru senzori privilegiați/control, folosește Run as administrator doar după ce verifici sursa și artefactul. Aplicația nu instalează automat drivere; pentru PawnIO, consultă proiectul oficial LibreHardwareMonitor. Nu dezactiva protecțiile Windows pentru a forța accesul.
 
```powershell
dotnet run --project tests/BoostPolicyTests/BoostPolicyTests.csproj -c Release
dotnet publish src/SpeedFanControl/SpeedFanControl.csproj -c Release -r win-x64 --self-contained false -o out
```

CI folosește exclusiv runner Windows găzduit; nu lansează monitorizarea sau controlul fizic și nu utilizează un PC personal. Testele validează doar politica software. Nu se publică un release automat.

## Siguranță și limite
- Backend-ul depinde de modelul plăcii de bază, controller SuperIO, firmware, conectorul PWM/DC, driver și GPU. Ventilatoarele legate direct la sursă, senzorii inexistenți sau controlați exclusiv de firmware nu pot fi garantați.
- Pornește cu monitorizare și confirmă datele comparând cu BIOS sau un utilitar cunoscut (nu folosi simultan două controllere). Biblioteca poate avea efecte proprii de inițializare/cleanup; nu se pretinde izolare hardware absolută.
- Primul boost este la 100%, fără comandă de scădere. Codul upstream SetSoftware schimbă modul înaintea valorii; SessionSettings inițializează valoarea software la 100 și policy o verifică înainte de orice scriere, ca să nu ceară tranzitoriu 0%. Nu păstrează mod manual între sesiuni.
- Default este o solicitare către backend, nu dovadă fizică a revenirii la curba BIOS. În caz de eroare la restaurare, oprește alte comenzi și cere verificare. Dacă aplicația/driverul se blochează, este terminată forțat, PC-ul pierde curentul sau intră în suspendare, expirarea/revenirea la Auto nu poate fi garantată. Nu folosi nesupravegheat înainte de testul fizic. Verifică RPM și temperaturile și, dacă modul manual rămâne blocat, verifică firmware-ul după repornire normală.
- Nu rulează pe niciun calculator fără acord; nu trimite date externe. CSV se scrie doar la cerere. Nu folosi raportul hardware privat în repository public.
- Viteze intermediare/curbe automate vor fi adăugate numai după validarea individuală a ventilatoarelor și a protecțiilor termice. Nu se modifică BIOS, driver, tensiune, setări de securitate sau alte proiecte.

## Validare înainte de utilizare
1. Build și teste hardware-free verzi. Verifică SHA256SUMS.txt.
2. Deschide aplicația fără boost, confirmă senzorii și turațiile, identifică fizic header-ele. Notează modelul plăcii de bază și tipul de control local, fără a-l publica automat.
3. Cu PC-ul supravegheat și fără alte programe de control, testează un singur ventilator cunoscut, 1 minut, 100%. Confirmă creșterea RPM. Folosește Auto și verifică revenirea reală.
4. Verifică expirarea și închiderea normală; oprește dacă RPM nu corespunde sau temperaturile cresc. Abia apoi testează alte canale. Nu pretinde că toate ventilatoarele pot fi controlate.

Vezi [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

## Compatibilitate SuperIO
Fintek F71858 este monitorizat de biblioteca upstream, dar versiunea 0.9.6 nu expune control PWM pentru acest model. Implementarea viitoare necesită verificarea documentației exacte și a reviziei hardware, metoda de acces oficială, backup/restore al configurației de control, teste simulate și confirmare fizică. Nu se introduc registre ghicite, scanări de scriere sau driver custom nesemnat. Nu sunt publicate datele calculatorului utilizatorului.

### Fintek diagnostic stage (0.2.1)
CSV export, when no boost is active, additionally queries the upstream SuperIO diagnostic report for the exact Fintek F71858 device. Only decoded type/mode values for its three documented controllable channels are appended; the raw report is discarded. This uses the library's existing register-read/report pathway and is not a new low-level write mechanism. A broad hardware register report can have normal read-side effects; it is requested only during manual CSV export, never in the polling loop. The UI remains temperature/RPM only. Type 0=PWM push-pull, 2=PWM open-drain, 1/3=DAC; mode 0=automatic RPM, 1=automatic duty, 2=manual RPM, 3=reserved. Invalid/incomplete reports are not interpreted. Source: Fintek F71858 datasheet v0.26P, sections 7.4.3.25/26 (https://dtsheet.com/doc/637703/fintek-f71858dg), and upstream report implementation at https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/v0.9.6/LibreHardwareMonitorLib/Hardware/Motherboard/Lpc/F718XX.cs . The Linux kernel documentation (https://docs.kernel.org/hwmon/f71882fg.html) confirms manual operation is mode-dependent and BIOS electrical mode must be retained. No F71858 manual output changes until exact BIOS mode, chip revision and restoration path are confirmed. Synthetic parser tests run on hosted Windows, no local PC inventory committed.

### 0.2.2
Exclude thermal headroom (Distance to TjMax) from the dashboard's actual-temperature rows and CPU maximum; preserve the raw value in CSV. Append a diagnostic skip reason when Fintek report collection is prohibited because a manual boost is active or restoration is uncertain. No additional hardware writes or changes to supported fan control. For Fintek diagnostics, return to Auto, verify RPM, and export again.
