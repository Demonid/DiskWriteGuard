using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using DiskWriteGuard.Core;

namespace DiskWriteGuard.UI
{
    public class SettingsDialog : Form
    {
        private readonly Button[] _tabButtons;
        private readonly Panel[] _tabPages;
        private int _activeTabIndex;

        // Pestaña 1: Umbrales y Alertas
        private readonly NumericUpDown _numProcessThreshold;
        private readonly NumericUpDown _numSustainedSeconds;
        private readonly NumericUpDown _numWindowMb15Min;
        private readonly NumericUpDown _numDriveThreshold;
        private readonly NumericUpDown _numCooldown;
        private readonly NumericUpDown _numPollInterval;
        private readonly CheckBox _chkTrayNotifications;
        private readonly CheckBox _chkNotifyOnlyHighCrit;
        private readonly CheckBox _chkSoundAlert;
        private readonly CheckBox _chkAutoStart;
        private readonly CheckBox _chkStartMinimized;
        private readonly CheckBox _chkPersistentLogging;
        private readonly NumericUpDown _numSummaryInterval;
        private readonly int _originalRetentionDays;

        // Pestaña 2: Procesos silenciados y Rutas
        private readonly TextBox _txtIgnoredProcesses;
        private readonly TextBox _txtExtraPaths;

        public AppSettings ResultSettings { get; private set; }

        public SettingsDialog(AppSettings current) : this(current, 0)
        {
        }

