# Prepare an exact, locally patched MPL-2.0 upstream source tree.
# The clone is build-only; never installs or executes a driver.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$vendor = Join-Path $root 'vendor/LibreHardwareMonitor'
$pin = '3d331e3370efb858411f19511373eff65a218701'
function Invoke-Git {
    & git @args
    if ($LASTEXITCODE -ne 0) { throw "Git failed: $args" }
}
if (Test-Path $vendor) { throw "Use a fresh checkout without vendor/LibreHardwareMonitor; no existing files will be overwritten." }
New-Item -ItemType Directory -Force -Path $vendor | Out-Null
Invoke-Git -C $vendor init
Invoke-Git -C $vendor remote add origin https://github.com/LibreHardwareMonitor/LibreHardwareMonitor.git
Invoke-Git -C $vendor fetch --depth 1 origin $pin
Invoke-Git -C $vendor checkout --detach FETCH_HEAD
if ((& git -C $vendor rev-parse HEAD).Trim() -ne $pin) { throw 'Unexpected upstream commit' }
function Replace-Exact([string]$path, [string]$old, [string]$new) {
    $file = Join-Path $vendor $path
    $s = [IO.File]::ReadAllText($file).Replace("`r`n","`n")
    $old = $old.Replace("`r`n","`n")
    $new = $new.Replace("`r`n","`n")
    $first = $s.IndexOf($old,[StringComparison]::Ordinal)
    if ($first -lt 0 -or $s.IndexOf($old,$first+$old.Length,[StringComparison]::Ordinal) -ge 0) {
        throw "Unexpected source layout: $path"
    }
    [IO.File]::WriteAllText($file,$s.Replace($old,$new),[Text.UTF8Encoding]::new($false))
}
$lpc = 'LibreHardwareMonitorLib/Hardware/Motherboard/Lpc/F718XX.cs'
Replace-Exact $lpc '    private readonly ushort _address;' @'
    private readonly ushort _address;
    private readonly F71858CoolingCurve _f71858Cooling = new();
'@
Replace-Exact $lpc 'Controls = new float?[chip == Chip.F71878AD || chip == Chip.F71889AD ? 3 : (chip == Chip.F71882 ? 4 : 0)];' 'Controls = new float?[chip == Chip.F71858 ? 2 : (chip == Chip.F71878AD || chip == Chip.F71889AD ? 3 : (chip == Chip.F71882 ? 4 : 0))];'
Replace-Exact $lpc @'
        if (index < 0 || index >= Controls.Length)
            throw new ArgumentOutOfRangeException(nameof(index));

        if (!Mutexes.WaitIsaBus(10))
            return;
'@ @'
        if (index < 0 || index >= Controls.Length)
            throw new ArgumentOutOfRangeException(nameof(index));

        if (Chip == Chip.F71858)
        {
            if (!value.HasValue && !_f71858Cooling.HasBackup(index))
                return;
            if (!Mutexes.WaitIsaBus(100))
                throw new InvalidOperationException("Fintek ISA bus busy; no fan write attempted.");
            try { _f71858Cooling.Set(index, value, ReadByte, WriteByte); }
            finally { Mutexes.ReleaseIsaBus(); }
            return;
        }

        if (!Mutexes.WaitIsaBus(10))
            return;
'@
Replace-Exact $lpc @'
            if (Chip == Chip.F71882 || Chip == Chip.F71889AD)
            {
                Controls[i] = ReadByte((byte)(FAN_PWM_REG[i])) * 100.0f / 0xFF;
            }
'@ @'
            if (Chip == Chip.F71858)
            {
                Controls[i] = _f71858Cooling.ReadDuty(i, ReadByte);
            }
            else if (Chip == Chip.F71882 || Chip == Chip.F71889AD)
            {
                Controls[i] = ReadByte((byte)(FAN_PWM_REG[i])) * 100.0f / 0xFF;
            }
'@
# Release the existing polling lock even if a driver read throws.
Replace-Exact $lpc @'
        for (int i = 0; i < Voltages.Length; i++)
'@ @'
        try
        {
        for (int i = 0; i < Voltages.Length; i++)
'@
Replace-Exact $lpc @'
        Mutexes.ReleaseIsaBus();
    }

    /// <inheritdoc />
    public void Close()
    {
        _port.Close();
    }
'@ @'
        }
        finally { Mutexes.ReleaseIsaBus(); }
    }

    /// <inheritdoc />
    public void Close()
    {
        if (Chip == Chip.F71858)
            for (int i = 0; i < 2; i++)
                if (_f71858Cooling.HasBackup(i))
                    SetControl(i, null);
        _port.Close();
    }
'@
$super = 'LibreHardwareMonitorLib/Hardware/Motherboard/SuperIOHardware.cs'
Replace-Exact $super @'
            case Chip.F71858:
                v.Add(new Voltage("VCC3V", 0, 150, 150));
                v.Add(new Voltage("VSB3V", 1, 150, 150));
                v.Add(new Voltage("Battery", 2, 150, 150));

                for (int i = 0; i < superIO.Temperatures.Length; i++)
                    t.Add(new Temperature("Temperature #" + (i + 1), i));

                for (int i = 0; i < superIO.Fans.Length; i++)
                    f.Add(new Fan("Fan #" + (i + 1), i));

                break;
'@ @'
            case Chip.F71858:
                v.Add(new Voltage("VCC3V", 0, 150, 150));
                v.Add(new Voltage("VSB3V", 1, 150, 150));
                v.Add(new Voltage("Battery", 2, 150, 150));

                for (int i = 0; i < superIO.Temperatures.Length; i++)
                    t.Add(new Temperature("Temperature #" + (i + 1), i));

                for (int i = 0; i < superIO.Fans.Length; i++)
                    f.Add(new Fan("Fan #" + (i + 1), i));

                for (int i = 0; i < superIO.Controls.Length; i++)
                    c.Add(new Control("Fan #" + (i + 1) + " PWM", i));

                break;
'@
$control = 'LibreHardwareMonitorLib/Hardware/Control.cs'
Replace-Exact $control @'
    public void SetSoftware(float value)
    {
        ControlMode = ControlMode.Software;
        SoftwareValue = value;
    }
'@ @'
    public void SetSoftware(float value)
    {
        if (ControlMode != ControlMode.Software)
        {
            // The mode event applies SoftwareValue. Set the backing field
            // first, without a separate hardware callback or stale duty pulse.
            _softwareValue = value;
            ControlMode = ControlMode.Software;
            _settings.SetValue(new Identifier(Identifier, "value").ToString(), value.ToString(CultureInfo.InvariantCulture));
        }
        else
            SoftwareValue = value;
    }
'@
# Keep the application's one target; do not publish an upstream NuGet package.
$project = 'LibreHardwareMonitorLib/LibreHardwareMonitorLib.csproj'
Replace-Exact $project '<TargetFrameworks>net472;netstandard2.0;net8.0;net9.0;net10.0</TargetFrameworks>' '<TargetFramework>net10.0</TargetFramework>'
Replace-Exact $project '<GeneratePackageOnBuild>true</GeneratePackageOnBuild>' '<GeneratePackageOnBuild>false</GeneratePackageOnBuild>'
Copy-Item (Join-Path $root 'vendor-patches/F71858CoolingCurve.cs') (Join-Path $vendor 'LibreHardwareMonitorLib/Hardware/Motherboard/Lpc/F71858CoolingCurve.cs')
Write-Host "Prepared pinned LibreHardwareMonitor $pin with cooling-only Fintek extension."
