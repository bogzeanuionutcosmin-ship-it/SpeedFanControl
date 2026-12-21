# Third-party components

LibreHardwareMonitorLib 0.9.6 — LibreHardwareMonitor contributors and Michael Möller.
MPL-2.0. Modified upstream library in the application, pinned commit 3d331e3370efb858411f19511373eff65a218701; corresponding source, modifications and notices:
https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/tree/v0.9.6
https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/v0.9.6/LICENSE
https://www.nuget.org/packages/LibreHardwareMonitorLib/0.9.6
Application modifications under MPL-2.0: tools/prepare-lhm.ps1 and vendor-patches/F71858CoolingCurve.cs in this repository. The exact pinned upstream LICENSE, THIRD-PARTY-NOTICES.txt, PawnIO COPYING and Aga.Controls license accompany the build. The test harness uses the stock NuGet API only; the application compiles the patched project.

Review upstream Licenses directory and package dependency notices before any public release.
PawnIO may be required for privileged sensors: use only the official upstream driver and
instructions. It is not downloaded, installed or bundled by this application's build.
This repository does not grant additional rights over third-party components.
