using System.Globalization;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace SpeedFanControl;

internal sealed class MonitorForm : Form
{
    private static readonly Color Canvas = Color.FromArgb(21,28,38);
    private static readonly Color Surface = Color.FromArgb(32,42,55);
    private static readonly Color Ink = Color.FromArgb(235,241,249);
    private static readonly Color Muted = Color.FromArgb(167,182,198);
    private static readonly Color Cool = Color.FromArgb(100,220,178);
    private static readonly Color Warm = Color.FromArgb(255,190,94);
    private static readonly Color Hot = Color.FromArgb(255,120,115);
    private readonly HardwareSession hardware = new();
    private readonly LocalFanConfirmation confirmation = new();
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 2000 };
    private readonly Label cpuSummary = MetricValue(), gpuSummary = MetricValue();
    private readonly Label cpuLoad = Small(), gpuLoad = Small();
    private readonly Label status = Small();
    private readonly NumericUpDown duration = new() { Minimum=1,Maximum=30,Value=10,Width=55 };
    private readonly Button auto = ButtonFor("AUTO toate"), export = ButtonFor("Export CSV");
    private readonly Button smart = ButtonFor("SMART COOLING OFF");
    private readonly Button confirm = ButtonFor("Confirmă maparea o singură dată");
    private readonly DataGridView disk = Grid();
    private readonly Zone cpu = new("CPU", "Procesor • temperaturile nucleelor", "Cooler procesor (Fan #1)");
    private readonly Zone gpu = new("GPU", "Placă video • temperatură", "Cooler placă video");
    private readonly Zone enclosure = new("CASE", "Interior • senzori placă de bază", "Evacuare carcasă (Fan #2)");
    private readonly bool elevated;
    private Snapshot? snapshot;
    private Task pendingPoll = Task.CompletedTask;
    private bool busy, closing, allowClose, restorePending;

    private sealed class Zone
    {
        internal readonly string Role;
        internal readonly DataGridView Temperatures = Grid();
        internal readonly Label Rpm = MetricValue();
        internal readonly Label State = Small();
        internal readonly ComboBox Duty = new() { DropDownStyle=ComboBoxStyle.DropDownList, Width=85 };
        internal readonly Button Start = ButtonFor("BOOST", true), Stop = ButtonFor("STOP / AUTO");
        internal readonly TableLayoutPanel Panel;
        internal FanPair? Pair;
        internal string? Fingerprint => DashboardMapping.PairFingerprint(Pair);

        internal Zone(string role, string title, string fanName)
        {
            Role=role;
            Panel=new TableLayoutPanel { Dock=DockStyle.Fill, ColumnCount=2, RowCount=2, BackColor=Surface, Padding=new Padding(10), Margin=new Padding(0,0,0,7) };
            Panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,54));
            Panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,46));
            Panel.RowStyles.Add(new RowStyle(SizeType.Absolute,30));
            Panel.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            Panel.Controls.Add(new Label { Text=title, ForeColor=Ink, AutoSize=true,Font=new Font("Segoe UI",12,FontStyle.Bold)},0,0);
            Panel.Controls.Add(new Label { Text=fanName,ForeColor=Ink,AutoSize=true,Font=new Font("Segoe UI",11,FontStyle.Bold)},1,0);
            Panel.Controls.Add(Temperatures,0,1);
            var fan=new TableLayoutPanel { Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new Padding(12,0,0,0),Margin=new Padding(0) };
            // Keep the command strip stationary even if status text changes.
            fan.RowStyles.Add(new RowStyle(SizeType.Absolute,42));
            fan.RowStyles.Add(new RowStyle(SizeType.Absolute,40));
            fan.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            fan.RowStyles.Add(new RowStyle(SizeType.Absolute,0));
            Rpm.Text="— RPM"; fan.Controls.Add(Rpm,0,0);
            Duty.Items.AddRange(BoostPolicy.DutySteps.Select(x=>(object)(x+"%")).ToArray());
            Duty.SelectedIndex=1; Duty.BackColor=Surface; Duty.ForeColor=Ink;
            var actions=new FlowLayoutPanel { Dock=DockStyle.Fill,AutoSize=true,WrapContents=true,Margin=new Padding(0) };
            actions.Controls.AddRange([Duty,Start,Stop]);
            fan.Controls.Add(actions,0,1);
            State.Text="Auto / BIOS"; fan.Controls.Add(State,0,2);
            Panel.Controls.Add(fan,1,1);
        }

        internal int Requested => BoostPolicy.DutySteps[Math.Clamp(Duty.SelectedIndex,0,BoostPolicy.DutySteps.Length-1)];
    }

    internal MonitorForm()
    {
        Text="SpeedFanControl | Răcire PC";
        Width=1120; Height=900; MinimumSize=new Size(880,730);
        StartPosition=FormStartPosition.CenterScreen;
        AutoScaleMode=AutoScaleMode.Font; Font=new Font("Segoe UI",10); BackColor=Canvas; ForeColor=Ink;
        using var identity=WindowsIdentity.GetCurrent();
        elevated=new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);

        var root=new TableLayoutPanel { Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new Padding(13) };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute,42));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute,94));
        root.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(new Label { Text="SpeedFanControl   |   Răcire PC",AutoSize=true,Font=new Font("Segoe UI",19,FontStyle.Bold)},0,0);
        var metrics=new TableLayoutPanel { Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=new Padding(0,0,0,7) };
        metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50)); metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
        metrics.Controls.Add(Metric("CPU • temperatură maximă",cpuSummary,cpuLoad),0,0);
        metrics.Controls.Add(Metric("GPU • temperatură maximă",gpuSummary,gpuLoad),1,0);
        root.Controls.Add(metrics,0,1);

        var bodyScroll=new Panel { Dock=DockStyle.Fill, AutoScroll=true, Margin=new Padding(0) };
        var body=new TableLayoutPanel { Dock=DockStyle.Top,ColumnCount=1,RowCount=4,AutoSize=true,
            AutoSizeMode=AutoSizeMode.GrowAndShrink,Margin=new Padding(0) };
        body.RowStyles.Add(new RowStyle(SizeType.Absolute,208));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute,175));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute,142));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute,180));
        body.Controls.Add(cpu.Panel,0,0); body.Controls.Add(gpu.Panel,0,1);
        var drives=new TableLayoutPanel { Dock=DockStyle.Fill,ColumnCount=1,RowCount=2,BackColor=Surface,Padding=new Padding(10),Margin=new Padding(0,0,0,7) };
        drives.RowStyles.Add(new RowStyle(SizeType.Absolute,28)); drives.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        drives.Controls.Add(new Label { Text="HDD / SSD • temperaturi (fără canal dedicat de ventilator)",AutoSize=true,Font=new Font("Segoe UI",11,FontStyle.Bold)},0,0);
        drives.Controls.Add(disk,0,1); body.Controls.Add(drives,0,2); body.Controls.Add(enclosure.Panel,0,3);
        bodyScroll.Controls.Add(body);
        root.Controls.Add(bodyScroll,0,2);

        var footer=new TableLayoutPanel { Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,AutoSize=true,Margin=new Padding(0) };
        var controls=new FlowLayoutPanel { Dock=DockStyle.Fill,AutoSize=true,WrapContents=true };
        confirm.MinimumSize=new Size(220,30);
        controls.Controls.AddRange([new Label { Text="Boost (minute):",AutoSize=true,Padding=new Padding(0,6,0,0)},duration,auto,smart,export,confirm]);
        footer.Controls.Add(controls,0,0);
        footer.Controls.Add(new Label { Text="Treapta 60–90% este PWM, nu RPM fix. BIOS poate cere mai mult. Închide alte utilitare de control.",AutoSize=true,ForeColor=Muted },0,1);
        status.MaximumSize=new Size(1030,0); footer.Controls.Add(status,0,2);
        root.Controls.Add(footer,0,3); Controls.Add(root);

        foreach(var z in Zones)
        {
            z.Start.Click+=async (_,_)=>await ApplyBoost(z);
            z.Stop.Click+=async (_,_)=>await StopBoost(z);
            z.Duty.SelectedIndexChanged+=(_,_)=>UpdateButtons();
        }
        auto.Click+=async (_,_)=>await RestoreAuto();
        smart.MinimumSize=new Size(158,30);
        smart.Click+=async (_,_)=>await ToggleSmart();
        export.Click+=async (_,_)=>await ExportCsv();
        confirm.Click+=(_,_)=>ConfirmMapping();
        timer.Tick+=async (_,_)=>await RefreshHardware();
        Shown+=async (_,_)=>{ SystemEvents.PowerModeChanged+=OnPowerModeChanged; timer.Start(); await RefreshHardware(); };
        FormClosing+=ClosingForm;
        UpdateButtons();
    }

    private Zone[] Zones => [cpu,gpu,enclosure];
    private static Label Small()=>new() {AutoSize=true,ForeColor=Muted,MaximumSize=new Size(440,0)};
    private static Label MetricValue()=>new() {AutoSize=true,ForeColor=Ink,Text="—",Font=new Font("Segoe UI",21,FontStyle.Bold)};
    private static Button ButtonFor(string text,bool hot=false)
    {
        var b=new Button { Text=text,AutoSize=true,FlatStyle=FlatStyle.Flat,BackColor=hot?Color.FromArgb(175,63,38):Color.FromArgb(51,65,82),ForeColor=Ink,MinimumSize=new Size(75,30) };
        b.FlatAppearance.BorderSize=0; return b;
    }
    private static TableLayoutPanel Metric(string name,Label value,Label usage)
    {
        var p=new TableLayoutPanel { Dock=DockStyle.Fill,ColumnCount=2,RowCount=2,BackColor=Surface,Padding=new Padding(12),Margin=new Padding(0,0,7,0) };
        p.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,55));p.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,45));
        p.RowStyles.Add(new RowStyle(SizeType.AutoSize));p.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        p.Controls.Add(new Label {Text=name,AutoSize=true,ForeColor=Muted},0,0);
        p.Controls.Add(new Label {Text="Utilizare",AutoSize=true,ForeColor=Muted},1,0);
        usage.Font=new Font("Segoe UI",20,FontStyle.Bold);usage.Text="— %";usage.ForeColor=Ink;
        p.Controls.Add(value,0,1);p.Controls.Add(usage,1,1);return p;
    }
    private static DataGridView Grid()
    {
        var g=new DataGridView { Dock=DockStyle.Fill,BackgroundColor=Surface,BorderStyle=BorderStyle.None,ReadOnly=true,
            RowHeadersVisible=false,AllowUserToAddRows=false,AllowUserToDeleteRows=false,AllowUserToResizeRows=false,
            MultiSelect=false,SelectionMode=DataGridViewSelectionMode.FullRowSelect,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,
            CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal,GridColor=Color.FromArgb(53,65,79),EnableHeadersVisualStyles=false };
        g.RowTemplate.Height=25;g.ColumnHeadersHeight=26;
        g.ColumnHeadersDefaultCellStyle.BackColor=Color.FromArgb(42,54,69);g.ColumnHeadersDefaultCellStyle.ForeColor=Muted;
        g.DefaultCellStyle.BackColor=Surface;g.DefaultCellStyle.ForeColor=Ink;
        g.DefaultCellStyle.SelectionBackColor=Color.FromArgb(52,70,88);g.DefaultCellStyle.SelectionForeColor=Ink;
        g.Columns.Add("Sensor","Senzor");g.Columns.Add("Temp","Temperatură");
        g.Columns[0].FillWeight=74;g.Columns[1].FillWeight=26;g.Columns[1].DefaultCellStyle.Alignment=DataGridViewContentAlignment.MiddleRight;
        foreach(DataGridViewColumn c in g.Columns)c.SortMode=DataGridViewColumnSortMode.NotSortable;
        return g;
    }
    private static string Number(float? value,string unit)=>value is {} v && float.IsFinite(v)?v.ToString("0.#",CultureInfo.CurrentCulture)+" "+unit:"—";
    private static Color TemperatureColor(float? v)=>v is >=80?Hot:v is >=70?Warm:v.HasValue?Cool:Muted;
    private static float? Max(IEnumerable<SensorRow> rows)
    {
        var values=rows.Where(x=>x.Value.HasValue && float.IsFinite(x.Value.Value)).Select(x=>x.Value!.Value).ToArray();
        return values.Length==0?null:values.Max();
    }
    private static void Fill(DataGridView grid,IEnumerable<SensorRow> source,bool drives=false)
    {
        var rows=source.ToArray();
        bool same=grid.Rows.Count==rows.Length && rows.Select((x,i)=>Equals(grid.Rows[i].Tag,x.Id)).All(x=>x);
        grid.SuspendLayout();
        try
        {
            if(!same)grid.Rows.Clear();
            for(int i=0;i<rows.Length;i++)
            {
                var x=rows[i];
                string name=drives?x.Device+" • "+x.Name:x.Name;
                if(!same){int n=grid.Rows.Add(name,Number(x.Value,"°C"));grid.Rows[n].Tag=x.Id;}
                else {grid.Rows[i].Cells[0].Value=name;grid.Rows[i].Cells[1].Value=Number(x.Value,"°C");}
                grid.Rows[i].Cells[1].Style.ForeColor=TemperatureColor(x.Value);
            }
        }
        finally{grid.ResumeLayout();}
    }
    private void RenderSnapshot()
    {
        if(snapshot is null)return;
        var rows=snapshot.Rows;
        var temperatures=rows.Where(x=>x.Kind=="Temperature"&&BoostPolicy.IsActualTemperature(x.Name)).ToArray();
        var c=temperatures.Where(DashboardMapping.IsCpu).ToArray();
        var g=temperatures.Where(DashboardMapping.IsGpu).ToArray();
        var b=temperatures.Where(DashboardMapping.IsBoard).ToArray();
        Fill(cpu.Temperatures,c);
        Fill(gpu.Temperatures,g);
        Fill(enclosure.Temperatures,b);
        Fill(disk,temperatures.Where(x=>!DashboardMapping.IsCpu(x)&&!DashboardMapping.IsGpu(x)&&!DashboardMapping.IsBoard(x)&&
            (x.Id.StartsWith("/hdd/",StringComparison.OrdinalIgnoreCase)||x.Id.StartsWith("/ssd/",StringComparison.OrdinalIgnoreCase)||x.Id.StartsWith("/nvme/",StringComparison.OrdinalIgnoreCase)||x.Id.StartsWith("/storage/",StringComparison.OrdinalIgnoreCase))),true);
        cpuSummary.Text=Number(snapshot.CpuMax,"°C");cpuSummary.ForeColor=TemperatureColor(snapshot.CpuMax);
        var gMax=Max(g);gpuSummary.Text=Number(gMax,"°C");gpuSummary.ForeColor=TemperatureColor(gMax);
        cpuLoad.Text=Number(Max(rows.Where(x=>x.Kind=="Load"&&DashboardMapping.IsCpu(x)&&x.Name=="CPU Total")),"%");
        gpuLoad.Text=Number(Max(rows.Where(x=>x.Kind=="Load"&&DashboardMapping.IsGpu(x)&&x.Name=="GPU Core")),"%");
        foreach(var z in Zones)
        {
            z.Pair=DashboardMapping.Match(rows,z.Role);
            var fan = DashboardMapping.FindFan(rows,z.Role);
            z.Rpm.Text=Number(fan?.Value,"RPM");
            z.Rpm.ForeColor=fan?.Value is >0?Cool:Muted;
            z.State.Text=z.Pair is null?"Canal nedetectat / doar citire":
                z.Pair.Control.BoostActive?"BOOST "+z.Pair.Control.RequestedDuty+"% • PWM real "+Number(z.Pair.Control.Value,"%"):
                "Auto / BIOS • PWM real "+Number(z.Pair.Control.Value,"%");
            if(snapshot.SmartEnabled && z.Role!="GPU")
                z.State.Text=snapshot.SmartDuty==0?"SMART • BIOS":
                    "SMART • minim "+snapshot.SmartDuty+"% • PWM real "+Number(z.Pair?.Control.Value,"%");
            if(z.Pair is not null && !confirmation.IsConfirmed(z.Fingerprint)) z.State.Text+=" • confirmare inițială";
            if(snapshot.RestoreFault)z.State.Text+=" • verifică Auto";
        }
        status.Text=snapshot.Message+" | "+snapshot.SmartStatus;
        status.ForeColor=snapshot.RestoreFault?Hot:Muted;
        UpdateButtons();
    }
    private void UpdateButtons()
    {
        bool smartOn=snapshot?.SmartEnabled==true;
        smart.Text=smartOn?"SMART COOLING ON":"SMART COOLING OFF";
        smart.BackColor=smartOn?Color.FromArgb(29,108,83):Color.FromArgb(51,65,82);
        smart.Enabled=!busy&&!closing&&elevated&&(smartOn||
            (snapshot is {RestoreFault:false}&&
             cpu.Pair?.Control is {CanBoost:true,BoostActive:false}&&
             enclosure.Pair?.Control is {CanBoost:true,BoostActive:false}&&
             confirmation.IsConfirmed(cpu.Fingerprint)&&confirmation.IsConfirmed(enclosure.Fingerprint)));
        bool needsConfirmation=Zones.Any(z=>z.Fingerprint is not null && !confirmation.IsConfirmed(z.Fingerprint));
        // Reserve the same footer slot; do not relayout the window when a
        // channel is missing or appears in a later poll.
        confirm.Text=needsConfirmation?"Confirmă ventilatoarele":"Mapare confirmată";
        confirm.Enabled=!busy&&!closing&&elevated&&needsConfirmation&&snapshot is {ActiveCount:0,RestoreFault:false};
        foreach(var z in Zones)
        {
            var row=z.Pair?.Control;
            bool automaticZone=smartOn&&z.Role!="GPU";
            z.Start.Enabled=!automaticZone&&!busy&&!closing&&elevated&&confirmation.IsConfirmed(z.Fingerprint)&&snapshot?.RestoreFault==false&&
                row is {CanBoost:true,BoostActive:false}&&row.Value.HasValue&&z.Requested>row.Value.Value;
            z.Stop.Enabled=!automaticZone&&!busy&&!closing&&row?.BoostActive==true;
            // Keep the selector usable during ordinary sensor polling.
            // No items are removed/recreated. Disable only for an actual
            // operation or an active boost, not for a transient telemetry gap.
            z.Duty.Enabled=!automaticZone&&!busy&&!closing&&row?.BoostActive!=true;
        }
        auto.Enabled=!busy&&!closing&&snapshot is not null;
        export.Enabled=!busy&&!closing&&snapshot is not null;
        if(!elevated)status.Text="Pornește ca Administrator pentru control. "+(snapshot?.Message??"");
    }
    private void ConfirmMapping()
    {
        if(busy||closing||!elevated||snapshot is not {ActiveCount:0,RestoreFault:false})return;
        var candidates=Zones.Where(z=>z.Fingerprint is not null&&!confirmation.IsConfirmed(z.Fingerprint))
            .Select(z=>(Zone:z,Key:z.Fingerprint!)).ToArray();
        if(candidates.Length==0)return;
        var names=candidates.Select(x=>x.Zone.Role switch
        {
            "CPU"=>"CPU: Fan #1",
            "CASE"=>"Evacuare: Fan #2",
            _=>"GPU: ventilator NVIDIA"
        });
        var result=MessageBox.Show(this,"Confirmă o singură dată ventilatoarele detectate:\n"+string.Join("\n",names)+
            "\n\nNu sunt pompe. Nu rulează altă aplicație de control. Confirmarea este salvată local pentru fiecare pereche.",
            "Confirmare locală",MessageBoxButtons.YesNo,MessageBoxIcon.Information);
        if(result!=DialogResult.Yes||busy||closing||snapshot is not {ActiveCount:0,RestoreFault:false}||
            candidates.Any(x=>x.Zone.Fingerprint!=x.Key))return;
        try{confirmation.Confirm(candidates.Select(x=>x.Key));RenderSnapshot();}
        catch(Exception ex){MessageBox.Show(this,ex.Message,"Confirmare nesalvată");}
    }
    private void OnPowerModeChanged(object? sender,PowerModeChangedEventArgs e)
    {
        if(e.Mode!=PowerModes.Suspend&&e.Mode!=PowerModes.Resume)return;
        try
        {
            if(!IsDisposed&&IsHandleCreated)BeginInvoke(new Action(async()=>{restorePending=true;if(!busy&&!closing)await RestoreAuto();}));
        }
        catch(InvalidOperationException){}
    }
    private async Task ToggleSmart()
    {
        if (!smart.Enabled || busy || closing) return;
        if (snapshot?.SmartEnabled == true)
        {
            await Run(hardware.DisableSmart);
            return;
        }
        string? cpuKey=cpu.Fingerprint, caseKey=enclosure.Fingerprint;
        if (cpuKey is null || caseKey is null || !confirmation.IsConfirmed(cpuKey) || !confirmation.IsConfirmed(caseKey))
            return;
        await Run(()=>hardware.EnableSmart(cpuKey,caseKey));
    }

    private async Task ApplyBoost(Zone z)
    {
        if(!z.Start.Enabled||!confirmation.IsConfirmed(z.Fingerprint)||z.Pair is null)return;
        string id=z.Pair.Control.Id;string key=z.Fingerprint!;string role=z.Role;
        int duty=z.Requested;int minutes=(int)duration.Value;
        await Run(()=>
        {
            // Revalidate the exact paired hardware against a fresh snapshot
            // inside the serialized command, not the previously drawn row.
            var fresh=hardware.Poll();
            var pair=DashboardMapping.Match(fresh.Rows,role);
            if(pair?.Control.Id!=id || DashboardMapping.PairFingerprint(pair)!=key)
                throw new InvalidOperationException("Identitatea ventilatorului s-a schimbat; confirmă din nou.");
            return hardware.Boost(id,minutes,duty);
        });
    }
    private async Task StopBoost(Zone z)
    {
        if(!z.Stop.Enabled||z.Pair is null)return;
        string id=z.Pair.Control.Id;await Run(()=>hardware.Stop(id));
    }

    private async Task Run(Func<Snapshot> work)
    {
        if (busy || closing) return;
        busy = true; UpdateButtons();
        try
        {
            // Commands clicked during an in-flight poll wait for it, rather
            // than being dropped or racing hardware reads.
            await pendingPoll;
            snapshot = await Task.Run(work);
            RenderSnapshot();
        }
        catch (Exception ex)
        {
            status.Text = ex.Message;
            try { snapshot = await Task.Run(hardware.Poll); RenderSnapshot(); }
            catch { }
            MessageBox.Show(this, ex.Message, "Operație nereușită", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            busy = false; UpdateButtons();
            if (restorePending && !closing) await RestoreAuto();
        }
    }

    private async Task RefreshHardware()
    {
        if (busy || closing || !pendingPoll.IsCompleted) return;
        pendingPoll = PollReadings();
        await pendingPoll;
        if (restorePending && !busy && !closing) await RestoreAuto();
    }

    private async Task PollReadings()
    {
        // HardwareSession.Poll also handles expiration and thermal fallback,
        // so continue polling even while a selector is open.
        // Do not touch the command-busy flag or disable controls here.
        try
        {
            snapshot = await Task.Run(hardware.Poll);
            if (!closing) RenderSnapshot();
        }
        catch (Exception ex)
        {
            status.Text = "Citire hardware eșuată: " + ex.Message;
            status.ForeColor = Hot;
        }
    }

    private async Task RestoreAuto()
    {
        if (busy || closing) return;
        restorePending = false;
        await Run(() => { hardware.RestoreAll(); return hardware.Poll(); });
    }

    private async Task ExportCsv()
    {
        if (snapshot is null || busy || closing) return;
        using var dialog = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = "SpeedFanControl-sensors.csv" };
        if (dialog.ShowDialog(this) != DialogResult.OK || busy || closing || snapshot is null) return;
        busy = true;
        UpdateButtons();
        static string Escape(string value)
        {
            if (value.Length > 0 && "=+-@\t\r".Contains(value[0])) value = "'" + value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
        try
        {
            await pendingPoll;
            var captured = snapshot!;
            var lines = new List<string> { "Timestamp,Device,Sensor,Type,Value,Min,Max,Unit,BoostRequested,RequestedDutyPercent" };
            string time = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture);
            // Optional narrow Fintek diagnostic via LHM's documented report API.
            // No raw hardware report is retained or uploaded.
            var diagnostics = await Task.Run(hardware.CollectFintekDiagnostics);
            foreach (var row in captured.Rows.Concat(diagnostics))
                lines.Add(string.Join(",", new[] { time, row.Device, row.Name, row.Kind,
                    row.Value?.ToString(CultureInfo.InvariantCulture) ?? "",
                    row.Min?.ToString(CultureInfo.InvariantCulture) ?? "",
                    row.Max?.ToString(CultureInfo.InvariantCulture) ?? "", row.Unit, row.BoostActive.ToString(), row.RequestedDuty?.ToString(CultureInfo.InvariantCulture) ?? "" }.Select(Escape)));
            File.WriteAllLines(dialog.FileName, lines, new UTF8Encoding(true));
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Export CSV"); }
        finally
        {
            busy = false; UpdateButtons();
            if (restorePending && !closing) await RestoreAuto();
        }
    }

    private async void ClosingForm(object? sender, FormClosingEventArgs e)
    {
        if (allowClose) return;
        e.Cancel = true;
        if (closing) return;
        if (busy) { status.Text = "Se citește hardware-ul. Încearcă din nou închiderea după terminare."; return; }
        closing = true; timer.Stop(); UpdateButtons();
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        try { await pendingPoll; await Task.Run(hardware.Close); }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message + "\nVerifică turațiile și BIOS. Nu presupune că Auto a revenit.",
                "Atenție la ventilatoare", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        allowClose = true;
        Close();
    }
}