        public SettingsDialog(AppSettings current, int initialTabIndex)
        {
            AppSettings src = current ?? new AppSettings();
            _originalRetentionDays = src.MaxLogRetentionDays > 0 ? src.MaxLogRetentionDays : 30;

            this.Text = "Umbrales y Configuración — DiskWriteGuard";
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.StartPosition = FormStartPosition.CenterParent;
            this.ClientSize = new Size(566, 610);
            this.BackColor = Theme.BgWindow;
            this.ForeColor = Theme.TextPrimary;
            this.Font = Theme.FontBody;
            this.ShowInTaskbar = false;

            Panel header = new Panel();
            header.Dock = DockStyle.Top;
            header.Height = 56;
            header.BackColor = Theme.BgHeader;
            Label lblTitle = new Label();
            lblTitle.Text = "Configuración de alertas, filtros y monitoreo";
            lblTitle.Font = Theme.FontSection;
            lblTitle.ForeColor = Theme.TextPrimary;
            lblTitle.SetBounds(18, 9, 520, 20);
            Label lblDesc = new Label();
            lblDesc.Text = "Ajusta umbrales sostenidos anti-spam, notificaciones, inicio con Windows y procesos silenciados.";
            lblDesc.Font = Theme.FontSmall;
            lblDesc.ForeColor = Theme.TextSecondary;
            lblDesc.SetBounds(18, 30, 530, 18);
            header.Controls.Add(lblTitle);
            header.Controls.Add(lblDesc);

            // Barra de pestañas oscura estilo Fluent
            Panel tabBar = new Panel();
            tabBar.Dock = DockStyle.Top;
            tabBar.Height = 36;
            tabBar.BackColor = Theme.BgHeader;
            tabBar.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Theme.BorderSubtle))
                {
                    e.Graphics.DrawLine(p, 0, tabBar.Height - 1, tabBar.Width, tabBar.Height - 1);
                }
            };

            string[] tabNames = new string[] { "Umbrales y Alertas", "Procesos silenciados y Rutas" };
            int[] tabWidths = new int[] { 180, 232 };
            _tabButtons = new Button[2];
            int tx = 14;
            for (int i = 0; i < 2; i++)
            {
                int idx = i;
                Button tb = new Button();
                tb.Text = tabNames[i];
                tb.FlatStyle = FlatStyle.Flat;
                tb.FlatAppearance.BorderSize = 0;
                tb.FlatAppearance.MouseOverBackColor = Theme.BgSurfaceAlt;
                tb.FlatAppearance.MouseDownBackColor = Theme.BgSurface;
                tb.UseVisualStyleBackColor = false;
                tb.Cursor = Cursors.Hand;
                tb.Font = Theme.FontBodyBold;
                tb.SetBounds(tx, 2, tabWidths[i], 33);
                tb.Click += delegate
                {
                    SwitchTab(idx);
                };
                tb.Paint += delegate(object s, PaintEventArgs e)
                {
                    if (_activeTabIndex == idx)
                    {
                        using (SolidBrush b = new SolidBrush(Theme.AccentCyan))
                        {
                            e.Graphics.FillRectangle(b, 8, tb.Height - 3, tb.Width - 16, 3);
                        }
                    }
                };
                _tabButtons[i] = tb;
                tabBar.Controls.Add(tb);
                tx += tabWidths[i] + 6;
            }

            // Contenedor de páginas
            Panel pagesHost = new Panel();
            pagesHost.Dock = DockStyle.Fill;
            pagesHost.BackColor = Theme.BgWindow;

            Panel pageThresholds = new Panel();
            pageThresholds.Dock = DockStyle.Fill;
            pageThresholds.BackColor = Theme.BgWindow;

            Panel pageFilters = new Panel();
            pageFilters.Dock = DockStyle.Fill;
            pageFilters.BackColor = Theme.BgWindow;

            _tabPages = new Panel[] { pageThresholds, pageFilters };
            pagesHost.Controls.Add(pageThresholds);
            pagesHost.Controls.Add(pageFilters);

            // === PESTAÑA 1: Umbrales y Alertas ===
            int y = 10;
            _numProcessThreshold = AddNumericRow(pageThresholds, "Umbral por proceso (MB/s):", "Dispara alerta si un proceso mantiene esta tasa sostenida.", 1m, 500m, 0.5m, 1, SafeDecimal(src.ProcessThresholdMbPerSec, 8.0m), ref y);
            _numSustainedSeconds = AddNumericRow(pageThresholds, "Duración sostenida (segundos):", "Tiempo continuo sobre el umbral antes de alertar (recomendado: 120 s).", 5m, 1800m, 5m, 0, SafeDecimal(src.SustainedSeconds, 120m), ref y);
            _numWindowMb15Min = AddNumericRow(pageThresholds, "Volumen sostenido 15 min (MB):", "Total acumulado activo en ventana móvil de 15 minutos.", 100m, 100000m, 50m, 0, SafeDecimal(src.WindowMbThreshold5Min, 1500.0m), ref y);
            _numDriveThreshold = AddNumericRow(pageThresholds, "Umbral disco C: sostenido (MB/s):", "Línea roja en gráfica y alerta si persiste durante la duración sostenida.", 5m, 1000m, 1m, 1, SafeDecimal(src.DriveThresholdMbPerSec, 50.0m), ref y);
            _numCooldown = AddNumericRow(pageThresholds, "Enfriamiento entre alertas (s):", "Pausa mínima antes de repetir alerta del mismo proceso (recom.: 600 s).", 30m, 3600m, 30m, 0, SafeDecimal(src.AlertCooldownSeconds, 600m), ref y);
            _numPollInterval = AddNumericRow(pageThresholds, "Intervalo de muestreo (ms):", "Frecuencia de lectura (recomendado: 1000 ms).", 250m, 10000m, 250m, 0, SafeDecimal(src.PollIntervalMs, 1000m), ref y);

            Panel divNotif = new Panel();
            divNotif.BackColor = Theme.BorderSubtle;
            divNotif.SetBounds(18, y + 2, 530, 1);
            pageThresholds.Controls.Add(divNotif);
            y += 9;

            _chkTrayNotifications = new CheckBox();
            _chkTrayNotifications.Text = "Mostrar notificaciones en bandeja del sistema (BalloonTip)";
            _chkTrayNotifications.ForeColor = Theme.TextPrimary;
            _chkTrayNotifications.Font = Theme.FontBody;
            _chkTrayNotifications.Checked = src.EnableTrayNotifications;
            _chkTrayNotifications.SetBounds(18, y, 520, 21);
            pageThresholds.Controls.Add(_chkTrayNotifications);
            y += 22;

            _chkNotifyOnlyHighCrit = new CheckBox();
            _chkNotifyOnlyHighCrit.Text = "Solo avisos emergentes/sonido para alertas Altas o Críticas";
            _chkNotifyOnlyHighCrit.ForeColor = Theme.AccentCyan;
            _chkNotifyOnlyHighCrit.Font = Theme.FontBodyBold;
            _chkNotifyOnlyHighCrit.Checked = src.NotifyOnlyHighAndCritical;
            _chkNotifyOnlyHighCrit.SetBounds(18, y, 520, 21);
            pageThresholds.Controls.Add(_chkNotifyOnlyHighCrit);
            y += 22;

            _chkSoundAlert = new CheckBox();
            _chkSoundAlert.Text = "Reproducir aviso sonoro discreto ante alertas críticas";
            _chkSoundAlert.ForeColor = Theme.TextPrimary;
            _chkSoundAlert.Font = Theme.FontBody;
            _chkSoundAlert.Checked = src.EnableSoundAlert;
            _chkSoundAlert.SetBounds(18, y, 520, 21);
            pageThresholds.Controls.Add(_chkSoundAlert);
            y += 26;

            Panel divAuto = new Panel();
            divAuto.BackColor = Theme.BorderSubtle;
            divAuto.SetBounds(18, y, 530, 1);
            pageThresholds.Controls.Add(divAuto);
            y += 8;

            Label lblAutoStartSection = new Label();
            lblAutoStartSection.Text = "Inicio con Windows:";
            lblAutoStartSection.Font = Theme.FontBodyBold;
            lblAutoStartSection.ForeColor = Theme.AccentCyan;
            lblAutoStartSection.SetBounds(18, y, 300, 18);
            pageThresholds.Controls.Add(lblAutoStartSection);
            y += 19;

            _chkAutoStart = new CheckBox();
            _chkAutoStart.Text = "Iniciar DiskWriteGuard automáticamente al encender Windows";
            _chkAutoStart.ForeColor = Theme.TextPrimary;
            _chkAutoStart.Font = Theme.FontBody;
            _chkAutoStart.Checked = src.AutoStartWithWindows;
            _chkAutoStart.SetBounds(18, y, 520, 21);
            _chkAutoStart.CheckedChanged += delegate
            {
                _chkStartMinimized.Enabled = _chkAutoStart.Checked;
            };
            pageThresholds.Controls.Add(_chkAutoStart);
            y += 21;

            _chkStartMinimized = new CheckBox();
            _chkStartMinimized.Text = "Iniciar minimizado en la bandeja del sistema (--minimized)";
            _chkStartMinimized.ForeColor = Theme.TextSecondary;
            _chkStartMinimized.Font = Theme.FontSmall;
            _chkStartMinimized.Checked = src.StartMinimizedToTray;
            _chkStartMinimized.Enabled = src.AutoStartWithWindows;
            _chkStartMinimized.SetBounds(38, y, 495, 19);
            pageThresholds.Controls.Add(_chkStartMinimized);
            y += 25;

            Panel divLogs = new Panel();
            divLogs.BackColor = Theme.BorderSubtle;
            divLogs.SetBounds(18, y, 530, 1);
            pageThresholds.Controls.Add(divLogs);
            y += 8;

            Label lblLogsSection = new Label();
            lblLogsSection.Text = "Registro histórico (Logs):";
            lblLogsSection.Font = Theme.FontBodyBold;
            lblLogsSection.ForeColor = Theme.AccentCyan;
            lblLogsSection.SetBounds(18, y, 220, 18);
            pageThresholds.Controls.Add(lblLogsSection);

            Label lblInterval = new Label();
            lblInterval.Text = "Resumen periódico (min):";
            lblInterval.Font = Theme.FontSmall;
            lblInterval.ForeColor = Theme.TextSecondary;
            lblInterval.TextAlign = ContentAlignment.MiddleRight;
            lblInterval.SetBounds(310, y - 1, 152, 20);
            pageThresholds.Controls.Add(lblInterval);

            _numSummaryInterval = new NumericUpDown();
            _numSummaryInterval.Minimum = 5m;
            _numSummaryInterval.Maximum = 120m;
            _numSummaryInterval.Increment = 5m;
            _numSummaryInterval.DecimalPlaces = 0;
            _numSummaryInterval.Value = Math.Max(5m, Math.Min(120m, SafeDecimal(src.SummaryLogIntervalMinutes, 15m)));
            _numSummaryInterval.BackColor = Theme.BgInput;
            _numSummaryInterval.ForeColor = Theme.TextPrimary;
            _numSummaryInterval.BorderStyle = BorderStyle.FixedSingle;
            _numSummaryInterval.TextAlign = HorizontalAlignment.Right;
            _numSummaryInterval.Font = Theme.FontSmallBold;
            _numSummaryInterval.Enabled = src.EnablePersistentLogging;
            _numSummaryInterval.SetBounds(468, y - 2, 78, 22);
            pageThresholds.Controls.Add(_numSummaryInterval);
            y += 20;

            _chkPersistentLogging = new CheckBox();
            _chkPersistentLogging.Text = "Guardar historial de alertas y resúmenes periódicos en disco";
            _chkPersistentLogging.ForeColor = Theme.TextPrimary;
            _chkPersistentLogging.Font = Theme.FontBody;
            _chkPersistentLogging.Checked = src.EnablePersistentLogging;
            _chkPersistentLogging.SetBounds(18, y, 520, 21);
            _chkPersistentLogging.CheckedChanged += delegate
            {
                _numSummaryInterval.Enabled = _chkPersistentLogging.Checked;
            };
            pageThresholds.Controls.Add(_chkPersistentLogging);
            y += 20;

            Label lblLogsHint = new Label();
            lblLogsHint.Text = "Solo alertas o actividad (>10 MB); rotación en %APPDATA%\\DiskWriteGuard\\logs";
            lblLogsHint.Font = Theme.FontSmall;
            lblLogsHint.ForeColor = Theme.TextMuted;
            lblLogsHint.SetBounds(36, y, 510, 17);
            pageThresholds.Controls.Add(lblLogsHint);

            // === PESTAÑA 2: Procesos silenciados y Rutas ===
            int py = 14;
            Label lblIgnoredTitle = new Label();
            lblIgnoredTitle.Text = "Procesos silenciados (no generarán alertas, uno por línea):";
            lblIgnoredTitle.Font = Theme.FontBodyBold;
            lblIgnoredTitle.ForeColor = Theme.AccentCyan;
            lblIgnoredTitle.SetBounds(18, py, 345, 20);
            pageFilters.Controls.Add(lblIgnoredTitle);

            Button btnRestoreIgnored = Theme.CreateStyledButton("Restaurar lista recomendada", false, Theme.AccentCyan);
            btnRestoreIgnored.SetBounds(362, py - 4, 186, 26);
            btnRestoreIgnored.Click += delegate
            {
                List<string> rec = AppSettings.CreateDefaultIgnoredProcesses();
                _txtIgnoredProcesses.Text = string.Join(Environment.NewLine, rec.ToArray());
            };
            pageFilters.Controls.Add(btnRestoreIgnored);
            py += 24;

            Label lblIgnoredHint = new Label();
            lblIgnoredHint.Text = "Ej.: steam, LeagueClientUxRender, Antigravity. Seguirán visibles en el monitor pero sin molestar. No se incluyen procesos NVIDIA ni servicios de Windows.";
            lblIgnoredHint.Font = Theme.FontSmall;
            lblIgnoredHint.ForeColor = Theme.TextMuted;
            lblIgnoredHint.SetBounds(18, py, 530, 30);
            pageFilters.Controls.Add(lblIgnoredHint);
            py += 34;

            _txtIgnoredProcesses = new TextBox();
            _txtIgnoredProcesses.Multiline = true;
            _txtIgnoredProcesses.ScrollBars = ScrollBars.Vertical;
            _txtIgnoredProcesses.BackColor = Theme.BgInput;
            _txtIgnoredProcesses.ForeColor = Theme.TextPrimary;
            _txtIgnoredProcesses.BorderStyle = BorderStyle.FixedSingle;
            _txtIgnoredProcesses.Font = Theme.FontMono;
            _txtIgnoredProcesses.SetBounds(18, py, 530, 214);
            if (src.IgnoredProcesses != null && src.IgnoredProcesses.Count > 0)
            {
                _txtIgnoredProcesses.Text = string.Join(Environment.NewLine, src.IgnoredProcesses.ToArray());
            }
            pageFilters.Controls.Add(_txtIgnoredProcesses);
            py += 230;

            Panel divPaths = new Panel();
            divPaths.BackColor = Theme.BorderSubtle;
            divPaths.SetBounds(18, py, 530, 1);
            pageFilters.Controls.Add(divPaths);
            py += 12;

            Label lblExtra = new Label();
            lblExtra.Text = "Rutas adicionales a vigilar (una carpeta por línea):";
            lblExtra.Font = Theme.FontBodyBold;
            lblExtra.ForeColor = Theme.AccentCyan;
            lblExtra.SetBounds(18, py, 360, 20);
            pageFilters.Controls.Add(lblExtra);

            Button btnBrowse = Theme.CreateStyledButton("Añadir carpeta...", false, Theme.AccentCyan);
            btnBrowse.SetBounds(414, py - 4, 134, 26);
            btnBrowse.Click += OnBrowseFolder;
            pageFilters.Controls.Add(btnBrowse);
            py += 26;

            Label lblExtraHint = new Label();
            lblExtraHint.Text = "Se añadirán al vigilante de eventos de archivo (FileSystemWatcher) sin afectar el rendimiento.";
            lblExtraHint.Font = Theme.FontSmall;
            lblExtraHint.ForeColor = Theme.TextMuted;
            lblExtraHint.SetBounds(18, py, 530, 18);
            pageFilters.Controls.Add(lblExtraHint);
            py += 22;

            _txtExtraPaths = new TextBox();
            _txtExtraPaths.Multiline = true;
            _txtExtraPaths.ScrollBars = ScrollBars.Vertical;
            _txtExtraPaths.BackColor = Theme.BgInput;
            _txtExtraPaths.ForeColor = Theme.TextPrimary;
            _txtExtraPaths.BorderStyle = BorderStyle.FixedSingle;
            _txtExtraPaths.Font = Theme.FontMono;
            _txtExtraPaths.SetBounds(18, py, 530, 92);
            if (src.ExtraWatchPaths != null && src.ExtraWatchPaths.Count > 0)
            {
                _txtExtraPaths.Text = string.Join(Environment.NewLine, src.ExtraWatchPaths.ToArray());
            }
            pageFilters.Controls.Add(_txtExtraPaths);

            // Pie de botones
            Panel footer = new Panel();
            footer.Dock = DockStyle.Bottom;
            footer.Height = 52;
            footer.BackColor = Theme.BgHeader;
            footer.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Theme.BorderSubtle))
                {
                    e.Graphics.DrawLine(p, 0, 0, footer.Width, 0);
                }
            };

            Button btnReset = Theme.CreateStyledButton("Restaurar valores por defecto", false, Theme.AccentCyan);
            btnReset.SetBounds(18, 11, 206, 30);
            btnReset.Click += OnResetDefaults;
            footer.Controls.Add(btnReset);

            Button btnCancel = Theme.CreateStyledButton("Cancelar", false, Theme.AccentCyan);
            btnCancel.DialogResult = DialogResult.Cancel;
            btnCancel.SetBounds(352, 11, 92, 30);
            footer.Controls.Add(btnCancel);

            Button btnSave = Theme.CreateStyledButton("Guardar", true, Theme.AccentCyan);
            btnSave.SetBounds(452, 11, 96, 30);
            btnSave.Click += OnSave;
            footer.Controls.Add(btnSave);

            // Orden de acoplamiento: Fill primero, luego Bottom y Top
            this.Controls.Add(pagesHost);
            this.Controls.Add(footer);
            this.Controls.Add(tabBar);
            this.Controls.Add(header);

            SwitchTab(initialTabIndex == 1 ? 1 : 0);

            this.AcceptButton = btnSave;
            this.CancelButton = btnCancel;
            this.HandleCreated += delegate
            {
                Theme.TryApplyDarkTitleBar(this.Handle);
            };
        }

        private void SwitchTab(int index)
        {
            _activeTabIndex = index == 1 ? 1 : 0;
            for (int i = 0; i < _tabPages.Length; i++)
            {
                _tabPages[i].Visible = (i == _activeTabIndex);
                if (i == _activeTabIndex)
                {
                    _tabButtons[i].BackColor = Theme.BgSurface;
                    _tabButtons[i].ForeColor = Theme.AccentCyan;
                }
                else
                {
                    _tabButtons[i].BackColor = Theme.BgHeader;
                    _tabButtons[i].ForeColor = Theme.TextSecondary;
                }
                _tabButtons[i].Invalidate();
            }
        }

        private NumericUpDown AddNumericRow(Control parent, string label, string hint, decimal min, decimal max, decimal increment, int decimals, decimal value, ref int y)
        {
            Label lbl = new Label();
            lbl.Text = label;
            lbl.ForeColor = Theme.TextPrimary;
            lbl.Font = Theme.FontBodyBold;
            lbl.SetBounds(18, y + 1, 250, 18);
            parent.Controls.Add(lbl);

            Label lblHint = new Label();
            lblHint.Text = hint;
            lblHint.ForeColor = Theme.TextMuted;
            lblHint.Font = Theme.FontSmall;
            lblHint.SetBounds(18, y + 18, 405, 16);
            parent.Controls.Add(lblHint);

            NumericUpDown num = new NumericUpDown();
            num.Minimum = min;
            num.Maximum = max;
            num.Increment = increment;
            num.DecimalPlaces = decimals;
            num.Value = Math.Max(min, Math.Min(max, value));
            num.BackColor = Theme.BgInput;
            num.ForeColor = Theme.TextPrimary;
            num.BorderStyle = BorderStyle.FixedSingle;
            num.TextAlign = HorizontalAlignment.Right;
            num.Font = Theme.FontBodyBold;
            num.SetBounds(434, y + 4, 112, 24);
            parent.Controls.Add(num);

            y += 37;
            return num;
        }

        private decimal SafeDecimal(double value, decimal fallback)
        {
            try
            {
                if (double.IsNaN(value) || double.IsInfinity(value))
                {
                    return fallback;
                }
                return Convert.ToDecimal(value);
            }
            catch
            {
                return fallback;
            }
        }

        private void OnBrowseFolder(object sender, EventArgs e)
        {
            using (FolderBrowserDialog fbd = new FolderBrowserDialog())
            {
                fbd.Description = "Selecciona una carpeta adicional para vigilar escrituras";
                fbd.ShowNewFolderButton = false;
                if (fbd.ShowDialog(this) == DialogResult.OK && !string.IsNullOrEmpty(fbd.SelectedPath))
                {
                    string existing = _txtExtraPaths.Text ?? string.Empty;
                    if (existing.Trim().Length > 0 && !existing.EndsWith(Environment.NewLine))
                    {
                        existing += Environment.NewLine;
                    }
                    _txtExtraPaths.Text = existing + fbd.SelectedPath;
                }
            }
        }

        private void OnResetDefaults(object sender, EventArgs e)
        {
            AppSettings defaults = new AppSettings();
            _numProcessThreshold.Value = SafeDecimal(defaults.ProcessThresholdMbPerSec, 8.0m);
            _numSustainedSeconds.Value = SafeDecimal(defaults.SustainedSeconds, 120m);
            _numWindowMb15Min.Value = SafeDecimal(defaults.WindowMbThreshold5Min, 1500.0m);
            _numDriveThreshold.Value = SafeDecimal(defaults.DriveThresholdMbPerSec, 50.0m);
            _numCooldown.Value = SafeDecimal(defaults.AlertCooldownSeconds, 600m);
            _numPollInterval.Value = SafeDecimal(defaults.PollIntervalMs, 1000m);
            _chkTrayNotifications.Checked = defaults.EnableTrayNotifications;
            _chkNotifyOnlyHighCrit.Checked = defaults.NotifyOnlyHighAndCritical;
            _chkSoundAlert.Checked = defaults.EnableSoundAlert;
            _chkAutoStart.Checked = defaults.AutoStartWithWindows;
            _chkStartMinimized.Checked = defaults.StartMinimizedToTray;
            _chkStartMinimized.Enabled = _chkAutoStart.Checked;
            _chkPersistentLogging.Checked = defaults.EnablePersistentLogging;
            _numSummaryInterval.Value = Math.Max(5m, Math.Min(120m, SafeDecimal(defaults.SummaryLogIntervalMinutes, 15m)));
            _numSummaryInterval.Enabled = _chkPersistentLogging.Checked;
            _txtIgnoredProcesses.Text = string.Join(Environment.NewLine, AppSettings.CreateDefaultIgnoredProcesses().ToArray());
        }

        private void OnSave(object sender, EventArgs e)
        {
            AppSettings s = new AppSettings();
            s.SettingsSchemaVersion = 2;
            s.ProcessThresholdMbPerSec = (double)_numProcessThreshold.Value;
            s.SustainedSeconds = (int)_numSustainedSeconds.Value;
            s.WindowMbThreshold5Min = (double)_numWindowMb15Min.Value;
            s.DriveThresholdMbPerSec = (double)_numDriveThreshold.Value;
            s.AlertCooldownSeconds = (int)_numCooldown.Value;
            s.PollIntervalMs = (int)_numPollInterval.Value;
            s.EnableTrayNotifications = _chkTrayNotifications.Checked;
            s.NotifyOnlyHighAndCritical = _chkNotifyOnlyHighCrit.Checked;
            s.EnableSoundAlert = _chkSoundAlert.Checked;
            s.AutoStartWithWindows = _chkAutoStart.Checked;
            s.StartMinimizedToTray = _chkStartMinimized.Checked;
            s.EnablePersistentLogging = _chkPersistentLogging.Checked;
            s.SummaryLogIntervalMinutes = (int)_numSummaryInterval.Value;
            s.MaxLogRetentionDays = _originalRetentionDays;

            s.IgnoredProcesses = ParseDistinctLines(_txtIgnoredProcesses.Text);
            s.ExtraWatchPaths = ParseDistinctLines(_txtExtraPaths.Text);

            ResultSettings = s;
            this.DialogResult = DialogResult.OK;
            this.Close();
        }

        private static List<string> ParseDistinctLines(string text)
        {
            List<string> list = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string[] lines = (text ?? string.Empty).Split(new string[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string trimmed = lines[i].Trim();
                if (trimmed.Length > 0 && seen.Add(trimmed))
                {
                    list.Add(trimmed);
                }
            }
            return list;
        }
    }
}
