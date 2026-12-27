using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Media;
using System.Text;
using System.Windows.Forms;
using DiskWriteGuard.Core;

namespace DiskWriteGuard.UI
{
    public class KpiCard : Control
    {
        private string _title;
        private string _value;
        private string _subtext;
        private Color _accentColor;
        private double _progressFraction;

        public KpiCard()
        {
            this.DoubleBuffered = true;
            this.SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);
            _title = string.Empty;
            _value = "0";
            _subtext = string.Empty;
            _accentColor = Theme.AccentCyan;
            _progressFraction = -1.0;
            this.BackColor = Theme.BgWindow;
        }

        public void SetContent(string title, string value, string subtext, Color accentColor, double progressFraction)
        {
            _title = title ?? string.Empty;
            _value = value ?? string.Empty;
            _subtext = subtext ?? string.Empty;
            _accentColor = accentColor;
            _progressFraction = progressFraction;
            this.Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.BgWindow);

            Rectangle rect = new Rectangle(0, 0, this.Width - 1, this.Height - 1);
            using (GraphicsPath path = Theme.CreateRoundedRect(rect, 8))
            using (SolidBrush bg = new SolidBrush(Theme.BgSurface))
            using (Pen border = new Pen(Theme.BorderSubtle))
            {
                g.FillPath(bg, path);
                g.DrawPath(border, path);
            }

            // Barra de acento vertical izquierda
            Rectangle accentRect = new Rectangle(0, 12, 4, Math.Max(12, this.Height - 24));
            using (SolidBrush accentBrush = new SolidBrush(_accentColor))
            {
                g.FillRectangle(accentBrush, accentRect);
            }

            TextRenderer.DrawText(
                g,
                _title,
                Theme.FontKpiLabel,
                new Rectangle(14, 8, Math.Max(20, this.Width - 24), 15),
                Theme.TextSecondary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);

            TextRenderer.DrawText(
                g,
                _value,
                Theme.FontKpiValue,
                new Rectangle(14, 23, Math.Max(20, this.Width - 24), 32),
                Theme.TextPrimary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);

            int subY = _progressFraction >= 0.0 ? this.Height - 28 : this.Height - 22;
            TextRenderer.DrawText(
                g,
                _subtext,
                Theme.FontKpiSub,
                new Rectangle(14, subY, Math.Max(20, this.Width - 24), 17),
                Theme.TextMuted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);

