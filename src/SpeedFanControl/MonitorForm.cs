using System.Globalization;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace SpeedFanControl;

internal sealed class MonitorForm : Form
{
    private readonly HardwareSession hardware = new();
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 3000 };
    private static readonly Color Canvas = Color.FromArgb(21, 28, 38);
    private static readonly Color Surface = Color.FromArgb(32, 42, 55);
    private static readonly Color Ink = Color.FromArgb(235, 241, 249);
    private static readonly Color Muted = Color.FromArgb(167, 182, 198);
    private static readonly Color Cool = Color.FromArgb(100, 220, 178);
    private static readonly Color Warm = Color.FromArgb(255, 190, 94);
    private static readonly Color Hot = Color.FromArgb(255, 120, 115);
    private readonly DataGridView temperatures = new();
    private readonly DataGridView fans = new();
    private readonly ComboBox channels = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 335 };
    private readonly Label summary = new() { AutoSize = true, Font = new Font("Segoe UI", 23, FontStyle.Bold) };
    private readonly Label gpuSummary = new() { AutoSize = true, Font = new Font("Segoe UI", 23, FontStyle.Bold) };
    private readonly Label fanSummary = new() { AutoSize = true, Font = new Font("Segoe UI", 23, FontStyle.Bold) };
    private readonly Label controlInfo = new() { AutoSize = true, ForeColor = Muted, MaximumSize = new Size(900, 0) };
    private readonly Label status = new() { AutoSize = true, ForeColor = Muted, MaximumSize = new Size(1000, 0) };
    private sealed record Choice(SensorRow Row, string Caption)
    {
        public override string ToString() => Caption;
    }
    private readonly CheckBox consent = new() { Text = "Am identificat canalul fizic și am închis celelalte aplicații de control", AutoSize = true };
    private readonly NumericUpDown duration = new() { Minimum = 1, Maximum = 30, Value = 10, Width = 60 };
    private readonly Button boost = new() { Text = "BOOST 100%", AutoSize = true, BackColor = Color.FromArgb(190, 62, 35), ForeColor = Color.White };
    private readonly Button boostAll = new() { Text = "BOOST ALL", AutoSize = true };
    private readonly Button auto = new() { Text = "AUTO / BIOS (toate)", AutoSize = true };
    private readonly CheckBox fanAliases = new() { Text = "Fan #1 = CPU, Fan #2 = evacuare (confirmat)", AutoSize = true };
    private readonly Button export = new() { Text = "Export CSV", AutoSize = true };
    private readonly bool elevated;
    private Snapshot? snapshot;
    private bool busy, closing, allowClose, render, restorePending;

    internal MonitorForm()
    {
        Text = "SpeedFanControl | Răcire PC";
        Width = 1080; Height = 750; MinimumSize = new Size(830, 620);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 10);
        BackColor = Canvas; ForeColor = Ink;
        using var identity = WindowsIdentity.GetCurrent();
        elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(16) };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 96));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(new Label { Text = "SpeedFanControl   |   Răcire PC", AutoSize = true,
            Font = new Font("Segoe UI", 19, FontStyle.Bold), ForeColor = Ink }, 0, 0);

        var metrics = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = new Padding(0,0,0,10) };
        for (int i = 0; i < 3; i++) metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f/3));
        metrics.Controls.Add(Metric("CPU • temperatură maximă", summary), 0, 0);
        metrics.Controls.Add(Metric("GPU • temperatură maximă", gpuSummary), 1, 0);
        metrics.Controls.Add(Metric("Ventilatoare în rotație", fanSummary), 2, 0);
        layout.Controls.Add(metrics, 0, 1);

        ConfigureGrid(temperatures, "Temperatură");
        ConfigureGrid(fans, "Turație");
        var readings = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0,0,0,10) };
        readings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 57));
        readings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 43));
        readings.Controls.Add(Section("Temperaturi", temperatures), 0, 0);
        readings.Controls.Add(Section("Ventilatoare", fans), 1, 0);
        layout.Controls.Add(readings, 0, 2);

        var cooling = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
            AutoSize = true, BackColor = Surface, Padding = new Padding(10), Margin = new Padding(0,0,0,6) };
        for (int i = 0; i < 3; i++) cooling.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var toolbar = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true };
        channels.BackColor = Surface; channels.ForeColor = Ink;
        duration.BackColor = Surface; duration.ForeColor = Ink;
        foreach (var b in new[] { boost, boostAll, auto, export })
        {
            b.FlatStyle = FlatStyle.Flat; b.FlatAppearance.BorderSize = 0;
            b.MinimumSize = new Size(100, 34);
            if (b != boost) { b.BackColor = Color.FromArgb(51,65,82); b.ForeColor = Ink; }
        }
        auto.Text = "AUTO / BIOS";
        toolbar.Controls.AddRange([channels, new Label { Text = "Minute:", AutoSize = true, Padding = new Padding(0,6,0,0) }, duration, boost, boostAll, auto]);
        cooling.Controls.Add(toolbar, 0, 0);
        var confirmations = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true };
        confirmations.Controls.AddRange([consent, fanAliases]);
        cooling.Controls.Add(confirmations, 0, 1);
        cooling.Controls.Add(controlInfo, 0, 2);
        layout.Controls.Add(cooling, 0, 3);

        var footer = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true };
        footer.Controls.Add(export); footer.Controls.Add(status);
        layout.Controls.Add(footer, 0, 4);
        Controls.Add(layout);

        channels.SelectedIndexChanged += (_, _) => { if (!render) { consent.Checked = false; UpdateButtons(); } };
        consent.CheckedChanged += (_, _) => UpdateButtons();
        timer.Tick += async (_, _) => await RefreshHardware();
        boost.Click += async (_, _) => await ApplyBoost();
        boostAll.Click += async (_, _) => await ApplyBoostAll();
        fanAliases.CheckedChanged += (_, _) => RenderSnapshot();
        auto.Click += async (_, _) => await RestoreAuto();
        export.Click += async (_, _) => await ExportCsv();
        Shown += async (_, _) =>
        {
            var answer = MessageBox.Show(
                "Monitorizarea folosește acces hardware LibreHardwareMonitor. Închide alte utilitare de ventilatoare înainte de deschidere. Unele controllere necesită driverul oficial și drepturi Administrator. Nu se instalează automat niciun driver. Continui?",
                "Acces hardware local", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
            if (answer != DialogResult.Yes) { allowClose = true; Close(); return; }
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            timer.Start();
            await RefreshHardware();
        };
        FormClosing += ClosingForm;
        UpdateButtons();
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Suspend && e.Mode != PowerModes.Resume) return;
        try
        {
            if (!IsDisposed && IsHandleCreated)
                BeginInvoke(new Action(async () =>
                {
                    restorePending = true;
                    if (!busy && !closing) await RestoreAuto();
                }));
        }
        catch (InvalidOperationException) { }
    }

    private SensorRow? Selected => (channels.SelectedItem as Choice)?.Row;

    private static TableLayoutPanel Metric(string name, Label value)
    {
        var card = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2,
            BackColor = Surface, Padding = new Padding(13,8,8,5), Margin = new Padding(0,0,10,0) };
        card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        card.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        card.Controls.Add(new Label { Text = name, AutoSize = true, ForeColor = Muted },0,0);
        value.ForeColor = Ink; value.Text = "—";
        card.Controls.Add(value,0,1);
        return card;
    }

    private static void ConfigureGrid(DataGridView grid, string header)
    {
        grid.Dock = DockStyle.Fill; grid.BackgroundColor = Surface; grid.BorderStyle = BorderStyle.None;
        grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        grid.GridColor = Color.FromArgb(53,65,79);
        grid.ReadOnly = true; grid.AllowUserToAddRows = false; grid.AllowUserToDeleteRows = false;
        grid.AllowUserToResizeRows = false; grid.MultiSelect = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.RowHeadersVisible = false; grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.RowTemplate.Height = 30; grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersHeight = 32;
        grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(42,54,69);
        grid.ColumnHeadersDefaultCellStyle.ForeColor = Muted;
        grid.DefaultCellStyle.BackColor = Surface; grid.DefaultCellStyle.ForeColor = Ink;
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(52,70,88);
        grid.DefaultCellStyle.SelectionForeColor = Ink;
        grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(35,46,60);
        grid.Columns.Add("Sensor","Senzor"); grid.Columns.Add("Value",header);
        grid.Columns[0].FillWeight = 74; grid.Columns[1].FillWeight = 26;
        grid.Columns[1].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        foreach (DataGridViewColumn column in grid.Columns) column.SortMode = DataGridViewColumnSortMode.NotSortable;
    }

    private static TableLayoutPanel Section(string title, DataGridView grid)
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2,
            BackColor = Surface, Padding = new Padding(10), Margin = new Padding(0,0,10,0) };
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute,35));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        panel.Controls.Add(new Label { Text = title, AutoSize = true, ForeColor = Ink, Font = new Font("Segoe UI",14,FontStyle.Bold) },0,0);
        panel.Controls.Add(grid,0,1);
        return panel;
    }

    private static string GroupName(SensorRow row)
    {
        string id = row.Id.ToLowerInvariant();
        if (id.StartsWith("/intelcpu/") || id.StartsWith("/amdcpu/") || id.StartsWith("/cpu/")) return "CPU";
        if (id.StartsWith("/gpu") || row.Device.Contains("GeForce",StringComparison.OrdinalIgnoreCase)) return "GPU";
        if (id.StartsWith("/lpc/") || id.StartsWith("/motherboard/")) return "Placă de bază";
        return row.Device;
    }

    private string DisplayName(SensorRow row)
    {
        if (row.Kind is "Fan" or "Control")
        {
            if (fanAliases.Checked && row.Device.Contains("Fintek F71858", StringComparison.OrdinalIgnoreCase))
            {
                if (row.Name is "Fan #1" or "Fan #1 PWM") return "Cooler procesor • " + row.Name;
                if (row.Name is "Fan #2" or "Fan #2 PWM") return "Evacuare carcasă • " + row.Name;
            }
            if (GroupName(row) == "GPU") return "Cooler placă video • " + row.Name;
        }
        return GroupName(row) + " • " + row.Name;
    }

    private static Color TemperatureColor(float? v) => v is >= 80 ? Hot : v is >= 70 ? Warm : v.HasValue ? Cool : Muted;

    private void FillReadings(DataGridView grid, IEnumerable<SensorRow> source, bool temperature)
    {
        var rows = source.ToArray();
        // Update in place when the discovered sensor set is unchanged, so the
        // scroll position does not jump every three seconds.
        bool same = grid.Rows.Count == rows.Length &&
            rows.Select((row, i) => Equals(grid.Rows[i].Tag, row.Id)).All(x => x);
        grid.SuspendLayout();
        try
        {
            if (!same) grid.Rows.Clear();
            for (int i = 0; i < rows.Length; i++)
            {
                var row = rows[i];
                string value = Number(row.Value, row.Unit);
                if (!temperature && row.Value == 0) value = "0 RPM";
                if (!same) { int n = grid.Rows.Add(DisplayName(row), value); grid.Rows[n].Tag = row.Id; }
                else { grid.Rows[i].Cells[0].Value = DisplayName(row); grid.Rows[i].Cells[1].Value = value; }
                grid.Rows[i].Cells[1].Style.ForeColor = temperature ? TemperatureColor(row.Value) :
                    row.Value is > 0 ? Cool : Muted;
            }
        }
        finally { grid.ResumeLayout(); }
    }

    private void UpdateButtons()
    {
        boost.Enabled = !busy && !closing && elevated && consent.Checked &&
            Selected is { CanBoost: true, BoostActive: false } && snapshot?.RestoreFault == false;
        boostAll.Enabled = !busy && !closing && elevated && consent.Checked &&
            snapshot is { ActiveCount: 0, RestoreFault: false } &&
            snapshot.Rows.Count(x => x.CanBoost && !x.BoostActive) >= 2;
        auto.Enabled = !busy && !closing && snapshot is not null;
        fanAliases.Enabled = !busy && !closing;
        export.Enabled = !busy && snapshot is not null;
        channels.Enabled = !busy && !closing && channels.Items.Count > 0;
        controlInfo.Text = !elevated ? "Pornește ca Administrator pentru control." :
            Selected is null ? "Niciun canal PWM compatibil detectat. RPM rămâne disponibil pentru citire." :
            Selected.BoostActive ? "Boost solicitat. Verifică RPM real; Auto revine la controlul implicit." :
            Selected.CanBoost ? "Selectează doar un ventilator identificat fizic. Boost temporar la 100%." :
            "Canal numai pentru citire; boost indisponibil.";
    }

    private static string Number(float? value, string unit) =>
        value is { } v && float.IsFinite(v) ? v.ToString("0.##", CultureInfo.CurrentCulture) + " " + unit : "—";

    private void RenderSnapshot()
    {
        if (snapshot is null) return;
        string? selectedId = Selected?.Id;
        render = true;
        try
        {
            var temps = snapshot.Rows.Where(x => x.Kind == "Temperature" && BoostPolicy.IsActualTemperature(x.Name)).ToArray();
            var fanRows = snapshot.Rows.Where(x => x.Kind == "Fan").ToArray();
            var gpuValues = temps.Where(x => GroupName(x) == "GPU" && x.Value.HasValue && float.IsFinite(x.Value.Value))
                .Select(x => x.Value!.Value).ToArray();
            float? gpuMax = gpuValues.Length == 0 ? null : gpuValues.Max();
            summary.Text = Number(snapshot.CpuMax, "°C"); summary.ForeColor = TemperatureColor(snapshot.CpuMax);
            gpuSummary.Text = Number(gpuMax, "°C"); gpuSummary.ForeColor = TemperatureColor(gpuMax);
            fanSummary.Text = fanRows.Count(x => x.Value is > 0).ToString(CultureInfo.CurrentCulture);
            fanSummary.ForeColor = Cool;
            status.Text = snapshot.Message;
            status.ForeColor = snapshot.RestoreFault ? Hot : Muted;
            FillReadings(temperatures, temps.OrderBy(x => GroupName(x) == "CPU" ? 0 : GroupName(x) == "GPU" ? 1 : 2), true);
            FillReadings(fans, fanRows.OrderBy(x => GroupName(x) == "GPU" ? 1 : 0), false);
            var choices = snapshot.Rows.Where(x => x.Kind == "Control" && (x.CanBoost || x.BoostActive))
                .Select(x => new Choice(x, DisplayName(x) + (x.BoostActive ? " • BOOST" : ""))).ToArray();
            channels.BeginUpdate();
            try
            {
                channels.Items.Clear();
                channels.Items.AddRange(choices);
                int index = Array.FindIndex(choices, x => x.Row.Id == selectedId);
                channels.SelectedIndex = index >= 0 ? index : choices.Length > 0 ? 0 : -1;
            }
            finally { channels.EndUpdate(); }
            if (Selected?.Id != selectedId || Selected is not { CanBoost: true, BoostActive: false }) consent.Checked = false;
        }
        finally { render = false; UpdateButtons(); }
    }

    private async Task Run(Func<Snapshot> work)
    {
        if (busy || closing) return;
        busy = true; UpdateButtons();
        try { snapshot = await Task.Run(work); RenderSnapshot(); }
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

    private async Task RefreshHardware() => await Run(hardware.Poll);

    private async Task ApplyBoost()
    {
        if (busy || closing || !elevated || !consent.Checked || Selected is not { CanBoost: true, BoostActive: false } row) return;
        string id = row.Id;
        int minutes = (int)duration.Value;
        var answer = MessageBox.Show(this,
            $"Canal: {row.Device} / {row.Name}\n\nSolicită 100% pentru {duration.Value} minute. Confirmă că acesta este un ventilator normal (nu pompă sau canal necunoscut). Verifică fizic turația. Controlul hardware nu este garantat. Nu închide forțat aplicația. Continui?",
            "Confirmare boost", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (answer != DialogResult.Yes || busy || closing || Selected?.Id != id || !consent.Checked) return;
        consent.Checked = false;
        await Run(() => hardware.Boost(id, minutes));
    }

    private async Task ApplyBoostAll()
    {
        if (busy || closing || !elevated || !consent.Checked ||
            snapshot is not { ActiveCount: 0, RestoreFault: false }) return;
        var eligible = snapshot.Rows.Where(x => x.CanBoost && !x.BoostActive).ToArray();
        if (eligible.Length < 2) return;
        int minutes = (int)duration.Value;
        var answer = MessageBox.Show(this,
            "Boost 100% pe toate canalele compatibile listate, timp de " + minutes + " minute:\n\n" +
            string.Join("\n", eligible.Select(DisplayName)) +
            "\n\nTestează mai întâi individual fiecare ventilator și confirmă că niciunul nu este o pompă sau un canal necunoscut. Verifică RPM real. Continui?",
            "Confirmare BOOST ALL", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (answer != DialogResult.Yes || busy || closing || !consent.Checked) return;
        consent.Checked = false;
        await Run(() => hardware.BoostAll(eligible.Select(x => x.Id).ToArray(), minutes));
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
        var captured = snapshot;
        busy = true;
        UpdateButtons();
        static string Escape(string value)
        {
            if (value.Length > 0 && "=+-@\t\r".Contains(value[0])) value = "'" + value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
        try
        {
            var lines = new List<string> { "Timestamp,Device,Sensor,Type,Value,Min,Max,Unit,BoostRequested" };
            string time = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture);
            // Optional narrow Fintek diagnostic via LHM's documented report API.
            // No raw hardware report is retained or uploaded.
            var diagnostics = await Task.Run(hardware.CollectFintekDiagnostics);
            foreach (var row in captured.Rows.Concat(diagnostics))
                lines.Add(string.Join(",", new[] { time, row.Device, row.Name, row.Kind,
                    row.Value?.ToString(CultureInfo.InvariantCulture) ?? "",
                    row.Min?.ToString(CultureInfo.InvariantCulture) ?? "",
                    row.Max?.ToString(CultureInfo.InvariantCulture) ?? "", row.Unit, row.BoostActive.ToString() }.Select(Escape)));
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
        try { await Task.Run(hardware.Close); }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message + "\nVerifică turațiile și BIOS. Nu presupune că Auto a revenit.",
                "Atenție la ventilatoare", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        allowClose = true;
        Close();
    }
}
