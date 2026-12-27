using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using DiskWriteGuard.Core;

namespace DiskWriteGuard.UI
{
    public static class Theme
    {
        // Paleta oscura moderna estilo Fluent
        public static readonly Color BgWindow = Color.FromArgb(16, 18, 24);
        public static readonly Color BgHeader = Color.FromArgb(20, 23, 30);
        public static readonly Color BgSurface = Color.FromArgb(24, 28, 36);
        public static readonly Color BgSurfaceAlt = Color.FromArgb(30, 35, 46);
        public static readonly Color BgSurfaceHover = Color.FromArgb(38, 45, 58);
        public static readonly Color BgInput = Color.FromArgb(18, 21, 28);
        public static readonly Color BgSelected = Color.FromArgb(26, 68, 92);

        public static readonly Color BorderSubtle = Color.FromArgb(46, 54, 68);
        public static readonly Color BorderStrong = Color.FromArgb(64, 75, 94);

        public static readonly Color TextPrimary = Color.FromArgb(236, 240, 246);
        public static readonly Color TextSecondary = Color.FromArgb(160, 172, 190);
        public static readonly Color TextMuted = Color.FromArgb(114, 126, 145);

        public static readonly Color AccentCyan = Color.FromArgb(56, 189, 248);
        public static readonly Color AccentCyanDark = Color.FromArgb(14, 116, 144);
        public static readonly Color AccentGreen = Color.FromArgb(52, 211, 153);
        public static readonly Color AccentAmber = Color.FromArgb(251, 191, 36);
        public static readonly Color AccentRed = Color.FromArgb(248, 113, 113);
        public static readonly Color AccentPurple = Color.FromArgb(167, 139, 250);
        public static readonly Color AccentNvidia = Color.FromArgb(118, 185, 0);

        public static readonly Font FontTitle = CreateFont(15.5f, FontStyle.Bold);
        public static readonly Font FontSubtitle = CreateFont(9.0f, FontStyle.Regular);
        public static readonly Font FontSection = CreateFont(10.0f, FontStyle.Bold);
        public static readonly Font FontKpiLabel = CreateFont(8.5f, FontStyle.Bold);
        public static readonly Font FontKpiValue = CreateFont(18.5f, FontStyle.Bold);
        public static readonly Font FontKpiSub = CreateFont(8.5f, FontStyle.Regular);
        public static readonly Font FontBody = CreateFont(9.0f, FontStyle.Regular);
        public static readonly Font FontBodyBold = CreateFont(9.0f, FontStyle.Bold);
        public static readonly Font FontSmall = CreateFont(8.25f, FontStyle.Regular);
        public static readonly Font FontSmallBold = CreateFont(8.25f, FontStyle.Bold);
        public static readonly Font FontMono = CreateMonoFont(8.75f);

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1 = 19;
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

        [DllImport("dwmapi.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int SetWindowTheme(IntPtr hwnd, string pszSubAppName, string pszSubIdList);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        private const int LVM_GETHEADER = 0x101F;
        private const int WM_ERASEBKGND = 0x0014;
        private const int WM_PAINT = 0x000F;

        private class DarkHeaderHook : NativeWindow
        {
            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_ERASEBKGND)
                {
                    IntPtr hdc = m.WParam;
                    if (hdc != IntPtr.Zero)
                    {
                        using (Graphics g = Graphics.FromHdc(hdc))
                        using (SolidBrush bg = new SolidBrush(BgSurfaceAlt))
                        {
                            RECT r;
                            if (GetClientRect(this.Handle, out r))
                            {
                                g.FillRectangle(bg, 0, 0, r.Right - r.Left, r.Bottom - r.Top);
                            }
                        }
                        m.Result = new IntPtr(1);
                        return;
                    }
                }
                base.WndProc(ref m);
            }
        }

        private class DarkListViewHeaderBridge
        {
            private readonly ListView _lv;
            private DarkHeaderHook _hook;

            public DarkListViewHeaderBridge(ListView lv)
            {
                _lv = lv;
                _lv.HandleCreated += delegate { Attach(); };
                _lv.HandleDestroyed += delegate { Detach(); };
                if (_lv.IsHandleCreated)
                {
                    Attach();
                }
            }

