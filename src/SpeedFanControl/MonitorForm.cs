using System.Globalization;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace SpeedFanControl;

internal sealed class MonitorForm : Form
{
    private readonly HardwareSession hardware = new();
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 3000 };
    private readonly DataGridView grid = new();
    private readonly Label summary = new() { AutoSize = true, Font = new Font("Segoe UI", 18, FontStyle.Bold) };
    private readonly Label status = new() { AutoSize = true, MaximumSize = new Size(1080, 0) };
    private readonly CheckBox all = new() { Text = "Toți senzorii", AutoSize = true };
    private readonly CheckBox consent = new() { Text = "Am identificat canalul fizic și am închis celelalte aplicații de control", AutoSize = true };
    private readonly NumericUpDown duration = new() { Minimum = 1, Maximum = 30, Value = 10, Width = 60 };
    private readonly Button boost = new() { Text = "BOOST 100%", AutoSize = true, BackColor = Color.FromArgb(190, 62, 35), ForeColor = Color.White };
    private readonly Button auto = new() { Text = "AUTO / BIOS (toate)", AutoSize = true };
    private readonly Button export = new() { Text = "Export CSV", AutoSize = true };
    private readonly bool elevated;
    private Snapshot? snapshot;
    private bool busy, closing, allowClose, render, restorePending;

    internal MonitorForm()
    {
        Text = "SpeedFanControl • Monitorizare & Boost";
        Width = 1180; Height = 750; MinimumSize = new Size(840, 530);
        Font = new Font("Segoe UI", 10);
        using var identity = WindowsIdentity.GetCurrent();
        elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(12) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        summary.Text = "CPU: —";
        layout.Controls.Add(summary, 0, 0);
        var toolbar = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true };
        toolbar.Controls.AddRange([all, new Label { Text = "Durată (min):", AutoSize = true, Padding = new Padding(0,6,0,0) }, duration, boost, auto, export]);
        layout.Controls.Add(toolbar, 0, 1);
        layout.Controls.Add(consent, 0, 2);
        grid.Dock = DockStyle.Fill;
        grid.ReadOnly = true; grid.AllowUserToAddRows = false; grid.AllowUserToDeleteRows = false;
        grid.MultiSelect = false; grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.RowHeadersVisible = false; grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        foreach (string column in new[] { "Dispozitiv", "Senzor", "Tip", "Acum", "Min", "Max", "Control" })
            grid.Columns.Add(column, column);
        grid.Columns[0].FillWeight = 180; grid.Columns[1].FillWeight = 150;
        grid.Columns[3].FillWeight = 65; grid.Columns[4].FillWeight = 65; grid.Columns[5].FillWeight = 65;
        layout.Controls.Add(grid, 0, 3);
        layout.Controls.Add(status, 0, 4);
        Controls.Add(layout);

        all.CheckedChanged += (_, _) => RenderSnapshot();
        grid.SelectionChanged += (_, _) => { if (!render) { consent.Checked = false; UpdateButtons(); } };
        consent.CheckedChanged += (_, _) => UpdateButtons();
        timer.Tick += async (_, _) => await RefreshHardware();
        boost.Click += async (_, _) => await ApplyBoost();
        auto.Click += async (_, _) => await RestoreAuto();
        export.Click += (_, _) => ExportCsv();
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

    private SensorRow? Selected => grid.CurrentRow?.Tag as SensorRow;

    private void UpdateButtons()
    {
        boost.Enabled = !busy && !closing && elevated && consent.Checked &&
            Selected is { CanBoost: true, BoostActive: false } && snapshot?.RestoreFault == false;
        auto.Enabled = !busy && !closing && snapshot?.ActiveCount > 0;
        export.Enabled = !busy && snapshot is not null;
    }

    private static string Number(float? value, string unit) =>
        value is { } v && float.IsFinite(v) ? v.ToString("0.##", CultureInfo.CurrentCulture) + " " + unit : "—";

    private void RenderSnapshot()
    {
        if (snapshot is null) return;
        string? id = Selected?.Id;
        render = true;
        try
        {
            summary.Text = "CPU max: " + Number(snapshot.CpuMax, "°C") +
                $"     |     {snapshot.Rows.Count} senzori     |     Boost: {snapshot.ActiveCount}";
            summary.ForeColor = snapshot.CpuMax is >= 80 ? Color.Firebrick :
                snapshot.CpuMax is >= 70 ? Color.DarkOrange : Color.DarkGreen;
            status.Text = snapshot.Message + (elevated ? "" : " | Mod fără Administrator: controlul este blocat.");
            grid.SuspendLayout();
            grid.Rows.Clear();
            foreach (var row in snapshot.Rows.Where(x => all.Checked || x.Kind is "Temperature" or "Fan" or "Control" or "Load"))
            {
                int index = grid.Rows.Add(row.Device, row.Name, row.Kind, Number(row.Value, row.Unit),
                    Number(row.Min, row.Unit), Number(row.Max, row.Unit),
                    row.BoostActive ? "100% solicitat" : row.CanBoost ? "Posibil" : "Citire");
                grid.Rows[index].Tag = row;
                if (row.Kind == "Temperature" && row.Value is >= 80)
                    grid.Rows[index].DefaultCellStyle.ForeColor = Color.Firebrick;
                if (row.Id == id) grid.CurrentCell = grid.Rows[index].Cells[0];
            }
            if (Selected?.Id != id) consent.Checked = false;
        }
        finally { grid.ResumeLayout(); render = false; UpdateButtons(); }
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
        var answer = MessageBox.Show(this,
            $"Canal: {row.Device} / {row.Name}\n\nSolicită 100% pentru {duration.Value} minute. Confirmă că acesta este un ventilator normal (nu pompă sau canal necunoscut). Verifică fizic turația. Controlul hardware nu este garantat. Nu închide forțat aplicația. Continui?",
            "Confirmare boost", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (answer != DialogResult.Yes) return;
        string id = row.Id;
        int minutes = (int)duration.Value;
        consent.Checked = false;
        await Run(() => hardware.Boost(id, minutes));
    }

    private async Task RestoreAuto()
    {
        if (busy || closing) return;
        restorePending = false;
        await Run(() => { hardware.RestoreAll(); return hardware.Poll(); });
    }

    private void ExportCsv()
    {
        if (snapshot is null) return;
        using var dialog = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = "SpeedFanControl-sensors.csv" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        static string Escape(string value)
        {
            if (value.Length > 0 && "=+-@\t\r".Contains(value[0])) value = "'" + value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
        try
        {
            var lines = new List<string> { "Timestamp,Device,Sensor,Type,Value,Min,Max,Unit,BoostRequested" };
            string time = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture);
            foreach (var row in snapshot.Rows)
                lines.Add(string.Join(",", new[] { time, row.Device, row.Name, row.Kind,
                    row.Value?.ToString(CultureInfo.InvariantCulture) ?? "",
                    row.Min?.ToString(CultureInfo.InvariantCulture) ?? "",
                    row.Max?.ToString(CultureInfo.InvariantCulture) ?? "", row.Unit, row.BoostActive.ToString() }.Select(Escape)));
            File.WriteAllLines(dialog.FileName, lines, new UTF8Encoding(true));
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Export CSV"); }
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