            if (_progressFraction >= 0.0)
            {
                double clamped = Math.Max(0.0, Math.Min(1.0, _progressFraction));
                Rectangle barBg = new Rectangle(14, this.Height - 10, Math.Max(20, this.Width - 28), 4);
                using (SolidBrush bBg = new SolidBrush(Theme.BgSurfaceAlt))
                {
                    g.FillRectangle(bBg, barBg);
                }
                int fillW = (int)Math.Round(barBg.Width * clamped);
                if (fillW > 0)
                {
                    using (SolidBrush bFg = new SolidBrush(_accentColor))
                    {
                        g.FillRectangle(bFg, barBg.X, barBg.Y, fillW, barBg.Height);
                    }
                }
            }
        }
    }

    public class MainForm : Form
    {
        private readonly CulpritDatabase _db;
        private readonly DiskMonitorService _monitor;
        private AppSettings _settings;
        private MonitorSnapshot _latestSnapshot;

        private bool _isExiting;
        private bool _trayHintShown;
        private bool _demoMode;
        private bool _startHiddenPending;
        private int _activeTabIndex;
        private string _selectedProcessKey;
        private string _lastBalloonCulprit;
        private int _processSortColumn;
        private bool _processSortAsc;
        private int _hotspotSortColumn;
        private bool _hotspotSortAsc;

        private List<double> _demoDriveHistory;
        private List<double> _demoTopHistory;

        private Icon _iconGreen;
        private Icon _iconAmber;
        private Icon _iconRed;
        private NotifyIcon _trayIcon;
        private ToolStripMenuItem _trayToggleItem;
        private ToolStripMenuItem _trayAutoStartItem;
        private ToolTip _toolTip;

        // Encabezado y KPIs
        private Panel _headerBadgePanel;
        private string _statusBadgeText;
        private Color _statusBadgeColor;
        private Label _lblRuleCountHeader;
        private KpiCard _kpiWriteRate;
        private KpiCard _kpiWear;
        private KpiCard _kpiSession;
        private KpiCard _kpiAlerts;

        // Barra rápida
        private Button _btnToggleMonitor;

        // Pestañas personalizadas
        private Button[] _tabButtons;
        private Panel[] _tabPages;
        private Panel _tabBar;

        // Pestaña 0: Monitor en Vivo
        private SparklineChart _sparkline;
        private SplitContainer _liveSplit;
        private TextBox _txtProcessFilter;
        private CheckBox _chkActiveOnly;
        private ListView _lvProcesses;
        private Panel _diagScrollPanel;
        private Button _btnOpenLocation;
        private Button _btnOpenHotspot;
        private Button _btnLowerPriority;
        private Button _btnTerminate;
        private Button _btnService;
        private Button _btnToggleMute;
        private Button _btnCopyDiag;
        private ProcessWriteInfo _selectedProcess;

        // Pestaña 1: Carpetas Calientes
        private TextBox _txtHotspotFilter;
        private Label _lblHotspotCount;
        private ListView _lvHotspots;

        // Pestaña 2: Alertas e Historial
        private Label _lblAlertCount;
        private ListView _lvAlerts;
        private TextBox _txtAlertDetail;
        private DateTime _alertsClearedUtc;

        // Pestaña 3: Base de Conocimiento
        private TextBox _txtKbSearch;
        private ComboBox _cmbKbCategory;
        private Label _lblKbCount;
        private ListView _lvKb;
        private Panel _kbDetailPanel;

        // Barra de estado inferior
        private Label _lblStatusMessage;
        private Label _lblStatusMeta;

        private readonly Dictionary<string, ProcessWriteInfo> _processByKey;
        private readonly Dictionary<string, FileHotspotInfo> _hotspotByKey;
        private readonly Dictionary<string, WriteAlert> _alertById;
        private readonly Dictionary<string, CulpritRule> _ruleById;

        public MainForm(CulpritDatabase db, DiskMonitorService monitor, AppSettings settings, bool startInDemoMode)
            : this(db, monitor, settings, startInDemoMode, false)
        {
        }

        public MainForm(CulpritDatabase db, DiskMonitorService monitor, AppSettings settings, bool startInDemoMode, bool startMinimized)
        {
            _db = db ?? CulpritDatabase.LoadDefault(AppDomain.CurrentDomain.BaseDirectory);
            _settings = settings ?? new AppSettings();
            _monitor = monitor ?? new DiskMonitorService(_db, _settings);
            _demoMode = startInDemoMode;
            _startHiddenPending = startMinimized && !startInDemoMode;

            _processByKey = new Dictionary<string, ProcessWriteInfo>(StringComparer.OrdinalIgnoreCase);
            _hotspotByKey = new Dictionary<string, FileHotspotInfo>(StringComparer.OrdinalIgnoreCase);
            _alertById = new Dictionary<string, WriteAlert>(StringComparer.OrdinalIgnoreCase);
            _ruleById = new Dictionary<string, CulpritRule>(StringComparer.OrdinalIgnoreCase);

            _processSortColumn = 3; // MB/s Actual
            _processSortAsc = false;
            _hotspotSortColumn = 3; // Eventos/min
            _hotspotSortAsc = false;
            _statusBadgeText = "MONITOREANDO";
            _statusBadgeColor = Theme.AccentGreen;
            _alertsClearedUtc = DateTime.MinValue;

            _iconGreen = Theme.CreateStatusIcon(Theme.AccentGreen, 32);
            _iconAmber = Theme.CreateStatusIcon(Theme.AccentAmber, 32);
            _iconRed = Theme.CreateStatusIcon(Theme.AccentRed, 32);
            _toolTip = new ToolTip();
            _toolTip.AutoPopDelay = 8000;
            _toolTip.InitialDelay = 350;

            InitializeFormChrome();
            BuildLayout();
            SetupTrayIcon();
            PopulateKnowledgeBase();

            _monitor.SnapshotUpdated += OnMonitorSnapshotUpdated;
            _monitor.AlertTriggered += OnMonitorAlertTriggered;

            if (_demoMode)
            {
                PrepareDemoMode();
            }
            else
            {
                try
                {
                    MonitorSnapshot initial = _monitor.PollOnce();
                    if (initial != null)
                    {
                        ApplySnapshot(initial);
                    }
                }
                catch (Exception ex)
                {
                    SetStatusMessage("Advertencia en lectura inicial: " + ex.Message, Theme.AccentAmber);
                }
            }
        }

        private void InitializeFormChrome()
        {
            this.Text = "DiskWriteGuard — Monitor de escritura en SSD y diagnóstico";
            this.StartPosition = FormStartPosition.CenterScreen;
            this.Size = new Size(1260, 886);
            this.MinimumSize = new Size(1040, 720);
            this.BackColor = Theme.BgWindow;
            this.ForeColor = Theme.TextPrimary;
            this.Font = Theme.FontBody;
            this.Icon = _iconGreen;

            if (_startHiddenPending)
            {
                this.ShowInTaskbar = false;
                this.WindowState = FormWindowState.Minimized;
            }

            this.HandleCreated += delegate
            {
                Theme.TryApplyDarkTitleBar(this.Handle);
                if (_startHiddenPending && !_demoMode && !_monitor.IsRunning)
                {
                    try
                    {
                        _monitor.Start();
                        SetStatusMessage("Iniciado en bandeja del sistema. Monitoreo en vivo activo.", Theme.AccentGreen);
                    }
                    catch (Exception ex)
                    {
                        SetStatusMessage("No se pudo iniciar el hilo de monitoreo: " + ex.Message, Theme.AccentRed);
                    }
                }
            };
            this.Shown += OnFormShown;
            this.Resize += OnFormResize;
            this.FormClosing += OnFormClosing;
        }

        protected override void SetVisibleCore(bool value)
        {
            if (_startHiddenPending && value)
            {
                if (!this.IsHandleCreated)
                {
                    CreateHandle();
                }
                base.SetVisibleCore(false);
                return;
            }
            base.SetVisibleCore(value);
        }

        private void BuildLayout()
        {
            // Contenedor de páginas (Fill)
            Panel contentHost = new Panel();
            contentHost.Dock = DockStyle.Fill;
            contentHost.Padding = new Padding(14, 8, 14, 10);
            contentHost.BackColor = Theme.BgWindow;

            _tabPages = new Panel[4];
            _tabPages[0] = BuildLiveTab();
            _tabPages[1] = BuildHotspotsTab();
            _tabPages[2] = BuildAlertsTab();
            _tabPages[3] = BuildKnowledgeBaseTab();
            for (int i = 0; i < _tabPages.Length; i++)
            {
                _tabPages[i].Dock = DockStyle.Fill;
                _tabPages[i].Visible = (i == 0);
                contentHost.Controls.Add(_tabPages[i]);
            }

            // Barra de pestañas
            _tabBar = BuildTabBar();

            // Barra rápida de acciones
            Panel toolBar = BuildQuickToolbar();

            // Tarjetas KPI
            Panel kpiPanel = BuildKpiStrip();

            // Encabezado
            Panel headerPanel = BuildHeader();

            // Barra de estado inferior
            Panel statusBar = BuildStatusBar();

            // Orden de acoplamiento correcto: Fill primero, luego Bottom y Top de adentro hacia afuera
            this.Controls.Add(contentHost);
            this.Controls.Add(statusBar);
            this.Controls.Add(_tabBar);
            this.Controls.Add(toolBar);
            this.Controls.Add(kpiPanel);
            this.Controls.Add(headerPanel);

            SwitchTab(0);
        }

        private Panel BuildHeader()
        {
            Panel header = new Panel();
            header.Dock = DockStyle.Top;
            header.Height = 72;
            header.BackColor = Theme.BgHeader;
            header.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Theme.BorderSubtle))
                {
                    e.Graphics.DrawLine(p, 0, header.Height - 1, header.Width, header.Height - 1);
                }
            };

            PictureBox logo = new PictureBox();
            logo.SetBounds(16, 18, 36, 36);
            logo.BackColor = Color.Transparent;
            logo.Paint += delegate(object s, PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle r = new Rectangle(1, 1, 33, 33);
                using (GraphicsPath path = Theme.CreateRoundedRect(r, 8))
                using (SolidBrush bg = new SolidBrush(Color.FromArgb(24, 52, 72)))
                using (Pen border = new Pen(Theme.AccentCyan, 1.5f))
                {
                    g.FillPath(bg, path);
                    g.DrawPath(border, path);
                }
                PointF[] pts = new PointF[]
                {
                    new PointF(7, 19),
                    new PointF(12, 19),
                    new PointF(16, 10),
                    new PointF(21, 26),
                    new PointF(25, 16),
                    new PointF(29, 16)
                };
                using (Pen pen = new Pen(Theme.AccentCyan, 2.2f))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    pen.LineJoin = LineJoin.Round;
                    g.DrawLines(pen, pts);
                }
            };
            header.Controls.Add(logo);

            Label lblTitle = new Label();
            lblTitle.Text = "DiskWriteGuard";
            lblTitle.Font = Theme.FontTitle;
            lblTitle.ForeColor = Theme.TextPrimary;
            lblTitle.AutoSize = true;
            lblTitle.Location = new Point(60, 9);
            header.Controls.Add(lblTitle);

            Label lblSubtitle = new Label();
            lblSubtitle.Text = "Monitor de escritura en disco SSD, detección de culpables (NVIDIA / Windows) y diagnóstico inmediato";
            lblSubtitle.Font = Theme.FontSubtitle;
            lblSubtitle.ForeColor = Theme.TextSecondary;
            lblSubtitle.AutoSize = false;
            lblSubtitle.AutoEllipsis = true;
            lblSubtitle.SetBounds(61, 40, Math.Max(360, header.Width - 410), 22);
            lblSubtitle.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            header.Controls.Add(lblSubtitle);

            _headerBadgePanel = new Panel();
            _headerBadgePanel.Width = 148;
            _headerBadgePanel.Height = 26;
            _headerBadgePanel.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _headerBadgePanel.Location = new Point(header.Width - 164, 23);
            _headerBadgePanel.BackColor = Color.Transparent;
            Theme.EnableDoubleBuffering(_headerBadgePanel);
            _headerBadgePanel.Paint += delegate(object s, PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle r = new Rectangle(0, 0, _headerBadgePanel.Width - 1, _headerBadgePanel.Height - 1);
                using (GraphicsPath path = Theme.CreateRoundedRect(r, 12))
                using (SolidBrush bg = new SolidBrush(Color.FromArgb(40, _statusBadgeColor.R, _statusBadgeColor.G, _statusBadgeColor.B)))
                using (Pen border = new Pen(Color.FromArgb(160, _statusBadgeColor.R, _statusBadgeColor.G, _statusBadgeColor.B)))
                {
                    g.FillPath(bg, path);
                    g.DrawPath(border, path);
                }
                using (SolidBrush dot = new SolidBrush(_statusBadgeColor))
                {
                    g.FillEllipse(dot, 12, 9, 8, 8);
                }
                TextRenderer.DrawText(
                    g,
                    _statusBadgeText,
                    Theme.FontSmallBold,
                    new Rectangle(24, 0, _headerBadgePanel.Width - 30, _headerBadgePanel.Height),
                    _statusBadgeColor,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            };
            header.Controls.Add(_headerBadgePanel);

            _lblRuleCountHeader = new Label();
            _lblRuleCountHeader.Text = string.Format("BD: {0} reglas conocidas", _db.Rules != null ? _db.Rules.Count : 0);
            _lblRuleCountHeader.Font = Theme.FontSmall;
            _lblRuleCountHeader.ForeColor = Theme.TextMuted;
            _lblRuleCountHeader.TextAlign = ContentAlignment.MiddleRight;
            _lblRuleCountHeader.Size = new Size(160, 22);
            _lblRuleCountHeader.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _lblRuleCountHeader.Location = new Point(header.Width - 332, 25);
            header.Controls.Add(_lblRuleCountHeader);

            return header;
        }

        private Panel BuildKpiStrip()
        {
            Panel wrapper = new Panel();
            wrapper.Dock = DockStyle.Top;
            wrapper.Height = 90;
            wrapper.Padding = new Padding(14, 8, 14, 2);
            wrapper.BackColor = Theme.BgWindow;

            TableLayoutPanel grid = new TableLayoutPanel();
            grid.Dock = DockStyle.Fill;
            grid.ColumnCount = 4;
            grid.RowCount = 1;
            for (int i = 0; i < 4; i++)
            {
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
            }
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            _kpiWriteRate = new KpiCard();
            _kpiWriteRate.Dock = DockStyle.Fill;
            _kpiWriteRate.Margin = new Padding(0, 0, 6, 0);
            _kpiWriteRate.SetContent("ESCRITURA DISCO WINDOWS (C:)", "0.00 MB/s", "Pico: 0.00 MB/s  |  0 IOPS", Theme.AccentCyan, -1.0);

            _kpiWear = new KpiCard();
            _kpiWear.Dock = DockStyle.Fill;
            _kpiWear.Margin = new Padding(4, 0, 6, 0);
            _kpiWear.SetContent("DESGASTE SSD PROYECTADO", "0.00 GB/h", "0.00 TB/día  |  Nivel saludable", Theme.AccentGreen, -1.0);

            _kpiSession = new KpiCard();
            _kpiSession.Dock = DockStyle.Fill;
            _kpiSession.Margin = new Padding(4, 0, 6, 0);
            _kpiSession.SetContent("ESCRITO EN SESIÓN", "0.0 MB", "Espacio libre en C:: calculando...", Theme.AccentPurple, 0.0);

            _kpiAlerts = new KpiCard();
            _kpiAlerts.Dock = DockStyle.Fill;
            _kpiAlerts.Margin = new Padding(4, 0, 0, 0);
            _kpiAlerts.SetContent("ESTADO Y ALERTAS", "0 activas", "0 culpables conocidos activos", Theme.AccentGreen, -1.0);

            grid.Controls.Add(_kpiWriteRate, 0, 0);
            grid.Controls.Add(_kpiWear, 1, 0);
            grid.Controls.Add(_kpiSession, 2, 0);
            grid.Controls.Add(_kpiAlerts, 3, 0);

            wrapper.Controls.Add(grid);
            return wrapper;
        }

        private Panel BuildQuickToolbar()
        {
            Panel bar = new Panel();
            bar.Dock = DockStyle.Top;
            bar.Height = 40;
            bar.Padding = new Padding(14, 5, 14, 5);
            bar.BackColor = Theme.BgWindow;

            FlowLayoutPanel flow = new FlowLayoutPanel();
            flow.Dock = DockStyle.Fill;
            flow.WrapContents = false;
            flow.AutoScroll = false;
            flow.BackColor = Theme.BgWindow;

            _btnToggleMonitor = Theme.CreateStyledButton("❚❚ Pausar", true, Theme.AccentCyan);
            _btnToggleMonitor.Width = 108;
            _btnToggleMonitor.Margin = new Padding(0, 0, 8, 0);
            _btnToggleMonitor.Click += OnToggleMonitor;
            _toolTip.SetToolTip(_btnToggleMonitor, "Pausa o reanuda la captura de escritura en disco");

            Button btnReset = Theme.CreateStyledButton("↻ Reiniciar contadores", false, Theme.AccentCyan);
            btnReset.Width = 152;
            btnReset.Margin = new Padding(0, 0, 8, 0);
            btnReset.Click += OnResetCounters;
            _toolTip.SetToolTip(btnReset, "Reinicia acumulados de sesión, picos y gráficas");

            Button btnSimulate = Theme.CreateStyledButton("▲ Simular alerta", false, Theme.AccentAmber);
            btnSimulate.Width = 132;
            btnSimulate.Margin = new Padding(0, 0, 8, 0);
            btnSimulate.FlatAppearance.BorderColor = Color.FromArgb(140, Theme.AccentAmber.R, Theme.AccentAmber.G, Theme.AccentAmber.B);
            btnSimulate.ForeColor = Theme.AccentAmber;
            btnSimulate.Click += OnSimulateAlert;
            _toolTip.SetToolTip(btnSimulate, "Inyecta una alerta sintética de NVIDIA Share (28.5 MB/s) para probar el panel y notificaciones");

            Button btnSettings = Theme.CreateStyledButton("⚙ Umbrales", false, Theme.AccentCyan);
            btnSettings.Width = 108;
            btnSettings.Margin = new Padding(0, 0, 8, 0);
            btnSettings.Click += OnOpenSettings;
            _toolTip.SetToolTip(btnSettings, "Configurar umbrales de MB/s, duración sostenida, rutas vigiladas y bandeja");

            Button btnExport = Theme.CreateStyledButton("▤ Exportar reporte", false, Theme.AccentCyan);
            btnExport.Width = 138;
            btnExport.Margin = new Padding(0, 0, 8, 0);
            btnExport.Click += OnExportReport;
            _toolTip.SetToolTip(btnExport, "Genera reporte diagnóstico en formato Markdown (.md) y CSV (.csv)");

            Button btnResmon = Theme.CreateStyledButton("◫ Abrir Resmon", false, Theme.AccentCyan);
            btnResmon.Width = 122;
            btnResmon.Margin = new Padding(0, 0, 8, 0);
            btnResmon.Click += OnOpenResmon;
            _toolTip.SetToolTip(btnResmon, "Abre el Monitor de Recursos nativo de Windows (resmon.exe)");

            Button btnTray = Theme.CreateStyledButton("▾ Minimizar a bandeja", false, Theme.AccentCyan);
            btnTray.Width = 152;
            btnTray.Margin = new Padding(0, 0, 0, 0);
            btnTray.Click += delegate
            {
                HideToTray();
            };
            _toolTip.SetToolTip(btnTray, "Oculta la ventana y sigue vigilando desde el área de notificación");

            flow.Controls.Add(_btnToggleMonitor);
            flow.Controls.Add(btnReset);
            flow.Controls.Add(btnSimulate);
            flow.Controls.Add(btnSettings);
            flow.Controls.Add(btnExport);
            flow.Controls.Add(btnResmon);
            flow.Controls.Add(btnTray);

            bar.Controls.Add(flow);
            return bar;
        }

        private Panel BuildTabBar()
        {
            Panel bar = new Panel();
            bar.Dock = DockStyle.Top;
            bar.Height = 34;
            bar.Padding = new Padding(14, 0, 14, 0);
            bar.BackColor = Theme.BgWindow;
            bar.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Theme.BorderSubtle))
                {
                    e.Graphics.DrawLine(p, 14, bar.Height - 1, bar.Width - 14, bar.Height - 1);
                }
            };

            string[] titles = new string[]
            {
                "Monitor en Vivo",
                "Carpetas Calientes",
                "Alertas e Historial",
                "Base de Conocimiento"
            };
            int[] widths = new int[] { 150, 168, 192, 190 };

            _tabButtons = new Button[titles.Length];
            int x = 14;
            for (int i = 0; i < titles.Length; i++)
            {
                int tabIdx = i;
                Button btn = new Button();
                btn.Text = titles[i];
                btn.FlatStyle = FlatStyle.Flat;
                btn.FlatAppearance.BorderSize = 0;
                btn.FlatAppearance.MouseOverBackColor = Theme.BgSurfaceAlt;
                btn.FlatAppearance.MouseDownBackColor = Theme.BgSurface;
                btn.UseVisualStyleBackColor = false;
                btn.Cursor = Cursors.Hand;
                btn.Font = Theme.FontBodyBold;
                btn.SetBounds(x, 1, widths[i], 32);
                btn.Click += delegate
                {
                    SwitchTab(tabIdx);
                };
                btn.Paint += delegate(object s, PaintEventArgs e)
                {
                    if (_activeTabIndex == tabIdx)
                    {
                        using (SolidBrush b = new SolidBrush(Theme.AccentCyan))
                        {
                            e.Graphics.FillRectangle(b, 8, btn.Height - 3, btn.Width - 16, 3);
                        }
                    }
                };
                _tabButtons[i] = btn;
                bar.Controls.Add(btn);
                x += widths[i] + 4;
            }
            return bar;
        }

        private void SwitchTab(int index)
        {
            if (index < 0 || index >= _tabPages.Length)
            {
                return;
            }
            _activeTabIndex = index;
            for (int i = 0; i < _tabPages.Length; i++)
            {
                _tabPages[i].Visible = (i == index);
                if (i == index)
                {
                    _tabButtons[i].BackColor = Theme.BgSurface;
                    _tabButtons[i].ForeColor = Theme.AccentCyan;
                }
                else
                {
                    _tabButtons[i].BackColor = Theme.BgWindow;
                    _tabButtons[i].ForeColor = Theme.TextSecondary;
                }
                _tabButtons[i].Invalidate();
            }

            if (index == 2 && _monitor != null)
            {
                _monitor.MarkAlertsAsRead();
                UpdateAlertsTabLabel();
                if (_latestSnapshot != null && _latestSnapshot.DriveStats != null)
                {
                    double curMb = _latestSnapshot.DriveStats.TotalWriteBytesPerSec / (1024.0 * 1024.0);
                    UpdateStatusIndicators(_latestSnapshot.ActiveAlertCount, _latestSnapshot.KnownCulpritActiveCount, curMb);
                }
            }
        }

        private Panel BuildLiveTab()
        {
            Panel page = new Panel();
            page.BackColor = Theme.BgWindow;

            _liveSplit = new SplitContainer();
            _liveSplit.Dock = DockStyle.Fill;
            _liveSplit.Orientation = Orientation.Vertical;
            _liveSplit.SplitterWidth = 8;
            _liveSplit.BackColor = Theme.BgWindow;
            _liveSplit.Panel1.BackColor = Theme.BgSurface;
            _liveSplit.Panel2.BackColor = Theme.BgSurface;

            // --- Panel Izquierdo: Tabla de procesos ---
            Panel procHeader = new Panel();
            procHeader.Dock = DockStyle.Top;
            procHeader.Height = 34;
            procHeader.BackColor = Theme.BgSurfaceAlt;
            procHeader.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Theme.BorderSubtle))
                {
                    e.Graphics.DrawLine(p, 0, procHeader.Height - 1, procHeader.Width, procHeader.Height - 1);
                }
            };

            Label lblProcTitle = new Label();
            lblProcTitle.Text = "Procesos monitoreados";
            lblProcTitle.Font = Theme.FontSection;
            lblProcTitle.ForeColor = Theme.TextPrimary;
            lblProcTitle.AutoSize = true;
            lblProcTitle.Location = new Point(12, 8);
            procHeader.Controls.Add(lblProcTitle);

            FlowLayoutPanel procFilterBar = new FlowLayoutPanel();
            procFilterBar.Dock = DockStyle.Right;
            procFilterBar.Width = 316;
            procFilterBar.FlowDirection = FlowDirection.LeftToRight;
            procFilterBar.WrapContents = false;
            procFilterBar.BackColor = Color.Transparent;
            procFilterBar.Padding = new Padding(0, 4, 10, 0);

            Label lblSearchProc = new Label();
            lblSearchProc.Text = "Filtro:";
            lblSearchProc.Font = Theme.FontSmall;
            lblSearchProc.ForeColor = Theme.TextMuted;
            lblSearchProc.AutoSize = true;
            lblSearchProc.Margin = new Padding(0, 5, 4, 0);

            _txtProcessFilter = new TextBox();
            _txtProcessFilter.BackColor = Theme.BgInput;
            _txtProcessFilter.ForeColor = Theme.TextPrimary;
            _txtProcessFilter.BorderStyle = BorderStyle.FixedSingle;
            _txtProcessFilter.Font = Theme.FontSmall;
            _txtProcessFilter.Size = new Size(124, 21);
            _txtProcessFilter.Margin = new Padding(0, 1, 10, 0);
            _txtProcessFilter.TextChanged += delegate
            {
                RefreshProcessList();
            };
            _toolTip.SetToolTip(_txtProcessFilter, "Filtrar por nombre de proceso, PID o categoría");

            _chkActiveOnly = new CheckBox();
            _chkActiveOnly.Text = "Solo con actividad";
            _chkActiveOnly.Font = Theme.FontSmall;
            _chkActiveOnly.ForeColor = Theme.TextSecondary;
            _chkActiveOnly.AutoSize = true;
            _chkActiveOnly.Margin = new Padding(0, 4, 0, 0);
            _chkActiveOnly.CheckedChanged += delegate
            {
                RefreshProcessList();
            };

            procFilterBar.Controls.Add(lblSearchProc);
            procFilterBar.Controls.Add(_txtProcessFilter);
            procFilterBar.Controls.Add(_chkActiveOnly);
            procHeader.Controls.Add(procFilterBar);

            _lvProcesses = new ListView();
            Theme.SetupDarkListView(_lvProcesses);
            _lvProcesses.Dock = DockStyle.Fill;
            _lvProcesses.Columns.Add("Proceso", 142, HorizontalAlignment.Left);
            _lvProcesses.Columns.Add("PID", 58, HorizontalAlignment.Right);
            _lvProcesses.Columns.Add("Categoría", 144, HorizontalAlignment.Left);
            _lvProcesses.Columns.Add("MB/s", 60, HorizontalAlignment.Right);
            _lvProcesses.Columns.Add("Pico", 56, HorizontalAlignment.Right);
            _lvProcesses.Columns.Add("Sesión", 60, HorizontalAlignment.Right);
            _lvProcesses.Columns.Add("IOPS", 48, HorizontalAlignment.Right);
            _lvProcesses.Columns.Add("Estado", 86, HorizontalAlignment.Center);

            _lvProcesses.DrawColumnHeader += delegate(object s, DrawListViewColumnHeaderEventArgs e)
            {
                Theme.DrawDarkListViewHeader(e);
            };
            _lvProcesses.DrawItem += delegate(object s, DrawListViewItemEventArgs e)
            {
                Theme.DrawDarkListViewItem(e);
            };
            _lvProcesses.DrawSubItem += OnDrawProcessSubItem;
            _lvProcesses.ColumnClick += OnProcessColumnClick;
            _lvProcesses.SelectedIndexChanged += OnProcessSelected;
            _lvProcesses.DoubleClick += OnOpenProcessLocation;
            _lvProcesses.Resize += delegate
            {
                FitProcessColumns();
            };

            _liveSplit.Panel1.Controls.Add(_lvProcesses);
            _liveSplit.Panel1.Controls.Add(procHeader);

            // --- Panel Derecho: Diagnóstico y Acción Inmediata ---
            Panel diagHeader = new Panel();
            diagHeader.Dock = DockStyle.Top;
            diagHeader.Height = 34;
            diagHeader.BackColor = Theme.BgSurfaceAlt;
            diagHeader.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Theme.BorderSubtle))
                {
                    e.Graphics.DrawLine(p, 0, diagHeader.Height - 1, diagHeader.Width, diagHeader.Height - 1);
                }
            };
            Label lblDiagTitle = new Label();
            lblDiagTitle.Text = "Diagnóstico y Acción Inmediata";
            lblDiagTitle.Font = Theme.FontSection;
            lblDiagTitle.ForeColor = Theme.TextPrimary;
            lblDiagTitle.AutoSize = true;
            lblDiagTitle.Location = new Point(12, 8);
            diagHeader.Controls.Add(lblDiagTitle);

            Panel actionArea = new Panel();
            actionArea.Dock = DockStyle.Bottom;
            actionArea.Height = 128;
            actionArea.Padding = new Padding(8, 6, 8, 6);
            actionArea.BackColor = Theme.BgSurfaceAlt;
            actionArea.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Theme.BorderSubtle))
                {
                    e.Graphics.DrawLine(p, 0, 0, actionArea.Width, 0);
                }
            };

            TableLayoutPanel btnGrid = new TableLayoutPanel();
            btnGrid.Dock = DockStyle.Fill;
            btnGrid.ColumnCount = 2;
            btnGrid.RowCount = 4;
            btnGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            btnGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            for (int r = 0; r < 4; r++)
            {
                btnGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 25f));
            }

            _btnOpenLocation = Theme.CreateStyledButton("Abrir ubicación", false, Theme.AccentCyan);
            _btnOpenLocation.Dock = DockStyle.Fill;
            _btnOpenLocation.Margin = new Padding(0, 0, 3, 3);
            _btnOpenLocation.Click += OnOpenProcessLocation;

            _btnOpenHotspot = Theme.CreateStyledButton("Abrir carpeta activa", false, Theme.AccentCyan);
            _btnOpenHotspot.Dock = DockStyle.Fill;
            _btnOpenHotspot.Margin = new Padding(3, 0, 0, 3);
            _btnOpenHotspot.Click += OnOpenProcessHotspot;

            _btnLowerPriority = Theme.CreateStyledButton("Bajar prioridad", false, Theme.AccentAmber);
            _btnLowerPriority.Dock = DockStyle.Fill;
            _btnLowerPriority.Margin = new Padding(0, 0, 3, 3);
            _btnLowerPriority.Click += OnLowerPriority;

            _btnTerminate = Theme.CreateStyledButton("Finalizar proceso", false, Theme.AccentRed);
            _btnTerminate.Dock = DockStyle.Fill;
            _btnTerminate.Margin = new Padding(3, 0, 0, 3);
            _btnTerminate.ForeColor = Theme.AccentRed;
            _btnTerminate.FlatAppearance.BorderColor = Color.FromArgb(140, Theme.AccentRed.R, Theme.AccentRed.G, Theme.AccentRed.B);
            _btnTerminate.Click += OnTerminateProcess;

            _btnService = Theme.CreateStyledButton("Servicio Windows", false, Theme.AccentCyan);
            _btnService.Dock = DockStyle.Fill;
            _btnService.Margin = new Padding(0, 0, 3, 3);
            _btnService.Click += OnServiceAction;

            _btnToggleMute = Theme.CreateStyledButton("Silenciar alertas", false, Theme.AccentAmber);
            _btnToggleMute.Dock = DockStyle.Fill;
            _btnToggleMute.Margin = new Padding(3, 0, 0, 3);
            _btnToggleMute.Click += OnToggleMuteSelectedProcess;

            _btnCopyDiag = Theme.CreateStyledButton("Copiar diagnóstico", true, Theme.AccentCyan);
            _btnCopyDiag.Dock = DockStyle.Fill;
            _btnCopyDiag.Margin = new Padding(0, 0, 0, 0);
            _btnCopyDiag.Click += OnCopyDiagnostic;

            btnGrid.Controls.Add(_btnOpenLocation, 0, 0);
            btnGrid.Controls.Add(_btnOpenHotspot, 1, 0);
            btnGrid.Controls.Add(_btnLowerPriority, 0, 1);
            btnGrid.Controls.Add(_btnTerminate, 1, 1);
            btnGrid.Controls.Add(_btnService, 0, 2);
            btnGrid.Controls.Add(_btnToggleMute, 1, 2);
            btnGrid.Controls.Add(_btnCopyDiag, 0, 3);
            btnGrid.SetColumnSpan(_btnCopyDiag, 2);
            actionArea.Controls.Add(btnGrid);

            _diagScrollPanel = new Panel();
            _diagScrollPanel.Dock = DockStyle.Fill;
            _diagScrollPanel.AutoScroll = true;
            _diagScrollPanel.Padding = new Padding(12);
            _diagScrollPanel.BackColor = Theme.BgSurface;
            Theme.TryApplyDarkScrollBars(_diagScrollPanel);
            _diagScrollPanel.Resize += delegate
            {
                RenderDiagnosticPanel(_selectedProcess);
            };

            _liveSplit.Panel2.Controls.Add(_diagScrollPanel);
            _liveSplit.Panel2.Controls.Add(actionArea);
            _liveSplit.Panel2.Controls.Add(diagHeader);

            // Gráfica superior (150px para dejar amplio espacio al panel de diagnóstico)
            Panel chartWrapper = new Panel();
            chartWrapper.Dock = DockStyle.Top;
            chartWrapper.Height = 150;
            chartWrapper.Padding = new Padding(0, 0, 0, 8);
            chartWrapper.BackColor = Theme.BgWindow;

            _sparkline = new SparklineChart();
            _sparkline.Dock = DockStyle.Fill;
            _sparkline.DangerThresholdMbPerSec = _settings.DriveThresholdMbPerSec;
            chartWrapper.Controls.Add(_sparkline);

            page.Controls.Add(_liveSplit);
            page.Controls.Add(chartWrapper);

            RenderDiagnosticPanel(null);
            return page;
        }

        private Panel BuildHotspotsTab()
        {
            Panel page = new Panel();
            page.BackColor = Theme.BgSurface;

            Panel topBar = new Panel();
            topBar.Dock = DockStyle.Top;
            topBar.Height = 44;
            topBar.BackColor = Theme.BgSurfaceAlt;
            topBar.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Theme.BorderSubtle))
                {
                    e.Graphics.DrawLine(p, 0, topBar.Height - 1, topBar.Width, topBar.Height - 1);
                }
            };

            Label lblTitle = new Label();
            lblTitle.Text = "Carpetas y archivos con mayor escritura";
            lblTitle.Font = Theme.FontSection;
            lblTitle.ForeColor = Theme.TextPrimary;
            lblTitle.AutoSize = true;
            lblTitle.Location = new Point(12, 13);
            topBar.Controls.Add(lblTitle);

            Label lblSearch = new Label();
            lblSearch.Text = "Filtrar:";
            lblSearch.Font = Theme.FontSmall;
            lblSearch.ForeColor = Theme.TextMuted;
            lblSearch.AutoSize = true;
            lblSearch.Location = new Point(320, 14);
            topBar.Controls.Add(lblSearch);

            _txtHotspotFilter = new TextBox();
            _txtHotspotFilter.BackColor = Theme.BgInput;
            _txtHotspotFilter.ForeColor = Theme.TextPrimary;
            _txtHotspotFilter.BorderStyle = BorderStyle.FixedSingle;
            _txtHotspotFilter.SetBounds(368, 10, 220, 23);
            _txtHotspotFilter.TextChanged += delegate
            {
                RefreshHotspotsList();
            };
            topBar.Controls.Add(_txtHotspotFilter);

            _lblHotspotCount = new Label();
            _lblHotspotCount.Text = "0 carpetas";
            _lblHotspotCount.Font = Theme.FontSmall;
            _lblHotspotCount.ForeColor = Theme.TextSecondary;
            _lblHotspotCount.AutoSize = true;
            _lblHotspotCount.Location = new Point(602, 14);
            topBar.Controls.Add(_lblHotspotCount);

            Button btnOpenFolder = Theme.CreateStyledButton("Abrir carpeta en Explorador", true, Theme.AccentCyan);
            btnOpenFolder.Size = new Size(195, 28);
            btnOpenFolder.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnOpenFolder.Location = new Point(topBar.Width - 207, 8);
            btnOpenFolder.Click += OnOpenSelectedHotspot;
            topBar.Controls.Add(btnOpenFolder);

            _lvHotspots = new ListView();
            Theme.SetupDarkListView(_lvHotspots);
            _lvHotspots.Dock = DockStyle.Fill;
            _lvHotspots.Columns.Add("Carpeta", 360, HorizontalAlignment.Left);
            _lvHotspots.Columns.Add("Categoría", 150, HorizontalAlignment.Left);
            _lvHotspots.Columns.Add("Eventos totales", 104, HorizontalAlignment.Right);
            _lvHotspots.Columns.Add("Eventos/min", 96, HorizontalAlignment.Right);
            _lvHotspots.Columns.Add("Último archivo", 180, HorizontalAlignment.Left);
            _lvHotspots.Columns.Add("Regla asociada", 160, HorizontalAlignment.Left);
            _lvHotspots.Columns.Add("Última actividad", 120, HorizontalAlignment.Center);

            _lvHotspots.DrawColumnHeader += delegate(object s, DrawListViewColumnHeaderEventArgs e)
            {
                Theme.DrawDarkListViewHeader(e);
            };
            _lvHotspots.DrawItem += delegate(object s, DrawListViewItemEventArgs e)
            {
                Theme.DrawDarkListViewItem(e);
            };
            _lvHotspots.DrawSubItem += delegate(object s, DrawListViewSubItemEventArgs e)
            {
                Color? badge = null;
                if (e.ColumnIndex == 1)
                {
                    badge = Theme.ColorForCategory(e.SubItem.Text);
                }
                Theme.DrawDarkListViewSubItem(e, badge);
            };
            _lvHotspots.ColumnClick += OnHotspotColumnClick;
            _lvHotspots.DoubleClick += OnOpenSelectedHotspot;

            page.Controls.Add(_lvHotspots);
            page.Controls.Add(topBar);
            return page;
        }

        private Panel BuildAlertsTab()
        {
            Panel page = new Panel();
            page.BackColor = Theme.BgSurface;

            Panel topBar = new Panel();
            topBar.Dock = DockStyle.Top;
            topBar.Height = 44;
            topBar.BackColor = Theme.BgSurfaceAlt;
            topBar.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Theme.BorderSubtle))
                {
                    e.Graphics.DrawLine(p, 0, topBar.Height - 1, topBar.Width, topBar.Height - 1);
                }
            };

            Label lblTitle = new Label();
            lblTitle.Text = "Historial cronológico de alertas";
            lblTitle.Font = Theme.FontSection;
            lblTitle.ForeColor = Theme.TextPrimary;
            lblTitle.AutoSize = true;
            lblTitle.Location = new Point(12, 13);
            topBar.Controls.Add(lblTitle);

            _lblAlertCount = new Label();
            _lblAlertCount.Text = "0 alertas";
            _lblAlertCount.Font = Theme.FontSmall;
            _lblAlertCount.ForeColor = Theme.TextSecondary;
            _lblAlertCount.AutoSize = true;
            _lblAlertCount.Location = new Point(250, 14);
            topBar.Controls.Add(_lblAlertCount);

            FlowLayoutPanel alertActions = new FlowLayoutPanel();
            alertActions.Dock = DockStyle.Right;
            alertActions.Width = 724;
            alertActions.FlowDirection = FlowDirection.RightToLeft;
            alertActions.WrapContents = false;
            alertActions.BackColor = Color.Transparent;
            alertActions.Padding = new Padding(0, 8, 12, 0);

            Button btnClear = Theme.CreateStyledButton("Limpiar vista", false, Theme.AccentCyan);
            btnClear.Size = new Size(102, 28);
            btnClear.Margin = new Padding(6, 0, 0, 0);
            btnClear.Click += OnClearAlertsClicked;

            Button btnExport = Theme.CreateStyledButton("Exportar reporte", false, Theme.AccentCyan);
            btnExport.Size = new Size(124, 28);
            btnExport.Margin = new Padding(6, 0, 0, 0);
            btnExport.Click += OnExportReport;

            Button btnLogs = Theme.CreateStyledButton("Abrir carpeta de logs", false, Theme.AccentCyan);
            btnLogs.Size = new Size(156, 28);
            btnLogs.Margin = new Padding(6, 0, 0, 0);
            btnLogs.Click += delegate
            {
                OpenLogsFolder();
            };

            Button btnMuteAlert = Theme.CreateStyledButton("Silenciar proceso", false, Theme.AccentAmber);
            btnMuteAlert.Size = new Size(134, 28);
            btnMuteAlert.Margin = new Padding(6, 0, 0, 0);
            btnMuteAlert.Click += OnMuteSelectedAlertProcess;

            Button btnInspect = Theme.CreateStyledButton("Inspeccionar culpable", true, Theme.AccentCyan);
            btnInspect.Size = new Size(156, 28);
            btnInspect.Margin = new Padding(0, 0, 0, 0);
            btnInspect.Click += OnInspectSelectedAlert;

            alertActions.Controls.Add(btnClear);
            alertActions.Controls.Add(btnExport);
            alertActions.Controls.Add(btnLogs);
            alertActions.Controls.Add(btnMuteAlert);
            alertActions.Controls.Add(btnInspect);
            topBar.Controls.Add(alertActions);

            Panel detailBox = new Panel();
            detailBox.Dock = DockStyle.Bottom;
            detailBox.Height = 148;
            detailBox.Padding = new Padding(12, 8, 12, 10);
            detailBox.BackColor = Theme.BgSurfaceAlt;
            detailBox.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Theme.BorderSubtle))
                {
                    e.Graphics.DrawLine(p, 0, 0, detailBox.Width, 0);
                }
            };

            Label lblDetHeader = new Label();
            lblDetHeader.Text = "Detalle de la alerta seleccionada";
            lblDetHeader.Font = Theme.FontSmallBold;
            lblDetHeader.ForeColor = Theme.TextSecondary;
            lblDetHeader.Dock = DockStyle.Top;
            lblDetHeader.Height = 20;

            _txtAlertDetail = new TextBox();
            _txtAlertDetail.Dock = DockStyle.Fill;
            _txtAlertDetail.Multiline = true;
            _txtAlertDetail.ReadOnly = true;
            _txtAlertDetail.ScrollBars = ScrollBars.Vertical;
            _txtAlertDetail.BackColor = Theme.BgInput;
            _txtAlertDetail.ForeColor = Theme.TextPrimary;
            _txtAlertDetail.BorderStyle = BorderStyle.FixedSingle;
            _txtAlertDetail.Font = Theme.FontBody;
            _txtAlertDetail.Text = "Selecciona una alerta de la lista para ver el diagnóstico completo y la carpeta asociada.";

            detailBox.Controls.Add(_txtAlertDetail);
            detailBox.Controls.Add(lblDetHeader);

            _lvAlerts = new ListView();
            Theme.SetupDarkListView(_lvAlerts);
            _lvAlerts.Dock = DockStyle.Fill;
            _lvAlerts.Columns.Add("Hora", 116, HorizontalAlignment.Center);
            _lvAlerts.Columns.Add("Severidad", 88, HorizontalAlignment.Center);
            _lvAlerts.Columns.Add("Proceso", 150, HorizontalAlignment.Left);
            _lvAlerts.Columns.Add("PID", 60, HorizontalAlignment.Right);
            _lvAlerts.Columns.Add("MB/s", 80, HorizontalAlignment.Right);
            _lvAlerts.Columns.Add("Título", 280, HorizontalAlignment.Left);
            _lvAlerts.Columns.Add("Carpeta / Hotspot", 300, HorizontalAlignment.Left);

            _lvAlerts.DrawColumnHeader += delegate(object s, DrawListViewColumnHeaderEventArgs e)
            {
                Theme.DrawDarkListViewHeader(e);
            };
            _lvAlerts.DrawItem += delegate(object s, DrawListViewItemEventArgs e)
            {
                Theme.DrawDarkListViewItem(e);
            };
            _lvAlerts.DrawSubItem += delegate(object s, DrawListViewSubItemEventArgs e)
            {
                Color? badge = null;
                if (e.ColumnIndex == 1 && e.Item.Tag is WriteAlert)
                {
                    badge = Theme.ColorForSeverity(((WriteAlert)e.Item.Tag).Severity);
                }
                Theme.DrawDarkListViewSubItem(e, badge);
            };
            _lvAlerts.SelectedIndexChanged += OnAlertSelected;
            _lvAlerts.DoubleClick += OnInspectSelectedAlert;

            page.Controls.Add(_lvAlerts);
            page.Controls.Add(detailBox);
            page.Controls.Add(topBar);
            return page;
        }

        private Panel BuildKnowledgeBaseTab()
        {
            Panel page = new Panel();
            page.BackColor = Theme.BgWindow;

            Panel topBar = new Panel();
            topBar.Dock = DockStyle.Top;
            topBar.Height = 46;
            topBar.BackColor = Theme.BgSurfaceAlt;
            topBar.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Theme.BorderSubtle))
                {
                    e.Graphics.DrawLine(p, 0, topBar.Height - 1, topBar.Width, topBar.Height - 1);
                }
            };

            Label lblSearch = new Label();
            lblSearch.Text = "Buscar:";
            lblSearch.Font = Theme.FontSmallBold;
            lblSearch.ForeColor = Theme.TextSecondary;
            lblSearch.AutoSize = true;
            lblSearch.Location = new Point(14, 15);
            topBar.Controls.Add(lblSearch);

            _txtKbSearch = new TextBox();
            _txtKbSearch.BackColor = Theme.BgInput;
            _txtKbSearch.ForeColor = Theme.TextPrimary;
            _txtKbSearch.BorderStyle = BorderStyle.FixedSingle;
            _txtKbSearch.SetBounds(68, 11, 250, 23);
            _txtKbSearch.TextChanged += delegate
            {
                PopulateKnowledgeBase();
            };
            topBar.Controls.Add(_txtKbSearch);

            Label lblCat = new Label();
            lblCat.Text = "Categoría:";
            lblCat.Font = Theme.FontSmallBold;
            lblCat.ForeColor = Theme.TextSecondary;
            lblCat.AutoSize = true;
            lblCat.Location = new Point(336, 15);
            topBar.Controls.Add(lblCat);

            _cmbKbCategory = new ComboBox();
            _cmbKbCategory.DropDownStyle = ComboBoxStyle.DropDownList;
            _cmbKbCategory.BackColor = Theme.BgInput;
            _cmbKbCategory.ForeColor = Theme.TextPrimary;
            _cmbKbCategory.FlatStyle = FlatStyle.Flat;
            _cmbKbCategory.SetBounds(406, 11, 210, 23);
            _cmbKbCategory.Items.AddRange(new object[]
            {
                "Todas",
                "NVIDIA",
                "Windows",
                "Navegadores y Electron",
                "Juegos y Drivers",
                "Nube y Desarrollo"
            });
            _cmbKbCategory.SelectedIndex = 0;
            _cmbKbCategory.SelectedIndexChanged += delegate
            {
                PopulateKnowledgeBase();
            };
            topBar.Controls.Add(_cmbKbCategory);

            _lblKbCount = new Label();
            _lblKbCount.Text = "0 reglas";
            _lblKbCount.Font = Theme.FontSmall;
            _lblKbCount.ForeColor = Theme.TextSecondary;
            _lblKbCount.AutoSize = true;
            _lblKbCount.Location = new Point(632, 15);
            topBar.Controls.Add(_lblKbCount);

            SplitContainer split = new SplitContainer();
            split.Dock = DockStyle.Fill;
            split.Orientation = Orientation.Vertical;
            split.SplitterWidth = 8;
            split.BackColor = Theme.BgWindow;
            split.Panel1.BackColor = Theme.BgSurface;
            split.Panel2.BackColor = Theme.BgSurface;

            _lvKb = new ListView();
            Theme.SetupDarkListView(_lvKb);
            _lvKb.Dock = DockStyle.Fill;
            _lvKb.Columns.Add("Culpable conocido", 230, HorizontalAlignment.Left);
            _lvKb.Columns.Add("Categoría", 142, HorizontalAlignment.Left);
            _lvKb.Columns.Add("Severidad", 78, HorizontalAlignment.Center);
            _lvKb.Columns.Add("Tasa típica", 130, HorizontalAlignment.Left);

            _lvKb.DrawColumnHeader += delegate(object s, DrawListViewColumnHeaderEventArgs e)
            {
                Theme.DrawDarkListViewHeader(e);
            };
            _lvKb.DrawItem += delegate(object s, DrawListViewItemEventArgs e)
            {
                Theme.DrawDarkListViewItem(e);
            };
            _lvKb.DrawSubItem += delegate(object s, DrawListViewSubItemEventArgs e)
            {
                Color? badge = null;
                if (e.ColumnIndex == 1)
                {
                    badge = Theme.ColorForCategory(e.SubItem.Text);
                }
                else if (e.ColumnIndex == 2)
                {
                    badge = Theme.ColorForSeverityText(e.SubItem.Text);
                }
                Theme.DrawDarkListViewSubItem(e, badge);
            };
            _lvKb.SelectedIndexChanged += OnKbRuleSelected;
            split.Panel1.Controls.Add(_lvKb);

            _kbDetailPanel = new Panel();
            _kbDetailPanel.Dock = DockStyle.Fill;
            _kbDetailPanel.AutoScroll = true;
            _kbDetailPanel.Padding = new Padding(16);
            _kbDetailPanel.BackColor = Theme.BgSurface;
            Theme.TryApplyDarkScrollBars(_kbDetailPanel);
            _kbDetailPanel.Resize += delegate
            {
                if (_lvKb.SelectedItems.Count > 0 && _lvKb.SelectedItems[0].Tag is CulpritRule)
                {
                    RenderRuleDetail((CulpritRule)_lvKb.SelectedItems[0].Tag);
                }
            };
            split.Panel2.Controls.Add(_kbDetailPanel);

            // Ajustar splitter de manera segura al mostrarse
            split.HandleCreated += delegate
            {
                try
                {
                    if (split.Width > 500)
                    {
                        split.SplitterDistance = (int)(split.Width * 0.48);
                    }
                }
                catch
                {
                    // Ignorar si no cumple mínimos durante el layout inicial
                }
            };

            page.Controls.Add(split);
            page.Controls.Add(topBar);
            return page;
        }

        private Panel BuildStatusBar()
        {
            Panel bar = new Panel();
            bar.Dock = DockStyle.Bottom;
            bar.Height = 28;
            bar.BackColor = Theme.BgHeader;
            bar.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Theme.BorderSubtle))
                {
                    e.Graphics.DrawLine(p, 0, 0, bar.Width, 0);
                }
            };

            _lblStatusMessage = new Label();
            _lblStatusMessage.Text = "Listo. Supervisando escritura en disco del sistema.";
            _lblStatusMessage.Font = Theme.FontSmall;
            _lblStatusMessage.ForeColor = Theme.TextSecondary;
            _lblStatusMessage.AutoEllipsis = true;
            _lblStatusMessage.TextAlign = ContentAlignment.MiddleLeft;
            _lblStatusMessage.Dock = DockStyle.Fill;
            _lblStatusMessage.Padding = new Padding(14, 0, 10, 0);

            _lblStatusMeta = new Label();
            _lblStatusMeta.Text = "Última actualización: --:--:--";
            _lblStatusMeta.Font = Theme.FontSmall;
            _lblStatusMeta.ForeColor = Theme.TextMuted;
            _lblStatusMeta.TextAlign = ContentAlignment.MiddleRight;
            _lblStatusMeta.Dock = DockStyle.Right;
            _lblStatusMeta.Width = 420;
            _lblStatusMeta.Padding = new Padding(0, 0, 14, 0);

            bar.Controls.Add(_lblStatusMessage);
            bar.Controls.Add(_lblStatusMeta);
            return bar;
        }

        private void SetupTrayIcon()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Renderer = new DarkToolStripRenderer();
            menu.BackColor = Theme.BgSurface;
            menu.ForeColor = Theme.TextPrimary;

            ToolStripMenuItem showItem = new ToolStripMenuItem("Mostrar DiskWriteGuard");
            showItem.Click += delegate
            {
                RestoreFromTray();
            };

            _trayToggleItem = new ToolStripMenuItem("Pausar monitoreo");
            _trayToggleItem.Click += OnToggleMonitor;

            ToolStripMenuItem exportItem = new ToolStripMenuItem("Exportar reporte");
            exportItem.Click += OnExportReport;

            ToolStripMenuItem logsItem = new ToolStripMenuItem("Abrir carpeta de logs");
            logsItem.Click += delegate
            {
                OpenLogsFolder();
            };

            _trayAutoStartItem = new ToolStripMenuItem("Iniciar con Windows");
            _trayAutoStartItem.Checked = _settings.AutoStartWithWindows;
            _trayAutoStartItem.Click += OnToggleAutoStartFromTray;

            ToolStripMenuItem exitItem = new ToolStripMenuItem("Salir");
            exitItem.Click += delegate
            {
                _isExiting = true;
                this.Close();
            };

            menu.Items.Add(showItem);
            menu.Items.Add(_trayToggleItem);
            menu.Items.Add(exportItem);
            menu.Items.Add(logsItem);
            menu.Items.Add(_trayAutoStartItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(exitItem);

            _trayIcon = new NotifyIcon();
            _trayIcon.Icon = _iconGreen;
            _trayIcon.Text = "DiskWriteGuard — Monitoreando SSD";
            _trayIcon.ContextMenuStrip = menu;
            _trayIcon.Visible = true;
            _trayIcon.DoubleClick += delegate
            {
                RestoreFromTray();
            };
            _trayIcon.BalloonTipClicked += delegate
            {
                RestoreFromTray();
                if (!string.IsNullOrEmpty(_lastBalloonCulprit))
                {
                    SwitchTab(0);
                    SelectProcessByName(_lastBalloonCulprit);
                }
            };
        }

        private void OnFormShown(object sender, EventArgs e)
        {
            AdjustLiveSplitter();
            if (!_demoMode && !_monitor.IsRunning)
            {
                try
                {
                    _monitor.Start();
                    SetStatusMessage("Monitoreo en vivo iniciado.", Theme.AccentGreen);
                }
                catch (Exception ex)
                {
                    SetStatusMessage("No se pudo iniciar el hilo de monitoreo: " + ex.Message, Theme.AccentRed);
                }
            }
        }

        private void OnFormResize(object sender, EventArgs e)
        {
            if (this.WindowState == FormWindowState.Minimized && !_isExiting)
            {
                HideToTray();
                return;
            }
            AdjustLiveSplitter();
        }

        private void AdjustLiveSplitter()
        {
            if (_liveSplit == null || _liveSplit.Width < 400)
            {
                return;
            }
            try
            {
                int desired = (int)(_liveSplit.Width * 0.58);
                int min1 = 420;
                int min2 = 340;
                if (_liveSplit.Width < min1 + min2 + 20)
                {
                    min1 = Math.Max(200, _liveSplit.Width / 2 - 40);
                    min2 = Math.Max(200, _liveSplit.Width / 2 - 40);
                }
                _liveSplit.Panel1MinSize = min1;
                _liveSplit.Panel2MinSize = min2;
                int max = _liveSplit.Width - _liveSplit.Panel2MinSize - _liveSplit.SplitterWidth;
                _liveSplit.SplitterDistance = Math.Max(min1, Math.Min(max, desired));
                FitProcessColumns();
            }
            catch
            {
                // Ignorar mientras WinForms completa el layout
            }
        }

        private void FitProcessColumns()
        {
            if (_lvProcesses == null || _lvProcesses.Columns.Count < 8 || !_lvProcesses.IsHandleCreated)
            {
                return;
            }
            try
            {
                int avail = _lvProcesses.ClientSize.Width;
                if (avail <= 300)
                {
                    return;
                }
                int fixedCols = 58 + 144 + 60 + 56 + 60 + 48 + 86; // PID, Categoría, MB/s, Pico, Sesión, IOPS, Estado = 512
                int procWidth = Math.Max(120, avail - fixedCols - 2);
                _lvProcesses.Columns[0].Width = procWidth;
                _lvProcesses.Columns[1].Width = 58;
                _lvProcesses.Columns[2].Width = 144;
                _lvProcesses.Columns[3].Width = 60;
                _lvProcesses.Columns[4].Width = 56;
                _lvProcesses.Columns[5].Width = 60;
                _lvProcesses.Columns[6].Width = 48;
                _lvProcesses.Columns[7].Width = Math.Max(82, avail - (procWidth + 58 + 144 + 60 + 56 + 60 + 48));
            }
            catch
            {
                // Ignorar durante cambios de tamaño intermedios
            }
        }

        private void HideToTray()
        {
            this.Hide();
            if (!_trayHintShown && _trayIcon != null)
            {
                _trayHintShown = true;
                _trayIcon.ShowBalloonTip(
                    3000,
                    "DiskWriteGuard sigue activo",
                    "La supervisión de escritura en SSD continúa en segundo plano desde la bandeja del sistema.",
                    ToolTipIcon.Info);
            }
        }

        private void RestoreFromTray()
        {
            _startHiddenPending = false;
            this.ShowInTaskbar = true;
            this.Show();
            if (this.WindowState == FormWindowState.Minimized)
            {
                this.WindowState = FormWindowState.Normal;
            }
            this.Activate();
            this.BringToFront();
            AdjustLiveSplitter();
        }

        private void OnToggleAutoStartFromTray(object sender, EventArgs e)
        {
            bool enable = !_settings.AutoStartWithWindows;
            ActionResult regRes = ActionExecutor.SetAutoStart(enable, _settings.StartMinimizedToTray, Application.ExecutablePath);
            if (regRes != null && regRes.Success)
            {
                _settings.AutoStartWithWindows = enable;
                if (_trayAutoStartItem != null)
                {
                    _trayAutoStartItem.Checked = enable;
                }
                ActionResult saveRes = SettingsStore.SaveDefault(_settings);
                string msg = enable
                    ? "Auto-inicio con Windows activado."
                    : "Auto-inicio con Windows desactivado.";
                if (saveRes != null && !saveRes.Success)
                {
                    SetStatusMessage(msg + " (Error guardando ajustes: " + saveRes.Message + ")", Theme.AccentAmber);
                }
                else
                {
                    SetStatusMessage(msg, Theme.AccentGreen);
                }
                LogUserAction("AutoInicio", msg);
                if (_trayIcon != null)
                {
                    _trayIcon.ShowBalloonTip(2500, "DiskWriteGuard", msg, ToolTipIcon.Info);
                }
            }
            else
            {
                string err = regRes != null ? regRes.Message : "No se pudo actualizar el inicio con Windows.";
                LogUserAction("AutoInicioError", err);
                SetStatusMessage(err, Theme.AccentRed);
                if (_trayIcon != null)
                {
                    _trayIcon.ShowBalloonTip(3500, "Error de auto-inicio", err, ToolTipIcon.Warning);
                }
            }
        }

        private void LogUserAction(string action, string details)
        {
            if (_monitor != null && _monitor.Logger != null && _settings != null && _settings.EnablePersistentLogging)
            {
                try
                {
                    _monitor.Logger.LogAppEvent("AccionUsuario", string.Format("{0}: {1}", action, details ?? string.Empty));
                }
                catch
                {
                    // No interrumpir la UI si falla el log
                }
            }
        }

        private void OpenLogsFolder()
        {
            string dir = _monitor != null && _monitor.Logger != null
                ? _monitor.Logger.LogDirectory
                : IncidentLogger.GetDefaultLogDirectory();
            try
            {
                if (_monitor != null && _monitor.Logger != null)
                {
                    _monitor.Logger.EnsureDirectory();
                }
                else if (!Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
            }
            catch
            {
                // Dejar que ActionExecutor informe el error si aplica
            }
            ShowActionResult(ActionExecutor.OpenFolder(dir));
        }

        private void UpdateAlertsTabLabel()
        {
            if (_tabButtons == null || _tabButtons.Length < 4)
            {
                return;
            }
            int total = CountVisibleAlerts();
            int unread = _monitor != null ? _monitor.UnreadAlertCount : 0;
            if (unread > 0)
            {
                _tabButtons[2].Text = string.Format("Alertas ({0} · {1} nuevas)", total, unread);
            }
            else
            {
                _tabButtons[2].Text = string.Format("Alertas ({0})", total);
            }
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            try
            {
                _monitor.SnapshotUpdated -= OnMonitorSnapshotUpdated;
                _monitor.AlertTriggered -= OnMonitorAlertTriggered;
                _monitor.Stop();
            }
            catch
            {
                // Ignorar durante el cierre
            }

            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }
            if (_iconGreen != null) { _iconGreen.Dispose(); _iconGreen = null; }
            if (_iconAmber != null) { _iconAmber.Dispose(); _iconAmber = null; }
            if (_iconRed != null) { _iconRed.Dispose(); _iconRed = null; }
            if (_toolTip != null) { _toolTip.Dispose(); _toolTip = null; }
        }

        // === Eventos del motor ===
        private void OnMonitorSnapshotUpdated(MonitorSnapshot snapshot)
        {
            if (this.IsDisposed || !this.IsHandleCreated)
            {
                return;
            }
            try
            {
                this.BeginInvoke(new Action(delegate
                {
                    if (!this.IsDisposed)
                    {
                        ApplySnapshot(snapshot);
                    }
                }));
            }
            catch
            {
                // Ventana cerrándose
            }
        }

        private void OnMonitorAlertTriggered(WriteAlert alert)
        {
            if (this.IsDisposed || !this.IsHandleCreated || alert == null)
            {
                return;
            }
            try
            {
                this.BeginInvoke(new Action(delegate
                {
                    if (this.IsDisposed)
                    {
                        return;
                    }
                    _lastBalloonCulprit = alert.ProcessName;
                    SetStatusMessage(string.Format("ALERTA [{0}]: {1}", Theme.LabelForSeverity(alert.Severity), alert.Title), Theme.ColorForSeverity(alert.Severity));

                    bool allowPopup = !_settings.NotifyOnlyHighAndCritical ||
                        alert.Severity == AlertSeverity.Alto ||
                        alert.Severity == AlertSeverity.Critico;

                    if (allowPopup && _settings.EnableTrayNotifications && _trayIcon != null && !_demoMode)
                    {
                        ToolTipIcon icon = alert.Severity == AlertSeverity.Critico || alert.Severity == AlertSeverity.Alto
                            ? ToolTipIcon.Warning
                            : ToolTipIcon.Info;
                        string tipBody = alert.Message ?? alert.Title;
                        if (tipBody.Length > 220)
                        {
                            tipBody = tipBody.Substring(0, 217) + "...";
                        }
                        _trayIcon.ShowBalloonTip(5000, alert.Title, tipBody, icon);
                    }

                    if (allowPopup && _settings.EnableSoundAlert && alert.Severity == AlertSeverity.Critico && !_demoMode)
                    {
                        try
                        {
                            SystemSounds.Exclamation.Play();
                        }
                        catch
                        {
                            // Ignorar si no hay dispositivo de audio
                        }
                    }
                }));
            }
            catch
            {
                // Ignorar durante cierre
            }
        }

        // === Modo Demo para capturas ===
        public void PrepareDemoMode()
        {
            _demoMode = true;
            _sparkline.IsDemoData = true;

            try
            {
                _monitor.PollOnce();
            }
            catch
            {
                // Ignorar en entornos restringidos
            }

            string nvidiaTemp = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NVIDIA\\Temp");
            _monitor.TriggerSyntheticAlert("NVIDIA Share", 28.5, nvidiaTemp);

            // Serie realista de 120s que muestra línea base baja seguida de pico sostenido NVIDIA Share
            _demoDriveHistory = new List<double>();
            _demoTopHistory = new List<double>();
            Random rng = new Random(42);
            for (int i = 0; i < 120; i++)
            {
                double baseDrive = 1.4 + rng.NextDouble() * 2.2;
                double baseTop = 0.6 + rng.NextDouble() * 1.1;
                if (i >= 52 && i < 70)
                {
                    double ramp = (i - 52) / 18.0;
                    baseDrive += ramp * 14.0 + rng.NextDouble() * 2.0;
                    baseTop += ramp * 12.0 + rng.NextDouble() * 1.2;
                }
                else if (i >= 70 && i < 82)
                {
                    baseDrive = 11.0 + rng.NextDouble() * 4.0;
                    baseTop = 8.0 + rng.NextDouble() * 2.5;
                }
                else if (i >= 82)
                {
                    double wave = Math.Sin((i - 82) * 0.42) * 2.8;
                    baseDrive = 30.8 + wave + rng.NextDouble() * 2.6;
                    baseTop = 27.6 + wave * 0.9 + rng.NextDouble() * 1.4;
                }
                _demoDriveHistory.Add(Math.Round(baseDrive, 2));
                _demoTopHistory.Add(Math.Round(Math.Min(baseDrive, baseTop), 2));
            }

            MonitorSnapshot snap = _monitor.GetLatestSnapshot();
            if (snap != null)
            {
                if (snap.DriveStats != null && snap.DriveStats.TotalWriteBytesPerSec < 20.0 * 1024.0 * 1024.0)
                {
                    double demoBytes = 32.4 * 1024.0 * 1024.0;
                    snap.DriveStats.TotalWriteBytesPerSec = demoBytes;
                    snap.DriveStats.PeakWriteBytesPerSec = Math.Max(snap.DriveStats.PeakWriteBytesPerSec, 35.8 * 1024.0 * 1024.0);
                    snap.DriveStats.WriteOpsPerSec = Math.Max(snap.DriveStats.WriteOpsPerSec, 412.0);
                    snap.DriveStats.ProjectedGbPerHour = (demoBytes * 3600.0) / (1024.0 * 1024.0 * 1024.0);
                    snap.DriveStats.ProjectedTbPerDay = (snap.DriveStats.ProjectedGbPerHour * 24.0) / 1024.0;
                    snap.DriveStats.SessionTotalWriteBytes = Math.Max(snap.DriveStats.SessionTotalWriteBytes, (long)(1.48 * 1024.0 * 1024.0 * 1024.0));
                }
                ApplySnapshot(snap);
            }

            SelectProcessByName("NVIDIA Share");
            SetStatusMessage("Vista de demostración cargada con alerta sintética de NVIDIA Share (28.5 MB/s).", Theme.AccentAmber);
            AdjustLiveSplitter();
        }

        public void SelectProcessByName(string processName)
        {
            if (string.IsNullOrEmpty(processName) || _lvProcesses == null)
            {
                return;
            }
            for (int i = 0; i < _lvProcesses.Items.Count; i++)
            {
                ListViewItem item = _lvProcesses.Items[i];
                ProcessWriteInfo p = item.Tag as ProcessWriteInfo;
                if (p != null && p.ProcessName != null && p.ProcessName.IndexOf(processName, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    _lvProcesses.SelectedItems.Clear();
                    item.Selected = true;
                    item.Focused = true;
                    item.EnsureVisible();
                    _selectedProcessKey = BuildProcessKey(p);
                    _selectedProcess = p;
                    RenderDiagnosticPanel(p);
                    UpdateActionButtonsState(p);
                    return;
                }
            }
        }

        // === Actualización de UI ===
        private void ApplySnapshot(MonitorSnapshot snapshot)
        {
            if (snapshot == null)
            {
                return;
            }
            _latestSnapshot = snapshot;

            DriveWriteStats ds = snapshot.DriveStats ?? new DriveWriteStats();
            string driveName = string.IsNullOrEmpty(ds.DriveName) ? "C:" : ds.DriveName.TrimEnd('\\');
            double curMb = ds.TotalWriteBytesPerSec / (1024.0 * 1024.0);
            double peakMb = ds.PeakWriteBytesPerSec / (1024.0 * 1024.0);
            double gbPerHour = ds.ProjectedGbPerHour;
            double tbPerDay = ds.ProjectedTbPerDay;

            // KPI 1: Escritura actual
            Color rateColor = curMb >= _settings.DriveThresholdMbPerSec
                ? Theme.AccentRed
                : (curMb >= _settings.DriveThresholdMbPerSec * 0.5 ? Theme.AccentAmber : Theme.AccentCyan);
            _kpiWriteRate.SetContent(
                string.Format("ESCRITURA DISCO WINDOWS ({0})", driveName),
                string.Format("{0:0.00} MB/s", curMb),
                string.Format("Pico: {0:0.00} MB/s  |  {1:0} IOPS{2}", peakMb, ds.WriteOpsPerSec, ds.UsingFallbackAggregation ? "  (agreg.)" : string.Empty),
                rateColor,
                -1.0);

            // KPI 2: Desgaste proyectado
            Color wearColor = Theme.ColorForWearRate(gbPerHour);
            string wearLevel = gbPerHour >= 20.0 ? "Crítico" : (gbPerHour >= 5.0 ? "Moderado" : "Saludable");
            _kpiWear.SetContent(
                "DESGASTE SSD PROYECTADO",
                string.Format("{0:0.00} GB/h", gbPerHour),
                string.Format("{0:0.00} TB/día  |  Nivel {1}", tbPerDay, wearLevel),
                wearColor,
                -1.0);

            // KPI 3: Escrito en sesión y espacio libre
            double usedRatio = 0.0;
            string freeText;
            if (ds.TotalBytes > 0)
            {
                long usedBytes = Math.Max(0, ds.TotalBytes - ds.FreeBytes);
                usedRatio = (double)usedBytes / ds.TotalBytes;
                freeText = string.Format("Libre en {0}  {1} / {2}", driveName, Theme.FormatBytes(ds.FreeBytes), Theme.FormatBytes(ds.TotalBytes));
            }
            else
            {
                freeText = string.Format("Disco {0} sin datos de capacidad", driveName);
            }
            _kpiSession.SetContent(
                "ESCRITO EN SESIÓN",
                Theme.FormatBytes(ds.SessionTotalWriteBytes),
                freeText,
                Theme.AccentPurple,
                usedRatio);

            // KPI 4: Estado y alertas
            int activeAlerts = snapshot.ActiveAlertCount;
            int activeCulprits = snapshot.KnownCulpritActiveCount;
            Color alertColor = activeAlerts > 0 ? Theme.AccentRed : (activeCulprits > 0 ? Theme.AccentAmber : Theme.AccentGreen);
            string alertTitle = activeAlerts == 1 ? "1 alerta activa" : string.Format("{0} alertas activas", activeAlerts);
            string culpritSub = activeCulprits == 1 ? "1 culpable conocido activo" : string.Format("{0} culpables conocidos activos", activeCulprits);
            _kpiAlerts.SetContent("ESTADO Y ALERTAS", alertTitle, culpritSub, alertColor, -1.0);

            // Estado global, icono de ventana e icono de bandeja
            UpdateStatusIndicators(activeAlerts, activeCulprits, curMb);

            // Gráfica
            List<double> driveHist = _demoMode && _demoDriveHistory != null ? _demoDriveHistory : _monitor.GetDriveHistoryMbPerSec();
            List<double> topHist = _demoMode && _demoTopHistory != null ? _demoTopHistory : _monitor.GetTopProcessHistoryMbPerSec();
            _sparkline.TopProcessLabel = GetTopProcessLabel(snapshot);
            _sparkline.SetData(driveHist, topHist, _settings.DriveThresholdMbPerSec);

            // Tablas
            RefreshProcessList();
            RefreshHotspotsList();
            RefreshAlertsList();

            // Contadores en pestañas
            if (_tabButtons != null && _tabButtons.Length == 4)
            {
                _tabButtons[1].Text = string.Format("Carpetas Calientes ({0})", snapshot.Hotspots != null ? snapshot.Hotspots.Count : 0);
                UpdateAlertsTabLabel();
            }

            // Metadatos barra inferior
            string modeLabel = _demoMode ? "DEMO" : (ds.UsingFallbackAggregation ? "Agregado por proceso" : "Contador de disco Windows");
            _lblStatusMeta.Text = string.Format(
                "Última muestra: {0:HH:mm:ss}  |  BD: {1} reglas  |  {2}",
                snapshot.TimestampUtc.ToLocalTime(),
                _db.Rules != null ? _db.Rules.Count : 0,
                modeLabel);
        }

        private string GetTopProcessLabel(MonitorSnapshot snapshot)
        {
            if (snapshot.Processes != null && snapshot.Processes.Count > 0)
            {
                ProcessWriteInfo top = null;
                for (int i = 0; i < snapshot.Processes.Count; i++)
                {
                    ProcessWriteInfo p = snapshot.Processes[i];
                    if (top == null || p.WriteBytesPerSec > top.WriteBytesPerSec)
                    {
                        top = p;
                    }
                }
                if (top != null && top.WriteBytesPerSec > 0)
                {
                    return string.Format("Líder ({0})", top.ProcessName);
                }
            }
            return "Proceso líder";
        }

        private void UpdateStatusIndicators(int activeAlerts, int activeCulprits, double curMb)
        {
            Icon desiredIcon = _iconGreen;
            if (_demoMode)
            {
                _statusBadgeText = "VISTA DEMO";
                _statusBadgeColor = Theme.AccentAmber;
                desiredIcon = _iconRed;
            }
            else if (!_monitor.IsRunning)
            {
                _statusBadgeText = "PAUSADO";
                _statusBadgeColor = Theme.TextSecondary;
                desiredIcon = _iconAmber;
            }
            else if (activeAlerts > 0 || curMb >= _settings.DriveThresholdMbPerSec)
            {
                _statusBadgeText = "ALERTA ACTIVA";
                _statusBadgeColor = Theme.AccentRed;
                desiredIcon = _iconRed;
            }
            else if (activeCulprits > 0)
            {
                _statusBadgeText = "VIGILANCIA ALTA";
                _statusBadgeColor = Theme.AccentAmber;
                desiredIcon = _iconAmber;
            }
            else
            {
                _statusBadgeText = "MONITOREANDO";
                _statusBadgeColor = Theme.AccentGreen;
                desiredIcon = _iconGreen;
            }

            if (_headerBadgePanel != null)
            {
                _headerBadgePanel.Invalidate();
            }
            if (_trayIcon != null && desiredIcon != null)
            {
                _trayIcon.Icon = desiredIcon;
                int unread = _monitor != null ? _monitor.UnreadAlertCount : 0;
                string tooltip = unread > 0
                    ? string.Format("DiskWriteGuard: {0:0.0} MB/s | {1} nuevas", curMb, unread)
                    : string.Format("DiskWriteGuard: {0:0.0} MB/s | {1} alertas", curMb, activeAlerts);
                if (tooltip.Length > 63)
                {
                    tooltip = tooltip.Substring(0, 63);
                }
                _trayIcon.Text = tooltip;
            }
            if (desiredIcon != null && this.Icon != desiredIcon)
            {
                this.Icon = desiredIcon;
            }
        }

        private static string BuildProcessKey(ProcessWriteInfo p)
        {
            return string.Format("{0}:{1}", p.Pid, p.ProcessName ?? string.Empty);
        }

        private void RefreshProcessList()
        {
            if (_latestSnapshot == null || _latestSnapshot.Processes == null)
            {
                return;
            }

            string filter = (_txtProcessFilter.Text ?? string.Empty).Trim().ToLowerInvariant();
            bool activeOnly = _chkActiveOnly.Checked;

            List<ProcessWriteInfo> filtered = new List<ProcessWriteInfo>();
            for (int i = 0; i < _latestSnapshot.Processes.Count; i++)
            {
                ProcessWriteInfo p = _latestSnapshot.Processes[i];
                if (p == null)
                {
                    continue;
                }
                if (activeOnly && !p.IsAlerting && p.WriteBytesPerSec < 1024.0 && p.MatchedRule == null)
                {
                    continue;
                }
                if (filter.Length > 0)
                {
                    string cat = p.MatchedRule != null ? (p.MatchedRule.Category ?? string.Empty) : string.Empty;
                    string name = p.ProcessName ?? string.Empty;
                    string pidText = p.Pid.ToString();
                    if (name.ToLowerInvariant().IndexOf(filter) < 0 &&
                        cat.ToLowerInvariant().IndexOf(filter) < 0 &&
                        pidText.IndexOf(filter) < 0)
                    {
                        continue;
                    }
                }
                filtered.Add(p);
            }

            filtered.Sort(CompareProcesses);

            _processByKey.Clear();
            _lvProcesses.BeginUpdate();
            try
            {
                _lvProcesses.Items.Clear();
                int reselectIndex = -1;

                for (int i = 0; i < filtered.Count; i++)
                {
                    ProcessWriteInfo p = filtered[i];
                    string key = BuildProcessKey(p);
                    _processByKey[key] = p;

                    string category = p.MatchedRule != null ? p.MatchedRule.Category : "General";
                    double mbCur = p.WriteBytesPerSec / (1024.0 * 1024.0);
                    double mbPeak = p.PeakWriteBytesPerSec / (1024.0 * 1024.0);
                    double mbSession = p.SessionTotalWriteBytes / (1024.0 * 1024.0);
                    string state = p.IsIgnored ? "Silenciado" : (p.IsAlerting ? "ALERTA" : (p.MatchedRule != null ? "Conocido" : "Normal"));

                    ListViewItem item = new ListViewItem(p.ProcessName ?? "Desconocido");
                    item.SubItems.Add(p.Pid.ToString());
                    item.SubItems.Add(category);
                    item.SubItems.Add(string.Format("{0:0.00}", mbCur));
                    item.SubItems.Add(string.Format("{0:0.00}", mbPeak));
                    item.SubItems.Add(string.Format("{0:0.0}", mbSession));
                    item.SubItems.Add(string.Format("{0:0}", p.WriteOpsPerSec));
                    item.SubItems.Add(state);
                    item.Tag = p;

                    if (p.IsIgnored)
                    {
                        item.ForeColor = Theme.TextSecondary;
                    }
                    else if (p.IsAlerting)
                    {
                        item.ForeColor = Theme.AccentRed;
                    }
                    else if (mbCur >= _settings.ProcessThresholdMbPerSec)
                    {
                        item.ForeColor = Theme.AccentAmber;
                    }
                    else
                    {
                        item.ForeColor = Theme.TextPrimary;
                    }

                    if (!string.IsNullOrEmpty(_selectedProcessKey) && string.Equals(_selectedProcessKey, key, StringComparison.OrdinalIgnoreCase))
                    {
                        reselectIndex = i;
                    }

                    _lvProcesses.Items.Add(item);
                }

                if (reselectIndex >= 0 && reselectIndex < _lvProcesses.Items.Count)
                {
                    _lvProcesses.Items[reselectIndex].Selected = true;
                    _selectedProcess = filtered[reselectIndex];
                    RenderDiagnosticPanel(_selectedProcess);
                    UpdateActionButtonsState(_selectedProcess);
                }
                else if (_lvProcesses.Items.Count > 0 && _selectedProcess == null)
                {
                    _lvProcesses.Items[0].Selected = true;
                    _selectedProcess = filtered[0];
                    _selectedProcessKey = BuildProcessKey(_selectedProcess);
                    RenderDiagnosticPanel(_selectedProcess);
                    UpdateActionButtonsState(_selectedProcess);
                }
                else if (_selectedProcess != null && reselectIndex < 0)
                {
                    RenderDiagnosticPanel(_selectedProcess);
                    UpdateActionButtonsState(_selectedProcess);
                }
            }
            finally
            {
                _lvProcesses.EndUpdate();
            }
        }

        private int CompareProcesses(ProcessWriteInfo a, ProcessWriteInfo b)
        {
            int cmp = 0;
            switch (_processSortColumn)
            {
                case 0:
                    cmp = string.Compare(a.ProcessName ?? string.Empty, b.ProcessName ?? string.Empty, StringComparison.OrdinalIgnoreCase);
                    break;
                case 1:
                    cmp = a.Pid.CompareTo(b.Pid);
                    break;
                case 2:
                    string ca = a.MatchedRule != null ? (a.MatchedRule.Category ?? string.Empty) : "General";
                    string cb = b.MatchedRule != null ? (b.MatchedRule.Category ?? string.Empty) : "General";
                    cmp = string.Compare(ca, cb, StringComparison.OrdinalIgnoreCase);
                    break;
                case 3:
                    cmp = a.WriteBytesPerSec.CompareTo(b.WriteBytesPerSec);
                    break;
                case 4:
                    cmp = a.PeakWriteBytesPerSec.CompareTo(b.PeakWriteBytesPerSec);
                    break;
                case 5:
                    cmp = a.SessionTotalWriteBytes.CompareTo(b.SessionTotalWriteBytes);
                    break;
                case 6:
                    cmp = a.WriteOpsPerSec.CompareTo(b.WriteOpsPerSec);
                    break;
                case 7:
                    int sa = a.IsAlerting ? 2 : (a.MatchedRule != null ? 1 : 0);
                    int sb = b.IsAlerting ? 2 : (b.MatchedRule != null ? 1 : 0);
                    cmp = sa.CompareTo(sb);
                    break;
                default:
                    cmp = a.WriteBytesPerSec.CompareTo(b.WriteBytesPerSec);
                    break;
            }
            if (cmp == 0)
            {
                cmp = a.PeakWriteBytesPerSec.CompareTo(b.PeakWriteBytesPerSec);
            }
            if (cmp == 0)
            {
                cmp = a.SessionTotalWriteBytes.CompareTo(b.SessionTotalWriteBytes);
            }
            if (cmp == 0)
            {
                cmp = a.WriteOpsPerSec.CompareTo(b.WriteOpsPerSec);
            }
            return _processSortAsc ? cmp : -cmp;
        }

        private void OnDrawProcessSubItem(object sender, DrawListViewSubItemEventArgs e)
        {
            ProcessWriteInfo p = e.Item.Tag as ProcessWriteInfo;
            Color? badge = null;
            if (e.ColumnIndex == 2 && p != null && p.MatchedRule != null)
            {
                badge = Theme.ColorForCategory(p.MatchedRule.Category);
            }
            else if (e.ColumnIndex == 7 && p != null)
            {
                if (p.IsIgnored)
                {
                    badge = Color.FromArgb(148, 163, 184);
                }
                else if (p.IsAlerting)
                {
                    badge = Theme.AccentRed;
                }
                else if (p.MatchedRule != null)
                {
                    badge = Theme.AccentAmber;
                }
                else
                {
                    badge = Theme.AccentGreen;
                }
            }
            Theme.DrawDarkListViewSubItem(e, badge);
        }

        private void OnProcessColumnClick(object sender, ColumnClickEventArgs e)
        {
            if (_processSortColumn == e.Column)
            {
                _processSortAsc = !_processSortAsc;
            }
            else
            {
                _processSortColumn = e.Column;
                _processSortAsc = (e.Column == 0 || e.Column == 2);
            }
            RefreshProcessList();
        }

        private void OnProcessSelected(object sender, EventArgs e)
        {
            if (_lvProcesses.SelectedItems.Count == 0)
            {
                return;
            }
            ProcessWriteInfo p = _lvProcesses.SelectedItems[0].Tag as ProcessWriteInfo;
            if (p != null)
            {
                _selectedProcess = p;
                _selectedProcessKey = BuildProcessKey(p);
                RenderDiagnosticPanel(p);
                UpdateActionButtonsState(p);
            }
        }

        private void UpdateActionButtonsState(ProcessWriteInfo p)
        {
            bool hasProc = p != null;
            _btnOpenLocation.Enabled = hasProc;
            _btnOpenHotspot.Enabled = hasProc && !string.IsNullOrEmpty(p.ActiveHotspotPath);
            _btnLowerPriority.Enabled = hasProc && p.Pid > 4;
            _btnTerminate.Enabled = hasProc && p.Pid > 4;
            _btnCopyDiag.Enabled = hasProc;
            if (_btnToggleMute != null)
            {
                _btnToggleMute.Enabled = hasProc && !string.IsNullOrEmpty(p.ProcessName);
                if (hasProc && p.IsIgnored)
                {
                    _btnToggleMute.Text = "Reactivar alertas";
                    _btnToggleMute.ForeColor = Theme.AccentGreen;
                    _btnToggleMute.FlatAppearance.BorderColor = Color.FromArgb(130, Theme.AccentGreen.R, Theme.AccentGreen.G, Theme.AccentGreen.B);
                }
                else
                {
                    _btnToggleMute.Text = "Silenciar alertas";
                    _btnToggleMute.ForeColor = Theme.AccentAmber;
                    _btnToggleMute.FlatAppearance.BorderColor = Color.FromArgb(130, Theme.AccentAmber.R, Theme.AccentAmber.G, Theme.AccentAmber.B);
                }
            }
            if (hasProc && p.MatchedRule != null && !string.IsNullOrEmpty(p.MatchedRule.ServiceName))
            {
                _btnService.Text = string.Format("Servicio: {0}", p.MatchedRule.ServiceName);
                _btnService.Enabled = true;
            }
            else
            {
                _btnService.Text = "Consola de servicios";
                _btnService.Enabled = true;
            }
        }

        private void RenderDiagnosticPanel(ProcessWriteInfo p)
        {
            if (_diagScrollPanel.IsHandleCreated)
            {
                _diagScrollPanel.AutoScrollPosition = new Point(0, 0);
            }
            _diagScrollPanel.SuspendLayout();
            try
            {
                _diagScrollPanel.Controls.Clear();
                int width = Math.Max(220, _diagScrollPanel.ClientSize.Width - 26);
                int y = 0;

                if (p == null)
                {
                    Label empty = new Label();
                    empty.Text = "Selecciona un proceso de la tabla para ver su diagnóstico técnico, carpeta activa, causa raíz y acciones inmediatas.";
                    empty.Font = Theme.FontBody;
                    empty.ForeColor = Theme.TextMuted;
                    empty.SetBounds(4, 14, width, 60);
                    _diagScrollPanel.Controls.Add(empty);
                    return;
                }

                // Encabezado del proceso
                Label lblName = new Label();
                lblName.Text = string.Format("{0}  (PID {1})", p.ProcessName ?? "Desconocido", p.Pid);
                lblName.Font = Theme.FontSection;
                lblName.ForeColor = Theme.TextPrimary;
                lblName.SetBounds(0, y, width, 22);
                _diagScrollPanel.Controls.Add(lblName);
                y += 22;

                // Tasa y estado
                string statsText = string.Format(
                    "Actual: {0}  |  Pico: {1}  |  Sesión: {2}  |  IOPS: {3:0}",
                    Theme.FormatRateFromBytes(p.WriteBytesPerSec),
                    Theme.FormatRateFromBytes(p.PeakWriteBytesPerSec),
                    Theme.FormatBytes(p.SessionTotalWriteBytes),
                    p.WriteOpsPerSec);
                Label lblStats = new Label();
                lblStats.Text = statsText;
                lblStats.Font = Theme.FontSmallBold;
                lblStats.ForeColor = p.IsAlerting ? Theme.AccentRed : Theme.AccentCyan;
                lblStats.SetBounds(0, y, width, 18);
                _diagScrollPanel.Controls.Add(lblStats);
                y += 19;

                if (p.IsAlerting && p.AlertDurationSeconds > 0)
                {
                    Label lblDur = new Label();
                    lblDur.Text = string.Format("▲ Alerta sostenida durante {0} s por encima del umbral.", p.AlertDurationSeconds);
                    lblDur.Font = Theme.FontSmallBold;
                    lblDur.ForeColor = Theme.AccentAmber;
                    lblDur.SetBounds(0, y, width, 17);
                    _diagScrollPanel.Controls.Add(lblDur);
                    y += 18;
                }

                if (!string.IsNullOrEmpty(p.ActiveHotspotPath))
                {
                    AddSingleLinePathRow("Carpeta:", p.ActiveHotspotPath, Theme.AccentCyan, width, ref y);
                }

                if (!string.IsNullOrEmpty(p.ExePath))
                {
                    AddSingleLinePathRow("Binario:", p.ExePath, Theme.TextSecondary, width, ref y);
                }

                if (p.MatchedRule != null)
                {
                    CulpritRule r = p.MatchedRule;
                    y += 4;
                    Panel ruleBanner = new Panel();
                    Color sevColor = Theme.ColorForSeverityText(r.Severity);
                    ruleBanner.BackColor = Color.FromArgb(30, sevColor.R, sevColor.G, sevColor.B);
                    ruleBanner.SetBounds(0, y, width, 40);
                    ruleBanner.Paint += delegate(object s, PaintEventArgs e)
                    {
                        using (SolidBrush b = new SolidBrush(sevColor))
                        {
                            e.Graphics.FillRectangle(b, 0, 0, 4, ruleBanner.Height);
                        }
                        using (Pen border = new Pen(Color.FromArgb(120, sevColor.R, sevColor.G, sevColor.B)))
                        {
                            e.Graphics.DrawRectangle(border, 0, 0, ruleBanner.Width - 1, ruleBanner.Height - 1);
                        }
                    };
                    Label lblRuleName = new Label();
                    lblRuleName.Text = r.Name ?? "Culpable conocido";
                    lblRuleName.Font = Theme.FontBodyBold;
                    lblRuleName.ForeColor = Theme.TextPrimary;
                    lblRuleName.AutoEllipsis = true;
                    lblRuleName.SetBounds(10, 4, width - 16, 17);
                    Label lblRuleMeta = new Label();
                    lblRuleMeta.Text = string.Format("{0}  •  Severidad: {1}  •  {2}", r.Category, r.Severity, r.TypicalRate);
                    lblRuleMeta.Font = Theme.FontSmall;
                    lblRuleMeta.ForeColor = sevColor;
                    lblRuleMeta.AutoEllipsis = true;
                    lblRuleMeta.SetBounds(10, 21, width - 16, 15);
                    ruleBanner.Controls.Add(lblRuleName);
                    ruleBanner.Controls.Add(lblRuleMeta);
                    _diagScrollPanel.Controls.Add(ruleBanner);
                    y += 45;

                    if (!string.IsNullOrEmpty(r.QuickActionHint))
                    {
                        AddWrappedBlockCompact("Acción rápida sugerida:", r.QuickActionHint, Theme.FontSmallBold, Theme.AccentGreen, width, ref y);
                    }
                    if (!string.IsNullOrEmpty(r.Summary))
                    {
                        AddWrappedBlockCompact("Resumen:", r.Summary, Theme.FontSmall, Theme.TextPrimary, width, ref y);
                    }
                    if (!string.IsNullOrEmpty(r.RootCause))
                    {
                        AddWrappedBlock("Causa raíz:", r.RootCause, Theme.FontBody, Theme.TextSecondary, width, ref y);
                    }
                    if (r.RemediationSteps != null && r.RemediationSteps.Count > 0)
                    {
                        StringBuilder sb = new StringBuilder();
                        for (int i = 0; i < r.RemediationSteps.Count; i++)
                        {
                            if (i > 0) sb.AppendLine();
                            sb.AppendFormat("{0}. {1}", i + 1, r.RemediationSteps[i]);
                        }
                        AddWrappedBlock("Pasos recomendados para solucionarlo:", sb.ToString(), Theme.FontBody, Theme.TextPrimary, width, ref y);
                    }
                }
                else
                {
                    y += 6;
                    AddWrappedBlock(
                        "Estado en Base de Conocimiento:",
                        "Este proceso no coincide actualmente con ninguna regla conocida de escritura excesiva. Si mantiene tasas altas (>5 MB/s sostenidos), abre su ubicación, verifica la carpeta activa y exporta un reporte diagnóstico.",
                        Theme.FontBody,
                        Theme.TextSecondary,
                        width,
                        ref y);
                }

                if (p.IsElevatedOrProtected)
                {
                    AddWrappedBlock(
                        "Nota de privilegios:",
                        "Proceso elevado o protegido del sistema. Algunas acciones pueden requerir confirmación de administrador (UAC).",
                        Theme.FontSmall,
                        Theme.AccentAmber,
                        width,
                        ref y);
                }
            }
            finally
            {
                _diagScrollPanel.ResumeLayout();
            }
        }

        private void AddSingleLinePathRow(string prefix, string pathValue, Color valueColor, int width, ref int y)
        {
            Label lbl = new Label();
            lbl.Text = string.Format("{0} {1}", prefix, pathValue ?? string.Empty);
            lbl.Font = Theme.FontSmall;
            lbl.ForeColor = valueColor;
            lbl.AutoEllipsis = true;
            lbl.SetBounds(0, y, width, 16);
            _toolTip.SetToolTip(lbl, pathValue ?? string.Empty);
            _diagScrollPanel.Controls.Add(lbl);
            y += 17;
        }

        private void AddWrappedBlockCompact(string title, string text, Font font, Color foreColor, int width, ref int y)
        {
            Label lblTitle = new Label();
            lblTitle.Text = title;
            lblTitle.Font = Theme.FontSmallBold;
            lblTitle.ForeColor = Theme.TextMuted;
            lblTitle.SetBounds(0, y, width, 14);
            _diagScrollPanel.Controls.Add(lblTitle);
            y += 14;

            Size measured = TextRenderer.MeasureText(
                text ?? string.Empty,
                font,
                new Size(Math.Max(120, width - 4), 400),
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);

            Label lblBody = new Label();
            lblBody.Text = text ?? string.Empty;
            lblBody.Font = font;
            lblBody.ForeColor = foreColor;
            lblBody.SetBounds(0, y, width, Math.Max(16, measured.Height + 2));
            _diagScrollPanel.Controls.Add(lblBody);
            y += lblBody.Height + 4;
        }

        private void AddWrappedBlock(string title, string text, Font font, Color foreColor, int width, ref int y)
        {
            Label lblTitle = new Label();
            lblTitle.Text = title;
            lblTitle.Font = Theme.FontSmallBold;
            lblTitle.ForeColor = Theme.TextMuted;
            lblTitle.SetBounds(0, y, width, 16);
            _diagScrollPanel.Controls.Add(lblTitle);
            y += 16;

            Size measured = TextRenderer.MeasureText(
                text ?? string.Empty,
                font,
                new Size(Math.Max(120, width - 4), 2000),
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);

            Label lblBody = new Label();
            lblBody.Text = text ?? string.Empty;
            lblBody.Font = font;
            lblBody.ForeColor = foreColor;
            lblBody.SetBounds(0, y, width, Math.Max(18, measured.Height + 6));
            _diagScrollPanel.Controls.Add(lblBody);
            y += lblBody.Height + 8;
        }

        // === Pestaña 1: Hotspots ===
        private void RefreshHotspotsList()
        {
            if (_latestSnapshot == null || _latestSnapshot.Hotspots == null)
            {
                return;
            }

            string filter = (_txtHotspotFilter.Text ?? string.Empty).Trim().ToLowerInvariant();
            List<FileHotspotInfo> items = new List<FileHotspotInfo>();
            for (int i = 0; i < _latestSnapshot.Hotspots.Count; i++)
            {
                FileHotspotInfo h = _latestSnapshot.Hotspots[i];
                if (h == null) continue;
                if (filter.Length > 0)
                {
                    string folder = (h.FolderPath ?? string.Empty).ToLowerInvariant();
                    string cat = (h.Category ?? string.Empty).ToLowerInvariant();
                    string file = (h.LastFileName ?? string.Empty).ToLowerInvariant();
                    if (folder.IndexOf(filter) < 0 && cat.IndexOf(filter) < 0 && file.IndexOf(filter) < 0)
                    {
                        continue;
                    }
                }
                items.Add(h);
            }

            items.Sort(CompareHotspots);
            _hotspotByKey.Clear();

            _lvHotspots.BeginUpdate();
            try
            {
                _lvHotspots.Items.Clear();
                for (int i = 0; i < items.Count; i++)
                {
                    FileHotspotInfo h = items[i];
                    _hotspotByKey[h.FolderPath ?? i.ToString()] = h;
                    ListViewItem lvi = new ListViewItem(h.FolderPath ?? string.Empty);
                    lvi.SubItems.Add(string.IsNullOrEmpty(h.Category) ? "General" : h.Category);
                    lvi.SubItems.Add(h.EventCountTotal.ToString());
                    lvi.SubItems.Add(string.Format("{0:0.0}", h.EventsPerMinute));
                    lvi.SubItems.Add(h.LastFileName ?? string.Empty);
                    lvi.SubItems.Add(string.IsNullOrEmpty(h.MatchedRuleId) ? "—" : h.MatchedRuleId);
                    lvi.SubItems.Add(h.LastEventUtc == DateTime.MinValue ? "—" : h.LastEventUtc.ToLocalTime().ToString("HH:mm:ss"));
                    lvi.Tag = h;
                    _lvHotspots.Items.Add(lvi);
                }
            }
            finally
            {
                _lvHotspots.EndUpdate();
            }
            _lblHotspotCount.Text = items.Count == 1 ? "1 carpeta" : string.Format("{0} carpetas", items.Count);
        }

        private int CompareHotspots(FileHotspotInfo a, FileHotspotInfo b)
        {
            int cmp = 0;
            switch (_hotspotSortColumn)
            {
                case 0: cmp = string.Compare(a.FolderPath ?? string.Empty, b.FolderPath ?? string.Empty, StringComparison.OrdinalIgnoreCase); break;
                case 1: cmp = string.Compare(a.Category ?? string.Empty, b.Category ?? string.Empty, StringComparison.OrdinalIgnoreCase); break;
                case 2: cmp = a.EventCountTotal.CompareTo(b.EventCountTotal); break;
                case 3: cmp = a.EventsPerMinute.CompareTo(b.EventsPerMinute); break;
                case 4: cmp = string.Compare(a.LastFileName ?? string.Empty, b.LastFileName ?? string.Empty, StringComparison.OrdinalIgnoreCase); break;
                case 5: cmp = string.Compare(a.MatchedRuleId ?? string.Empty, b.MatchedRuleId ?? string.Empty, StringComparison.OrdinalIgnoreCase); break;
                case 6: cmp = a.LastEventUtc.CompareTo(b.LastEventUtc); break;
                default: cmp = a.EventsPerMinute.CompareTo(b.EventsPerMinute); break;
            }
            return _hotspotSortAsc ? cmp : -cmp;
        }

        private void OnHotspotColumnClick(object sender, ColumnClickEventArgs e)
        {
            if (_hotspotSortColumn == e.Column)
            {
                _hotspotSortAsc = !_hotspotSortAsc;
            }
            else
            {
                _hotspotSortColumn = e.Column;
                _hotspotSortAsc = (e.Column == 0 || e.Column == 1);
            }
            RefreshHotspotsList();
        }

        private void OnOpenSelectedHotspot(object sender, EventArgs e)
        {
            if (_lvHotspots.SelectedItems.Count == 0)
            {
                SetStatusMessage("Selecciona una carpeta caliente para abrirla.", Theme.AccentAmber);
                return;
            }
            FileHotspotInfo h = _lvHotspots.SelectedItems[0].Tag as FileHotspotInfo;
            if (h != null)
            {
                ActionResult res = ActionExecutor.OpenFolder(h.FolderPath);
                ShowActionResult(res);
            }
        }

        // === Pestaña 2: Alertas ===
        private int CountVisibleAlerts()
        {
            if (_latestSnapshot == null || _latestSnapshot.RecentAlerts == null)
            {
                return 0;
            }
            int count = 0;
            for (int i = 0; i < _latestSnapshot.RecentAlerts.Count; i++)
            {
                WriteAlert a = _latestSnapshot.RecentAlerts[i];
                if (a != null && a.TimestampUtc > _alertsClearedUtc)
                {
                    count++;
                }
            }
            return count;
        }

        private void RefreshAlertsList()
        {
            if (_latestSnapshot == null || _latestSnapshot.RecentAlerts == null)
            {
                return;
            }

            List<WriteAlert> visible = new List<WriteAlert>();
            for (int i = 0; i < _latestSnapshot.RecentAlerts.Count; i++)
            {
                WriteAlert a = _latestSnapshot.RecentAlerts[i];
                if (a != null && a.TimestampUtc > _alertsClearedUtc)
                {
                    visible.Add(a);
                }
            }
            visible.Sort(delegate(WriteAlert x, WriteAlert y)
            {
                return y.TimestampUtc.CompareTo(x.TimestampUtc);
            });

            _alertById.Clear();
            _lvAlerts.BeginUpdate();
            try
            {
                _lvAlerts.Items.Clear();
                for (int i = 0; i < visible.Count; i++)
                {
                    WriteAlert a = visible[i];
                    _alertById[a.Id ?? i.ToString()] = a;
                    ListViewItem lvi = new ListViewItem(a.TimestampUtc.ToLocalTime().ToString("dd/MM HH:mm:ss"));
                    lvi.SubItems.Add(Theme.LabelForSeverity(a.Severity));
                    lvi.SubItems.Add(a.ProcessName ?? "Sistema");
                    lvi.SubItems.Add(a.Pid > 0 ? a.Pid.ToString() : "—");
                    lvi.SubItems.Add(string.Format("{0:0.00}", a.RateBytesPerSec / (1024.0 * 1024.0)));
                    lvi.SubItems.Add(a.Title ?? string.Empty);
                    lvi.SubItems.Add(a.HotspotPath ?? string.Empty);
                    lvi.Tag = a;
                    _lvAlerts.Items.Add(lvi);
                }
            }
            finally
            {
                _lvAlerts.EndUpdate();
            }

            _lblAlertCount.Text = visible.Count == 1 ? "1 alerta" : string.Format("{0} alertas", visible.Count);
        }

        private void OnAlertSelected(object sender, EventArgs e)
        {
            if (_lvAlerts.SelectedItems.Count == 0)
            {
                return;
            }
            WriteAlert a = _lvAlerts.SelectedItems[0].Tag as WriteAlert;
            if (a == null)
            {
                return;
            }
            StringBuilder sb = new StringBuilder();
            sb.AppendFormat("[{0}] {1} — {2} ({3:0.00} MB/s)",
                a.TimestampUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
                Theme.LabelForSeverity(a.Severity),
                a.Title,
                a.RateBytesPerSec / (1024.0 * 1024.0));
            sb.AppendLine();
            sb.AppendLine();
            sb.AppendLine(a.Message ?? string.Empty);
            if (!string.IsNullOrEmpty(a.HotspotPath))
            {
                sb.AppendLine("Carpeta / Hotspot: " + a.HotspotPath);
            }
            if (a.MatchedRule != null)
            {
                sb.AppendLine();
                sb.AppendFormat("Regla coincidente: {0} ({1})", a.MatchedRule.Name, a.MatchedRule.Category);
                sb.AppendLine();
                sb.AppendLine("Causa raíz: " + a.MatchedRule.RootCause);
            }
            _txtAlertDetail.Text = sb.ToString();
        }

        private void OnToggleMuteSelectedProcess(object sender, EventArgs e)
        {
            if (_selectedProcess == null || string.IsNullOrEmpty(_selectedProcess.ProcessName))
            {
                return;
            }
            bool nextIgnored = !_selectedProcess.IsIgnored;
            string procName = _selectedProcess.ProcessName;
            ToggleProcessIgnoredAndSave(procName, nextIgnored);
        }

        private void OnMuteSelectedAlertProcess(object sender, EventArgs e)
        {
            if (_lvAlerts.SelectedItems.Count == 0)
            {
                SetStatusMessage("Selecciona una alerta para silenciar su proceso.", Theme.AccentAmber);
                return;
            }
            WriteAlert a = _lvAlerts.SelectedItems[0].Tag as WriteAlert;
            if (a == null || string.IsNullOrEmpty(a.ProcessName))
            {
                return;
            }
            ToggleProcessIgnoredAndSave(a.ProcessName, true);
        }

        private void ToggleProcessIgnoredAndSave(string processName, bool ignore)
        {
            if (string.IsNullOrEmpty(processName))
            {
                return;
            }
            _monitor.SetProcessIgnored(processName, ignore);
            SyncIgnoredProcessToLocalSettings(processName, ignore);
            ActionResult saveRes = SettingsStore.SaveDefault(_settings);

            string msg = ignore
                ? string.Format("Proceso \"{0}\" silenciado (ya no generará alertas).", processName)
                : string.Format("Alertas reactivadas para \"{0}\".", processName);
            LogUserAction(ignore ? "SilenciarProceso" : "ReactivarProceso", processName);

            MonitorSnapshot snap = _monitor.GetLatestSnapshot();
            if (snap != null)
            {
                ApplySnapshot(snap);
            }
            if (saveRes != null && !saveRes.Success)
            {
                SetStatusMessage(msg + " (Error al guardar settings.json: " + saveRes.Message + ")", Theme.AccentAmber);
            }
            else
            {
                SetStatusMessage(msg, ignore ? Theme.TextSecondary : Theme.AccentGreen);
            }
        }

        private void SyncIgnoredProcessToLocalSettings(string processName, bool ignore)
        {
            if (_settings.IgnoredProcesses == null)
            {
                _settings.IgnoredProcesses = new List<string>();
            }
            string clean = processName.Trim();
            if (clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                clean = clean.Substring(0, clean.Length - 4);
            }
            int foundIdx = -1;
            for (int i = 0; i < _settings.IgnoredProcesses.Count; i++)
            {
                string existing = (_settings.IgnoredProcesses[i] ?? string.Empty).Trim();
                if (existing.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    existing = existing.Substring(0, existing.Length - 4);
                }
                if (string.Equals(existing, clean, StringComparison.OrdinalIgnoreCase))
                {
                    foundIdx = i;
                    break;
                }
            }
            if (ignore && foundIdx < 0)
            {
                _settings.IgnoredProcesses.Add(clean);
            }
            else if (!ignore && foundIdx >= 0)
            {
                _settings.IgnoredProcesses.RemoveAt(foundIdx);
            }
        }

        private void OnClearAlertsClicked(object sender, EventArgs e)
        {
            DialogResult choice = MessageBox.Show(
                this,
                "¿Deseas vaciar también el historial persistente de alertas en disco (alerts.jsonl)?\n\n• Sí: limpia la vista y vacía alerts.jsonl.\n• No: limpia solo la vista actual.\n• Cancelar: no hacer cambios.",
                "Limpiar alertas",
                MessageBoxButtons.YesNoCancel,
                MessageBoxIcon.Question);
            if (choice == DialogResult.Cancel)
            {
                return;
            }
            if (choice == DialogResult.Yes)
            {
                _alertsClearedUtc = DateTime.MinValue;
                _monitor.ClearRecentAlerts(true);
                LogUserAction("LimpiarAlertas", "Vista e historial persistente (alerts.jsonl) vaciados.");
                MonitorSnapshot snap = _monitor.GetLatestSnapshot();
                if (snap != null)
                {
                    ApplySnapshot(snap);
                }
                else
                {
                    RefreshAlertsList();
                    UpdateAlertsTabLabel();
                }
                SetStatusMessage("Alertas e historial persistente (alerts.jsonl) limpiados.", Theme.TextSecondary);
            }
            else
            {
                _alertsClearedUtc = DateTime.UtcNow;
                _monitor.MarkAlertsAsRead();
                RefreshAlertsList();
                UpdateAlertsTabLabel();
                SetStatusMessage("Vista de alertas limpiada (el historial en disco se conservó).", Theme.TextSecondary);
            }
        }

        private void OnInspectSelectedAlert(object sender, EventArgs e)
        {
            if (_lvAlerts.SelectedItems.Count == 0)
            {
                SetStatusMessage("Selecciona una alerta para inspeccionar el culpable.", Theme.AccentAmber);
                return;
            }
            WriteAlert a = _lvAlerts.SelectedItems[0].Tag as WriteAlert;
            if (a == null)
            {
                return;
            }
            SwitchTab(0);
            if (!string.IsNullOrEmpty(a.ProcessName))
            {
                SelectProcessByName(a.ProcessName);
            }
        }

        // === Pestaña 3: Base de Conocimiento ===
        private void PopulateKnowledgeBase()
        {
            if (_lvKb == null || _db == null)
            {
                return;
            }
            string cat = _cmbKbCategory != null && _cmbKbCategory.SelectedItem != null
                ? _cmbKbCategory.SelectedItem.ToString()
                : "Todas";
            string query = _txtKbSearch != null ? (_txtKbSearch.Text ?? string.Empty).Trim() : string.Empty;

            List<CulpritRule> rules = _db.Filter(cat, query);
            if (rules == null)
            {
                rules = new List<CulpritRule>();
            }
            _ruleById.Clear();

            _lvKb.BeginUpdate();
            try
            {
                _lvKb.Items.Clear();
                for (int i = 0; i < rules.Count; i++)
                {
                    CulpritRule r = rules[i];
                    _ruleById[r.Id ?? i.ToString()] = r;
                    ListViewItem lvi = new ListViewItem(r.Name ?? r.Id);
                    lvi.SubItems.Add(r.Category ?? string.Empty);
                    lvi.SubItems.Add(r.Severity ?? string.Empty);
                    lvi.SubItems.Add(r.TypicalRate ?? string.Empty);
                    lvi.Tag = r;
                    _lvKb.Items.Add(lvi);
                }
            }
            finally
            {
                _lvKb.EndUpdate();
            }

            if (_lblKbCount != null)
            {
                _lblKbCount.Text = rules.Count == 1 ? "1 regla encontrada" : string.Format("{0} reglas encontradas", rules.Count);
            }

            if (_lvKb.Items.Count > 0)
            {
                _lvKb.Items[0].Selected = true;
                RenderRuleDetail((CulpritRule)_lvKb.Items[0].Tag);
            }
            else
            {
                _kbDetailPanel.Controls.Clear();
                Label empty = new Label();
                empty.Text = "No hay reglas que coincidan con el filtro actual.";
                empty.ForeColor = Theme.TextMuted;
                empty.SetBounds(12, 16, 400, 24);
                _kbDetailPanel.Controls.Add(empty);
            }
        }

        private void OnKbRuleSelected(object sender, EventArgs e)
        {
            if (_lvKb.SelectedItems.Count == 0)
            {
                return;
            }
            CulpritRule r = _lvKb.SelectedItems[0].Tag as CulpritRule;
            if (r != null)
            {
                RenderRuleDetail(r);
            }
        }

        private void RenderRuleDetail(CulpritRule r)
        {
            _kbDetailPanel.SuspendLayout();
            try
            {
                _kbDetailPanel.Controls.Clear();
                if (r == null)
                {
                    return;
                }
                int width = Math.Max(260, _kbDetailPanel.ClientSize.Width - 40);
                int y = 4;

                Color sevColor = Theme.ColorForSeverityText(r.Severity);
                Color catColor = Theme.ColorForCategory(r.Category);

                Label lblTitle = new Label();
                lblTitle.Text = r.Name ?? r.Id;
                lblTitle.Font = Theme.FontTitle;
                lblTitle.ForeColor = Theme.TextPrimary;
                Size titleSize = TextRenderer.MeasureText(lblTitle.Text, Theme.FontTitle, new Size(width, 200), TextFormatFlags.WordBreak);
                lblTitle.SetBounds(0, y, width, Math.Max(28, titleSize.Height + 4));
                _kbDetailPanel.Controls.Add(lblTitle);
                y += lblTitle.Height + 6;

                Label lblMeta = new Label();
                lblMeta.Text = string.Format("Categoría: {0}    |    Severidad: {1}    |    Tasa típica: {2}", r.Category, r.Severity, r.TypicalRate);
                lblMeta.Font = Theme.FontSmallBold;
                lblMeta.ForeColor = sevColor;
                lblMeta.SetBounds(0, y, width, 20);
                _kbDetailPanel.Controls.Add(lblMeta);
                y += 26;

                Panel line = new Panel();
                line.BackColor = catColor;
                line.SetBounds(0, y, width, 2);
                _kbDetailPanel.Controls.Add(line);
                y += 12;

                if (r.ProcessNames != null && r.ProcessNames.Count > 0)
                {
                    AddKbBlock("Procesos asociados:", string.Join(", ", r.ProcessNames.ToArray()), Theme.FontMono, Theme.AccentCyan, width, ref y);
                }
                if (r.PathPatterns != null && r.PathPatterns.Count > 0)
                {
                    AddKbBlock("Patrones de ruta típicos:", string.Join(Environment.NewLine, r.PathPatterns.ToArray()), Theme.FontMono, Theme.TextSecondary, width, ref y);
                }
                if (!string.IsNullOrEmpty(r.ServiceName))
                {
                    AddKbBlock("Servicio Windows relacionado:", r.ServiceName, Theme.FontMono, Theme.AccentAmber, width, ref y);
                }
                if (!string.IsNullOrEmpty(r.Summary))
                {
                    AddKbBlock("Resumen del problema:", r.Summary, Theme.FontBody, Theme.TextPrimary, width, ref y);
                }
                if (!string.IsNullOrEmpty(r.RootCause))
                {
                    AddKbBlock("Causa raíz:", r.RootCause, Theme.FontBody, Theme.TextSecondary, width, ref y);
                }
                if (!string.IsNullOrEmpty(r.QuickActionHint))
                {
                    AddKbBlock("Acción rápida recomendada:", r.QuickActionHint, Theme.FontBodyBold, Theme.AccentGreen, width, ref y);
                }
                if (r.RemediationSteps != null && r.RemediationSteps.Count > 0)
                {
                    StringBuilder sb = new StringBuilder();
                    for (int i = 0; i < r.RemediationSteps.Count; i++)
                    {
                        if (i > 0) sb.AppendLine();
                        sb.AppendFormat("{0}. {1}", i + 1, r.RemediationSteps[i]);
                    }
                    AddKbBlock("Pasos de mitigación:", sb.ToString(), Theme.FontBody, Theme.TextPrimary, width, ref y);
                }
                if (r.Sources != null && r.Sources.Count > 0)
                {
                    Label lblSrcTitle = new Label();
                    lblSrcTitle.Text = "Fuentes verificadas:";
                    lblSrcTitle.Font = Theme.FontSmallBold;
                    lblSrcTitle.ForeColor = Theme.TextMuted;
                    lblSrcTitle.SetBounds(0, y, width, 16);
                    _kbDetailPanel.Controls.Add(lblSrcTitle);
                    y += 18;

                    for (int i = 0; i < r.Sources.Count; i++)
                    {
                        string url = r.Sources[i];
                        LinkLabel link = new LinkLabel();
                        link.Text = url;
                        link.LinkColor = Theme.AccentCyan;
                        link.ActiveLinkColor = Theme.TextPrimary;
                        link.VisitedLinkColor = Theme.AccentPurple;
                        link.Font = Theme.FontSmall;
                        link.AutoEllipsis = true;
                        link.SetBounds(0, y, width, 18);
                        link.LinkClicked += delegate
                        {
                            try
                            {
                                Process.Start(url);
                            }
                            catch (Exception ex)
                            {
                                SetStatusMessage("No se pudo abrir el enlace: " + ex.Message, Theme.AccentAmber);
                            }
                        };
                        _kbDetailPanel.Controls.Add(link);
                        y += 20;
                    }
                }
            }
            finally
            {
                _kbDetailPanel.ResumeLayout();
            }
        }

        private void AddKbBlock(string title, string text, Font font, Color foreColor, int width, ref int y)
        {
            Label lblTitle = new Label();
            lblTitle.Text = title;
            lblTitle.Font = Theme.FontSmallBold;
            lblTitle.ForeColor = Theme.TextMuted;
            lblTitle.SetBounds(0, y, width, 16);
            _kbDetailPanel.Controls.Add(lblTitle);
            y += 16;

            Size measured = TextRenderer.MeasureText(
                text ?? string.Empty,
                font,
                new Size(Math.Max(140, width - 6), 2000),
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);
            Label lblBody = new Label();
            lblBody.Text = text ?? string.Empty;
            lblBody.Font = font;
            lblBody.ForeColor = foreColor;
            lblBody.SetBounds(0, y, width, Math.Max(18, measured.Height + 6));
            _kbDetailPanel.Controls.Add(lblBody);
            y += lblBody.Height + 10;
        }

        // === Acciones de la barra rápida ===
        private void OnToggleMonitor(object sender, EventArgs e)
        {
            if (_monitor.IsRunning)
            {
                _monitor.Stop();
                _btnToggleMonitor.Text = "► Reanudar";
                if (_trayToggleItem != null) _trayToggleItem.Text = "Reanudar monitoreo";
                SetStatusMessage("Monitoreo pausado por el usuario.", Theme.AccentAmber);
            }
            else
            {
                _demoMode = false;
                _sparkline.IsDemoData = false;
                _monitor.Start();
                _btnToggleMonitor.Text = "❚❚ Pausar";
                if (_trayToggleItem != null) _trayToggleItem.Text = "Pausar monitoreo";
                SetStatusMessage("Monitoreo en vivo reanudado.", Theme.AccentGreen);
            }
            if (_latestSnapshot != null)
            {
                UpdateStatusIndicators(_latestSnapshot.ActiveAlertCount, _latestSnapshot.KnownCulpritActiveCount,
                    _latestSnapshot.DriveStats != null ? _latestSnapshot.DriveStats.TotalWriteBytesPerSec / (1024.0 * 1024.0) : 0.0);
            }
        }

        private void OnResetCounters(object sender, EventArgs e)
        {
            _demoMode = false;
            _sparkline.IsDemoData = false;
            _demoDriveHistory = null;
            _demoTopHistory = null;
            _monitor.ResetSessionCounters();
            SetStatusMessage("Contadores de sesión, picos e historial de gráfica reiniciados.", Theme.AccentCyan);
            MonitorSnapshot snap = _monitor.GetLatestSnapshot();
            if (snap != null)
            {
                ApplySnapshot(snap);
            }
        }

        private void OnSimulateAlert(object sender, EventArgs e)
        {
            string nvidiaTemp = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NVIDIA\\Temp");
            WriteAlert alert = _monitor.TriggerSyntheticAlert("NVIDIA Share", 28.5, nvidiaTemp);
            MonitorSnapshot snap = _monitor.GetLatestSnapshot();
            if (snap != null)
            {
                ApplySnapshot(snap);
            }
            SwitchTab(0);
            SelectProcessByName("NVIDIA Share");
            if (alert != null)
            {
                SetStatusMessage("Alerta sintética disparada: " + alert.Title, Theme.AccentAmber);
            }
        }

        private void OnOpenSettings(object sender, EventArgs e)
        {
            using (SettingsDialog dlg = new SettingsDialog(_settings))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK && dlg.ResultSettings != null)
                {
                    _settings = dlg.ResultSettings;
                    _monitor.UpdateSettings(_settings);
                    _sparkline.DangerThresholdMbPerSec = _settings.DriveThresholdMbPerSec;

                    ActionResult regRes = ActionExecutor.SetAutoStart(
                        _settings.AutoStartWithWindows,
                        _settings.StartMinimizedToTray,
                        Application.ExecutablePath);
                    if (_trayAutoStartItem != null)
                    {
                        _trayAutoStartItem.Checked = _settings.AutoStartWithWindows && (regRes != null && regRes.Success);
                    }
                    ActionResult saveRes = SettingsStore.SaveDefault(_settings);

                    if (regRes != null && !regRes.Success)
                    {
                        SetStatusMessage("Ajustes aplicados, pero falló auto-inicio: " + regRes.Message, Theme.AccentRed);
                    }
                    else if (saveRes != null && !saveRes.Success)
                    {
                        SetStatusMessage("Ajustes aplicados, pero no se pudo guardar settings.json: " + saveRes.Message, Theme.AccentAmber);
                    }
                    else
                    {
                        SetStatusMessage("Configuración guardada y aplicada al motor de monitoreo.", Theme.AccentGreen);
                    }
                }
            }
        }

        private void OnExportReport(object sender, EventArgs e)
        {
            using (FolderBrowserDialog fbd = new FolderBrowserDialog())
            {
                fbd.Description = "Selecciona dónde guardar el reporte diagnóstico (.md y .csv)";
                string defaultDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    "DiskWriteGuard-Reportes");
                if (Directory.Exists(defaultDir))
                {
                    fbd.SelectedPath = defaultDir;
                }
                if (fbd.ShowDialog(this) != DialogResult.OK || string.IsNullOrEmpty(fbd.SelectedPath))
                {
                    return;
                }
                MonitorSnapshot snap = _latestSnapshot ?? _monitor.GetLatestSnapshot();
                ActionResult res = ActionExecutor.ExportDiagnosticReport(snap, _db, fbd.SelectedPath);
                ShowActionResult(res);
                if (res != null && res.Success)
                {
                    DialogResult openDir = MessageBox.Show(
                        this,
                        res.Message + "\n\n¿Deseas abrir la carpeta de destino?",
                        "Reporte exportado",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Information);
                    if (openDir == DialogResult.Yes)
                    {
                        ActionExecutor.OpenFolder(fbd.SelectedPath);
                    }
                }
            }
        }

        private void OnOpenResmon(object sender, EventArgs e)
        {
            ShowActionResult(ActionExecutor.LaunchResourceMonitor());
        }

        // === Acciones inmediatas de proceso ===
        private void OnOpenProcessLocation(object sender, EventArgs e)
        {
            if (_selectedProcess == null)
            {
                SetStatusMessage("Selecciona un proceso primero.", Theme.AccentAmber);
                return;
            }
            ShowActionResult(ActionExecutor.OpenProcessLocation(_selectedProcess));
        }

        private void OnOpenProcessHotspot(object sender, EventArgs e)
        {
            if (_selectedProcess == null || string.IsNullOrEmpty(_selectedProcess.ActiveHotspotPath))
            {
                SetStatusMessage("El proceso seleccionado no tiene una carpeta activa registrada.", Theme.AccentAmber);
                return;
            }
            ShowActionResult(ActionExecutor.OpenFolder(_selectedProcess.ActiveHotspotPath));
        }

        private void OnLowerPriority(object sender, EventArgs e)
        {
            if (_selectedProcess == null)
            {
                return;
            }
            ActionResult res = ActionExecutor.LowerProcessPriority(_selectedProcess.Pid);
            LogUserAction("BajarPrioridad", string.Format("{0} (PID {1}) -> {2}", _selectedProcess.ProcessName, _selectedProcess.Pid, res != null ? res.Message : "OK"));
            ShowActionResult(res);
        }

        private void OnTerminateProcess(object sender, EventArgs e)
        {
            if (_selectedProcess == null)
            {
                return;
            }
            DialogResult confirm = MessageBox.Show(
                this,
                string.Format("¿Seguro que deseas finalizar \"{0}\" (PID {1})?\nPodrías perder trabajo no guardado en esa aplicación.", _selectedProcess.ProcessName, _selectedProcess.Pid),
                "Confirmar finalización",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);
            if (confirm != DialogResult.Yes)
            {
                return;
            }
            ActionResult res = ActionExecutor.TerminateProcessSafe(_selectedProcess.Pid, _selectedProcess.ProcessName);
            LogUserAction("FinalizarProceso", string.Format("{0} (PID {1}) -> {2}", _selectedProcess.ProcessName, _selectedProcess.Pid, res != null ? res.Message : "OK"));
            ShowActionResult(res);
        }

        private void OnServiceAction(object sender, EventArgs e)
        {
            if (_selectedProcess != null && _selectedProcess.MatchedRule != null && !string.IsNullOrEmpty(_selectedProcess.MatchedRule.ServiceName))
            {
                string svc = _selectedProcess.MatchedRule.ServiceName;
                DialogResult confirm = MessageBox.Show(
                    this,
                    string.Format("¿Deseas detener el servicio de Windows \"{0}\"?\n(Si el acceso es denegado se solicitará elevación UAC. Pulsa No para abrir services.msc.)", svc),
                    "Control de servicio Windows",
                    MessageBoxButtons.YesNoCancel,
                    MessageBoxIcon.Question);
                if (confirm == DialogResult.Yes)
                {
                    ActionResult svcRes = ActionExecutor.ControlWindowsService(svc, true);
                    LogUserAction("ServicioWindows", string.Format("{0} -> {1}", svc, svcRes != null ? svcRes.Message : "OK"));
                    ShowActionResult(svcRes);
                    return;
                }
                if (confirm == DialogResult.Cancel)
                {
                    return;
                }
            }
            ActionResult consoleRes = ActionExecutor.LaunchServicesConsole();
            LogUserAction("AbrirServicesMsc", consoleRes != null ? consoleRes.Message : "OK");
            ShowActionResult(consoleRes);
        }

        private void OnCopyDiagnostic(object sender, EventArgs e)
        {
            if (_selectedProcess == null)
            {
                return;
            }
            ProcessWriteInfo p = _selectedProcess;
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("=== Diagnóstico DiskWriteGuard ===");
            sb.AppendFormat("Fecha: {0:yyyy-MM-dd HH:mm:ss}", DateTime.Now).AppendLine();
            sb.AppendFormat("Proceso: {0} (PID {1})", p.ProcessName, p.Pid).AppendLine();
            sb.AppendFormat("Escritura actual: {0} | Pico: {1} | Sesión: {2} | IOPS: {3:0}",
                Theme.FormatRateFromBytes(p.WriteBytesPerSec),
                Theme.FormatRateFromBytes(p.PeakWriteBytesPerSec),
                Theme.FormatBytes(p.SessionTotalWriteBytes),
                p.WriteOpsPerSec).AppendLine();
            if (!string.IsNullOrEmpty(p.ExePath)) sb.AppendLine("Ejecutable: " + p.ExePath);
            if (!string.IsNullOrEmpty(p.ActiveHotspotPath)) sb.AppendLine("Carpeta activa: " + p.ActiveHotspotPath);
            if (p.MatchedRule != null)
            {
                sb.AppendFormat("Regla conocida: {0} [{1} / {2}]", p.MatchedRule.Name, p.MatchedRule.Category, p.MatchedRule.Severity).AppendLine();
                sb.AppendLine("Causa raíz: " + p.MatchedRule.RootCause);
                if (p.MatchedRule.RemediationSteps != null && p.MatchedRule.RemediationSteps.Count > 0)
                {
                    sb.AppendLine("Pasos recomendados:");
                    for (int i = 0; i < p.MatchedRule.RemediationSteps.Count; i++)
                    {
                        sb.AppendFormat("  {0}. {1}", i + 1, p.MatchedRule.RemediationSteps[i]).AppendLine();
                    }
                }
            }
            try
            {
                Clipboard.SetText(sb.ToString());
                SetStatusMessage("Diagnóstico copiado al portapapeles.", Theme.AccentGreen);
            }
            catch (Exception ex)
            {
                SetStatusMessage("No se pudo copiar al portapapeles: " + ex.Message, Theme.AccentRed);
            }
        }

        private void ShowActionResult(ActionResult res)
        {
            if (res == null)
            {
                return;
            }
            SetStatusMessage(res.Message ?? (res.Success ? "Acción completada." : "La acción falló."), res.Success ? Theme.AccentGreen : Theme.AccentRed);
        }

        private void SetStatusMessage(string message, Color color)
        {
            if (_lblStatusMessage == null)
            {
                return;
            }
            _lblStatusMessage.Text = message ?? string.Empty;
            _lblStatusMessage.ForeColor = color;
        }
    }
}