            private void Attach()
            {
                Detach();
                try
                {
                    IntPtr headerHwnd = SendMessage(_lv.Handle, LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);
                    if (headerHwnd != IntPtr.Zero)
                    {
                        _hook = new DarkHeaderHook();
                        _hook.AssignHandle(headerHwnd);
                        SetWindowTheme(headerHwnd, "DarkMode_ItemsView", null);
                    }
                }
                catch
                {
                    // Ignorar si no está disponible
                }
            }

            private void Detach()
            {
                if (_hook != null)
                {
                    try
                    {
                        _hook.ReleaseHandle();
                    }
                    catch
                    {
                        // Ignorar
                    }
                    _hook = null;
                }
            }
        }

        private static readonly List<DarkListViewHeaderBridge> _headerBridges = new List<DarkListViewHeaderBridge>();

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        public static void TryApplyDarkScrollBars(Control control)
        {
            if (control == null)
            {
                return;
            }
            if (control.IsHandleCreated)
            {
                ApplyDarkScrollBarHandle(control.Handle);
            }
            else
            {
                control.HandleCreated += delegate
                {
                    ApplyDarkScrollBarHandle(control.Handle);
                };
            }
        }

        private static void ApplyDarkScrollBarHandle(IntPtr handle)
        {
            if (handle == IntPtr.Zero)
            {
                return;
            }
            try
            {
                SetWindowTheme(handle, "DarkMode_Explorer", null);
            }
            catch
            {
                // Ignorar en versiones antiguas de Windows
            }
        }

        private static Font CreateFont(float size, FontStyle style)
        {
            try
            {
                return new Font("Segoe UI", size, style, GraphicsUnit.Point);
            }
            catch
            {
                return new Font(SystemFonts.DefaultFont.FontFamily, size, style, GraphicsUnit.Point);
            }
        }

        private static Font CreateMonoFont(float size)
        {
            try
            {
                return new Font("Consolas", size, FontStyle.Regular, GraphicsUnit.Point);
            }
            catch
            {
                return new Font(FontFamily.GenericMonospace, size, FontStyle.Regular, GraphicsUnit.Point);
            }
        }

        public static void TryEnableDpiAware()
        {
            try
            {
                SetProcessDPIAware();
            }
            catch
            {
                // Ignorar en entornos sin soporte
            }
        }

        public static void TryApplyDarkTitleBar(IntPtr handle)
        {
            if (handle == IntPtr.Zero)
            {
                return;
            }
            try
            {
                int useImmersiveDarkMode = 1;
                int hr = DwmSetWindowAttribute(handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useImmersiveDarkMode, sizeof(int));
                if (hr != 0)
                {
                    DwmSetWindowAttribute(handle, DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1, ref useImmersiveDarkMode, sizeof(int));
                }
            }
            catch
            {
                // Ignorar en versiones antiguas de Windows
            }
        }

        public static void EnableDoubleBuffering(Control control)
        {
            if (control == null)
            {
                return;
            }
            try
            {
                PropertyInfo prop = typeof(Control).GetProperty(
                    "DoubleBuffered",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                if (prop != null)
                {
                    prop.SetValue(control, true, null);
                }
            }
            catch
            {
                // Sin efecto si la reflexión está restringida
            }
        }

        public static Color ColorForSeverity(AlertSeverity severity)
        {
            switch (severity)
            {
                case AlertSeverity.Critico:
                    return AccentRed;
                case AlertSeverity.Alto:
                    return Color.FromArgb(251, 146, 60);
                case AlertSeverity.Medio:
                    return AccentAmber;
                default:
                    return AccentCyan;
            }
        }

        public static string LabelForSeverity(AlertSeverity severity)
        {
            switch (severity)
            {
                case AlertSeverity.Critico:
                    return "Crítico";
                case AlertSeverity.Alto:
                    return "Alto";
                case AlertSeverity.Medio:
                    return "Medio";
                default:
                    return "Info";
            }
        }

        public static Color ColorForSeverityText(string severity)
        {
            if (string.IsNullOrEmpty(severity))
            {
                return AccentCyan;
            }
            string s = severity.Trim().ToLowerInvariant();
            if (s.Contains("crit") || s.Contains("crít"))
            {
                return AccentRed;
            }
            if (s.Contains("alto"))
            {
                return Color.FromArgb(251, 146, 60);
            }
            if (s.Contains("medio"))
            {
                return AccentAmber;
            }
            return AccentGreen;
        }

        public static Color ColorForWearRate(double gbPerHour)
        {
            if (gbPerHour >= 20.0)
            {
                return AccentRed;
            }
            if (gbPerHour >= 5.0)
            {
                return AccentAmber;
            }
            return AccentGreen;
        }

        public static Color ColorForCategory(string category)
        {
            if (string.IsNullOrEmpty(category))
            {
                return TextMuted;
            }
            string c = category.Trim().ToLowerInvariant();
            if (c.Contains("nvidia"))
            {
                return AccentNvidia;
            }
            if (c.Contains("windows"))
            {
                return AccentCyan;
            }
            if (c.Contains("navegador") || c.Contains("electron"))
            {
                return AccentPurple;
            }
            if (c.Contains("juego") || c.Contains("driver"))
            {
                return AccentAmber;
            }
            if (c.Contains("nube") || c.Contains("desarrollo"))
            {
                return AccentGreen;
            }
            return TextSecondary;
        }

        public static string FormatBytes(long bytes)
        {
            double value = bytes;
            if (value < 0)
            {
                value = 0;
            }
            if (value >= 1024.0 * 1024.0 * 1024.0 * 1024.0)
            {
                return string.Format("{0:0.00} TB", value / (1024.0 * 1024.0 * 1024.0 * 1024.0));
            }
            if (value >= 1024.0 * 1024.0 * 1024.0)
            {
                return string.Format("{0:0.00} GB", value / (1024.0 * 1024.0 * 1024.0));
            }
            if (value >= 1024.0 * 1024.0)
            {
                return string.Format("{0:0.0} MB", value / (1024.0 * 1024.0));
            }
            if (value >= 1024.0)
            {
                return string.Format("{0:0.0} KB", value / 1024.0);
            }
            return string.Format("{0:0} B", value);
        }

        public static string FormatRateFromBytes(double bytesPerSec)
        {
            double mb = bytesPerSec / (1024.0 * 1024.0);
            if (mb < 0)
            {
                mb = 0;
            }
            return string.Format("{0:0.00} MB/s", mb);
        }

        public static string FormatMb(double bytes)
        {
            double mb = bytes / (1024.0 * 1024.0);
            if (mb < 0)
            {
                mb = 0;
            }
            if (mb >= 1024.0)
            {
                return string.Format("{0:0.00} GB", mb / 1024.0);
            }
            return string.Format("{0:0.0} MB", mb);
        }

        public static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            int diameter = radius * 2;
            if (diameter <= 0 || bounds.Width <= 0 || bounds.Height <= 0)
            {
                path.AddRectangle(bounds);
                return path;
            }
            if (diameter > bounds.Width)
            {
                diameter = bounds.Width;
            }
            if (diameter > bounds.Height)
            {
                diameter = bounds.Height;
            }
            Rectangle arc = new Rectangle(bounds.X, bounds.Y, diameter, diameter);
            path.AddArc(arc, 180, 90);
            arc.X = bounds.Right - diameter;
            path.AddArc(arc, 270, 90);
            arc.Y = bounds.Bottom - diameter;
            path.AddArc(arc, 0, 90);
            arc.X = bounds.X;
            path.AddArc(arc, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static Button CreateStyledButton(string text, bool isPrimary, Color accentColor)
        {
            Button btn = new Button();
            btn.Text = text;
            btn.FlatStyle = FlatStyle.Flat;
            btn.Font = FontSmallBold;
            btn.Cursor = Cursors.Hand;
            btn.Height = 30;
            btn.UseVisualStyleBackColor = false;
            if (isPrimary)
            {
                btn.BackColor = Color.FromArgb(accentColor.R / 3 + 12, accentColor.G / 3 + 16, accentColor.B / 3 + 22);
                btn.ForeColor = TextPrimary;
                btn.FlatAppearance.BorderColor = accentColor;
                btn.FlatAppearance.BorderSize = 1;
                btn.FlatAppearance.MouseOverBackColor = Color.FromArgb(accentColor.R / 2 + 10, accentColor.G / 2 + 12, accentColor.B / 2 + 16);
                btn.FlatAppearance.MouseDownBackColor = Color.FromArgb(accentColor.R / 2, accentColor.G / 2, accentColor.B / 2);
            }
            else
            {
                btn.BackColor = BgSurfaceAlt;
                btn.ForeColor = TextPrimary;
                btn.FlatAppearance.BorderColor = BorderSubtle;
                btn.FlatAppearance.BorderSize = 1;
                btn.FlatAppearance.MouseOverBackColor = BgSurfaceHover;
                btn.FlatAppearance.MouseDownBackColor = BgSurface;
            }
            return btn;
        }

        public static Icon CreateStatusIcon(Color statusColor, int size)
        {
            using (Bitmap bmp = new Bitmap(size, size))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);

                    Rectangle bgRect = new Rectangle(1, 1, size - 3, size - 3);
                    using (GraphicsPath shield = CreateRoundedRect(bgRect, Math.Max(3, size / 4)))
                    using (SolidBrush bgBrush = new SolidBrush(Color.FromArgb(24, 28, 36)))
                    using (Pen borderPen = new Pen(statusColor, Math.Max(1.5f, size / 14f)))
                    {
                        g.FillPath(bgBrush, shield);
                        g.DrawPath(borderPen, shield);
                    }

                    // Pulso simple de escritura
                    float w = size;
                    float h = size;
                    PointF[] pulse = new PointF[]
                    {
                        new PointF(w * 0.18f, h * 0.56f),
                        new PointF(w * 0.34f, h * 0.56f),
                        new PointF(w * 0.45f, h * 0.28f),
                        new PointF(w * 0.58f, h * 0.72f),
                        new PointF(w * 0.69f, h * 0.48f),
                        new PointF(w * 0.82f, h * 0.48f)
                    };
                    using (Pen pulsePen = new Pen(statusColor, Math.Max(1.6f, size / 12f)))
                    {
                        pulsePen.StartCap = LineCap.Round;
                        pulsePen.EndCap = LineCap.Round;
                        pulsePen.LineJoin = LineJoin.Round;
                        g.DrawLines(pulsePen, pulse);
                    }
                }

                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (Icon temp = Icon.FromHandle(hIcon))
                    {
                        return (Icon)temp.Clone();
                    }
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        public static void SetupDarkListView(ListView lv)
        {
            lv.OwnerDraw = true;
            lv.View = View.Details;
            lv.FullRowSelect = true;
            lv.GridLines = false;
            lv.HideSelection = false;
            lv.MultiSelect = false;
            lv.BorderStyle = BorderStyle.None;
            lv.BackColor = BgSurface;
            lv.ForeColor = TextPrimary;
            lv.Font = FontBody;
            lv.HeaderStyle = ColumnHeaderStyle.Clickable;
            EnableDoubleBuffering(lv);
            TryApplyDarkScrollBars(lv);
            _headerBridges.Add(new DarkListViewHeaderBridge(lv));
        }

        public static void DrawDarkListViewHeader(DrawListViewColumnHeaderEventArgs e)
        {
            using (SolidBrush bg = new SolidBrush(BgSurfaceAlt))
            {
                e.Graphics.FillRectangle(bg, e.Bounds);
            }
            using (Pen bottomPen = new Pen(BorderStrong))
            {
                e.Graphics.DrawLine(bottomPen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            }
            using (Pen rightPen = new Pen(BorderSubtle))
            {
                e.Graphics.DrawLine(rightPen, e.Bounds.Right - 1, e.Bounds.Top + 4, e.Bounds.Right - 1, e.Bounds.Bottom - 5);
            }

            Rectangle textRect = new Rectangle(e.Bounds.X + 7, e.Bounds.Y, Math.Max(0, e.Bounds.Width - 12), e.Bounds.Height);
            TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
            if (e.Header.TextAlign == HorizontalAlignment.Right)
            {
                flags |= TextFormatFlags.Right;
            }
            else if (e.Header.TextAlign == HorizontalAlignment.Center)
            {
                flags |= TextFormatFlags.HorizontalCenter;
            }
            else
            {
                flags |= TextFormatFlags.Left;
            }

            TextRenderer.DrawText(e.Graphics, e.Header.Text, FontSmallBold, textRect, TextSecondary, flags);
        }

        public static void DrawDarkListViewItem(DrawListViewItemEventArgs e)
        {
            // Se dibuja en DrawSubItem para evitar parpadeo
        }

        public static void DrawDarkListViewSubItem(DrawListViewSubItemEventArgs e, Color? customBadgeColor)
        {
            bool isSelected = e.Item.Selected;
            Color rowBg;
            if (isSelected)
            {
                rowBg = BgSelected;
            }
            else if (e.ItemIndex % 2 == 1)
            {
                rowBg = Color.FromArgb(27, 32, 41);
            }
            else
            {
                rowBg = BgSurface;
            }

            using (SolidBrush bg = new SolidBrush(rowBg))
            {
                e.Graphics.FillRectangle(bg, e.Bounds);
            }

            using (Pen sep = new Pen(Color.FromArgb(35, 41, 52)))
            {
                e.Graphics.DrawLine(sep, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            }

            if (isSelected && e.ColumnIndex == 0)
            {
                using (SolidBrush accent = new SolidBrush(AccentCyan))
                {
                    e.Graphics.FillRectangle(accent, e.Bounds.Left, e.Bounds.Top + 1, 3, Math.Max(1, e.Bounds.Height - 2));
                }
            }

            string text = e.SubItem.Text ?? string.Empty;
            Color fore = e.SubItem.ForeColor;
            if (fore == Color.Empty || fore == Color.Black || fore == SystemColors.WindowText)
            {
                fore = isSelected ? TextPrimary : e.Item.ForeColor;
                if (fore == Color.Empty || fore == Color.Black || fore == SystemColors.WindowText)
                {
                    fore = TextPrimary;
                }
            }

            Font font = e.SubItem.Font ?? e.Item.Font ?? FontBody;

            if (customBadgeColor.HasValue && e.Bounds.Width > 26 && e.Bounds.Height > 16)
            {
                Color c = customBadgeColor.Value;
                Rectangle pillRect = new Rectangle(e.Bounds.X + 5, e.Bounds.Y + 4, Math.Max(16, e.Bounds.Width - 10), Math.Max(14, e.Bounds.Height - 8));
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (GraphicsPath path = CreateRoundedRect(pillRect, 4))
                using (SolidBrush pillBg = new SolidBrush(Color.FromArgb(42, c.R, c.G, c.B)))
                using (Pen pillBorder = new Pen(Color.FromArgb(145, c.R, c.G, c.B)))
                {
                    e.Graphics.FillPath(pillBg, path);
                    e.Graphics.DrawPath(pillBorder, path);
                }
                e.Graphics.SmoothingMode = SmoothingMode.Default;
                TextRenderer.DrawText(
                    e.Graphics,
                    text,
                    FontSmallBold,
                    pillRect,
                    c,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
                return;
            }

            Rectangle textRect = new Rectangle(e.Bounds.X + 7, e.Bounds.Y, Math.Max(0, e.Bounds.Width - 12), e.Bounds.Height);
            TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
            HorizontalAlignment align = e.Header != null ? e.Header.TextAlign : HorizontalAlignment.Left;
            if (align == HorizontalAlignment.Right)
            {
                flags |= TextFormatFlags.Right;
            }
            else if (align == HorizontalAlignment.Center)
            {
                flags |= TextFormatFlags.HorizontalCenter;
            }
            else
            {
                flags |= TextFormatFlags.Left;
            }

            TextRenderer.DrawText(e.Graphics, text, font, textRect, fore, flags);
        }
    }

    public class DarkColorTable : ProfessionalColorTable
    {
        public override Color MenuStripGradientBegin { get { return Theme.BgSurface; } }
        public override Color MenuStripGradientEnd { get { return Theme.BgSurface; } }
        public override Color MenuItemSelected { get { return Theme.BgSurfaceHover; } }
        public override Color MenuItemSelectedGradientBegin { get { return Theme.BgSurfaceHover; } }
        public override Color MenuItemSelectedGradientEnd { get { return Theme.BgSurfaceHover; } }
        public override Color MenuItemBorder { get { return Theme.BorderStrong; } }
        public override Color MenuBorder { get { return Theme.BorderStrong; } }
        public override Color ToolStripDropDownBackground { get { return Theme.BgSurface; } }
        public override Color ImageMarginGradientBegin { get { return Theme.BgSurfaceAlt; } }
        public override Color ImageMarginGradientMiddle { get { return Theme.BgSurfaceAlt; } }
        public override Color ImageMarginGradientEnd { get { return Theme.BgSurfaceAlt; } }
        public override Color SeparatorDark { get { return Theme.BorderSubtle; } }
        public override Color SeparatorLight { get { return Theme.BorderSubtle; } }
    }

    public class DarkToolStripRenderer : ToolStripProfessionalRenderer
    {
        public DarkToolStripRenderer() : base(new DarkColorTable())
        {
            this.RoundedEdges = false;
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Theme.TextPrimary : Theme.TextMuted;
            base.OnRenderItemText(e);
        }
    }
}
