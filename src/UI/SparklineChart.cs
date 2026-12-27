using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace DiskWriteGuard.UI
{
    public class SparklineChart : Control
    {
        private List<double> _driveSeries;
        private List<double> _topProcessSeries;
        private double _dangerThresholdMbPerSec;
        private string _title;
        private string _driveLabel;
        private string _topProcessLabel;
        private int _maxSamples;
        private int _hoverIndex;
        private bool _isDemoData;

        public SparklineChart()
        {
            this.DoubleBuffered = true;
            this.SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);

            _driveSeries = new List<double>();
            _topProcessSeries = new List<double>();
            _dangerThresholdMbPerSec = 20.0;
            _title = "Escritura en disco (MB/s · últimos 120 s)";
            _driveLabel = "Disco C: total";
            _topProcessLabel = "Proceso líder";
            _maxSamples = 120;
            _hoverIndex = -1;
            _isDemoData = false;

            this.BackColor = Theme.BgSurface;
            this.ForeColor = Theme.TextPrimary;
            this.MinimumSize = new Size(320, 140);
        }

        public double DangerThresholdMbPerSec
        {
            get { return _dangerThresholdMbPerSec; }
            set
            {
                _dangerThresholdMbPerSec = value > 0.1 ? value : 0.1;
                this.Invalidate();
            }
        }

        public string Title
        {
            get { return _title; }
            set
            {
                _title = value ?? string.Empty;
                this.Invalidate();
            }
        }

        public string TopProcessLabel
        {
            get { return _topProcessLabel; }
            set
            {
                _topProcessLabel = value ?? "Proceso líder";
                this.Invalidate();
            }
        }

        public bool IsDemoData
        {
            get { return _isDemoData; }
            set
            {
                _isDemoData = value;
                this.Invalidate();
            }
        }

        public void SetData(List<double> driveMbPerSec, List<double> topProcessMbPerSec, double dangerThresholdMbPerSec)
        {
            _driveSeries = driveMbPerSec != null ? new List<double>(driveMbPerSec) : new List<double>();
            _topProcessSeries = topProcessMbPerSec != null ? new List<double>(topProcessMbPerSec) : new List<double>();
            _dangerThresholdMbPerSec = dangerThresholdMbPerSec > 0.1 ? dangerThresholdMbPerSec : 0.1;

            if (_driveSeries.Count > _maxSamples)
            {
                _driveSeries.RemoveRange(0, _driveSeries.Count - _maxSamples);
            }
            if (_topProcessSeries.Count > _maxSamples)
            {
                _topProcessSeries.RemoveRange(0, _topProcessSeries.Count - _maxSamples);
            }
            this.Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Rectangle plot = GetPlotRect();
            int count = Math.Max(_driveSeries.Count, _topProcessSeries.Count);
            if (count >= 2 && plot.Contains(e.Location))
            {
                double ratio = (double)(e.X - plot.Left) / Math.Max(1, plot.Width);
                int idx = (int)Math.Round(ratio * (_maxSamples - 1));
                int offset = _maxSamples - count;
                int seriesIdx = idx - offset;
                if (seriesIdx >= 0 && seriesIdx < count)
                {
                    if (_hoverIndex != seriesIdx)
                    {
                        _hoverIndex = seriesIdx;
                        this.Invalidate();
                    }
                    return;
                }
            }
            if (_hoverIndex != -1)
            {
                _hoverIndex = -1;
                this.Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverIndex != -1)
            {
                _hoverIndex = -1;
                this.Invalidate();
            }
        }

        private Rectangle GetPlotRect()
        {
            int left = 44;
            int right = 16;
            int top = 36;
            int bottom = 24;
            return new Rectangle(left, top, Math.Max(10, this.Width - left - right), Math.Max(10, this.Height - top - bottom));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.BgSurface);

            Rectangle cardBounds = new Rectangle(0, 0, this.Width - 1, this.Height - 1);
            using (GraphicsPath cardPath = Theme.CreateRoundedRect(cardBounds, 8))
            using (SolidBrush bgBrush = new SolidBrush(Theme.BgSurface))
            using (Pen borderPen = new Pen(Theme.BorderSubtle))
            {
                g.FillPath(bgBrush, cardPath);
                g.DrawPath(borderPen, cardPath);
            }

            Rectangle plot = GetPlotRect();

            // Título y badge opcional DEMO
            Size titleSize = TextRenderer.MeasureText(g, _title, Theme.FontSection, new Size(500, 20), TextFormatFlags.SingleLine);
            int titleWidth = titleSize.Width + 10;
            TextRenderer.DrawText(
                g,
                _title,
                Theme.FontSection,
                new Rectangle(14, 8, Math.Min(440, titleWidth), 20),
                Theme.TextPrimary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);

            if (_isDemoData)
            {
                int demoX = 14 + Math.Min(440, titleWidth) + 8;
                Rectangle demoRect = new Rectangle(demoX, 9, 86, 18);
                using (GraphicsPath demoPath = Theme.CreateRoundedRect(demoRect, 4))
                using (SolidBrush demoBg = new SolidBrush(Color.FromArgb(40, Theme.AccentAmber.R, Theme.AccentAmber.G, Theme.AccentAmber.B)))
                using (Pen demoBorder = new Pen(Color.FromArgb(140, Theme.AccentAmber.R, Theme.AccentAmber.G, Theme.AccentAmber.B)))
                {
                    g.FillPath(demoBg, demoPath);
                    g.DrawPath(demoBorder, demoPath);
                }
                TextRenderer.DrawText(
                    g,
                    "VISTA DEMO",
                    Theme.FontSmallBold,
                    demoRect,
                    Theme.AccentAmber,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }

            // Leyenda alineada a la derecha
            DrawLegend(g);

            // Escala vertical
            double maxValue = _dangerThresholdMbPerSec * 1.25;
            for (int i = 0; i < _driveSeries.Count; i++)
            {
                if (_driveSeries[i] > maxValue)
                {
                    maxValue = _driveSeries[i];
                }
            }
            for (int i = 0; i < _topProcessSeries.Count; i++)
            {
                if (_topProcessSeries[i] > maxValue)
                {
                    maxValue = _topProcessSeries[i];
                }
            }
            if (maxValue < 10.0)
            {
                maxValue = 10.0;
            }
            else
            {
                maxValue = Math.Ceiling(maxValue / 5.0) * 5.0 * 1.08;
            }

            // Fondo del área de trazado
            using (SolidBrush plotBg = new SolidBrush(Color.FromArgb(20, 24, 32)))
            {
                g.FillRectangle(plotBg, plot);
            }

            // Cuadrícula horizontal (formato uniforme en todo el eje Y)
            bool useDecimals = (maxValue < 10.0);
            int gridLines = 4;
            using (Pen gridPen = new Pen(Color.FromArgb(40, 48, 62), 1f))
            {
                for (int i = 0; i <= gridLines; i++)
                {
                    float y = plot.Top + (plot.Height * (float)i / gridLines);
                    g.DrawLine(gridPen, plot.Left, y, plot.Right, y);

                    double val = maxValue * (1.0 - (double)i / gridLines);
                    string label = useDecimals ? string.Format("{0:0.0}", val) : string.Format("{0:0}", Math.Round(val));
                    TextRenderer.DrawText(
                        g,
                        label,
                        Theme.FontSmall,
                        new Rectangle(4, (int)y - 8, plot.Left - 10, 16),
                        Theme.TextMuted,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                }
            }

            // Escala vertical (la unidad MB/s está en el título para evitar solapes)

            // Eje X (-120s .. Ahora)
            string[] timeLabels = new string[] { "-120 s", "-90 s", "-60 s", "-30 s", "Ahora" };
            using (Pen tickPen = new Pen(Color.FromArgb(48, 56, 70), 1f))
            {
                for (int i = 0; i < timeLabels.Length; i++)
                {
                    float x = plot.Left + (plot.Width * (float)i / (timeLabels.Length - 1));
                    g.DrawLine(tickPen, x, plot.Top, x, plot.Bottom);
                    TextFormatFlags align = TextFormatFlags.HorizontalCenter;
                    int tx = (int)x - 24;
                    if (i == 0)
                    {
                        tx = (int)x - 4;
                        align = TextFormatFlags.Left;
                    }
                    else if (i == timeLabels.Length - 1)
                    {
                        tx = (int)x - 42;
                        align = TextFormatFlags.Right;
                    }
                    TextRenderer.DrawText(
                        g,
                        timeLabels[i],
                        Theme.FontSmall,
                        new Rectangle(tx, plot.Bottom + 5, 48, 16),
                        Theme.TextMuted,
                        align | TextFormatFlags.VerticalCenter);
                }
            }

            // Línea de umbral de peligro
            if (_dangerThresholdMbPerSec <= maxValue)
            {
                float thresholdY = plot.Bottom - (float)((_dangerThresholdMbPerSec / maxValue) * plot.Height);
                using (Pen dangerPen = new Pen(Color.FromArgb(210, Theme.AccentRed.R, Theme.AccentRed.G, Theme.AccentRed.B), 1.3f))
                {
                    dangerPen.DashStyle = DashStyle.Dash;
                    g.DrawLine(dangerPen, plot.Left, thresholdY, plot.Right, thresholdY);
                }
                string threshLabel = string.Format("Umbral {0:0.#} MB/s", _dangerThresholdMbPerSec);
                Size threshSize = TextRenderer.MeasureText(threshLabel, Theme.FontSmallBold);
                Rectangle tagRect = new Rectangle(plot.Right - threshSize.Width - 6, Math.Max(plot.Top + 2, (int)thresholdY - 17), threshSize.Width + 4, 15);
                using (SolidBrush tagBg = new SolidBrush(Color.FromArgb(190, 24, 28, 36)))
                {
                    g.FillRectangle(tagBg, tagRect);
                }
                TextRenderer.DrawText(g, threshLabel, Theme.FontSmallBold, tagRect, Theme.AccentRed, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }

            // Borde sutil del área de trazado
            using (Pen plotBorder = new Pen(Theme.BorderSubtle))
            {
                g.DrawRectangle(plotBorder, plot);
            }

            // Trazado de series
            int driveCount = _driveSeries.Count;
            if (driveCount >= 2)
            {
                PointF[] drivePts = BuildPoints(_driveSeries, plot, maxValue);
                Color lastColor = _driveSeries[driveCount - 1] >= _dangerThresholdMbPerSec
                    ? Theme.AccentRed
                    : Theme.AccentCyan;

                using (GraphicsPath fillPath = new GraphicsPath())
                {
                    fillPath.AddLines(drivePts);
                    fillPath.AddLine(drivePts[drivePts.Length - 1].X, plot.Bottom, drivePts[0].X, plot.Bottom);
                    fillPath.CloseFigure();

                    using (LinearGradientBrush fillBrush = new LinearGradientBrush(
                        plot,
                        Color.FromArgb(88, lastColor.R, lastColor.G, lastColor.B),
                        Color.FromArgb(8, lastColor.R, lastColor.G, lastColor.B),
                        LinearGradientMode.Vertical))
                    {
                        g.FillPath(fillBrush, fillPath);
                    }
                }

                using (Pen linePen = new Pen(lastColor, 2.0f))
                {
                    linePen.LineJoin = LineJoin.Round;
                    g.DrawLines(linePen, drivePts);
                }
            }
            else if (driveCount == 1)
            {
                PointF pt = BuildSinglePoint(_driveSeries[0], plot, maxValue);
                using (SolidBrush b = new SolidBrush(Theme.AccentCyan))
                {
                    g.FillEllipse(b, pt.X - 3, pt.Y - 3, 6, 6);
                }
            }

            if (_topProcessSeries.Count >= 2)
            {
                PointF[] procPts = BuildPoints(_topProcessSeries, plot, maxValue);
                using (Pen procPen = new Pen(Theme.AccentPurple, 1.8f))
                {
                    procPen.LineJoin = LineJoin.Round;
                    g.DrawLines(procPen, procPts);
                }
            }

            // Mensaje si todavía no hay suficientes datos
            if (driveCount < 2 && _topProcessSeries.Count < 2)
            {
                TextRenderer.DrawText(
                    g,
                    "Recopilando muestras de escritura en tiempo real...",
                    Theme.FontBody,
                    plot,
                    Theme.TextMuted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }

            // Cursor interactivo / tooltip en hover
            DrawHoverOverlay(g, plot, maxValue);
        }

        private void DrawLegend(Graphics g)
        {
            int rightEdge = this.Width - 18;
            int y = 11;

            string lblThresh = "Umbral alerta";
            string lblProc = _topProcessLabel;
            string lblDrive = _driveLabel;

            int wThresh = TextRenderer.MeasureText(lblThresh, Theme.FontSmall).Width + 20;
            int wProc = Math.Min(180, TextRenderer.MeasureText(lblProc, Theme.FontSmall).Width + 20);
            int wDrive = TextRenderer.MeasureText(lblDrive, Theme.FontSmall).Width + 20;

            int x = rightEdge - wThresh;
            using (Pen p = new Pen(Theme.AccentRed, 1.8f))
            {
                p.DashStyle = DashStyle.Dash;
                g.DrawLine(p, x, y + 7, x + 14, y + 7);
            }
            TextRenderer.DrawText(g, lblThresh, Theme.FontSmall, new Rectangle(x + 17, y - 1, wThresh - 16, 16), Theme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);

            x -= (wProc + 12);
            using (Pen p = new Pen(Theme.AccentPurple, 2.2f))
            {
                g.DrawLine(p, x, y + 7, x + 14, y + 7);
            }
            TextRenderer.DrawText(g, lblProc, Theme.FontSmall, new Rectangle(x + 17, y - 1, wProc - 16, 16), Theme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

            x -= (wDrive + 12);
            using (SolidBrush b = new SolidBrush(Theme.AccentCyan))
            {
                g.FillRectangle(b, x, y + 3, 12, 8);
            }
            TextRenderer.DrawText(g, lblDrive, Theme.FontSmall, new Rectangle(x + 16, y - 1, wDrive - 14, 16), Theme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        }

        private PointF[] BuildPoints(List<double> series, Rectangle plot, double maxValue)
        {
            int count = series.Count;
            PointF[] pts = new PointF[count];
            int offset = Math.Max(0, _maxSamples - count);
            for (int i = 0; i < count; i++)
            {
                float x = plot.Left + (plot.Width * (float)(offset + i) / Math.Max(1, _maxSamples - 1));
                double v = series[i];
                if (v < 0) v = 0;
                if (v > maxValue) v = maxValue;
                float y = plot.Bottom - (float)((v / maxValue) * plot.Height);
                pts[i] = new PointF(x, y);
            }
            return pts;
        }

        private PointF BuildSinglePoint(double value, Rectangle plot, double maxValue)
        {
            double v = value;
            if (v < 0) v = 0;
            if (v > maxValue) v = maxValue;
            float y = plot.Bottom - (float)((v / maxValue) * plot.Height);
            return new PointF(plot.Right, y);
        }

        private void DrawHoverOverlay(Graphics g, Rectangle plot, double maxValue)
        {
            if (_hoverIndex < 0)
            {
                return;
            }
            int count = Math.Max(_driveSeries.Count, _topProcessSeries.Count);
            if (_hoverIndex >= count)
            {
                return;
            }

            int offset = Math.Max(0, _maxSamples - count);
            float x = plot.Left + (plot.Width * (float)(offset + _hoverIndex) / Math.Max(1, _maxSamples - 1));

            using (Pen guide = new Pen(Color.FromArgb(120, Theme.TextSecondary.R, Theme.TextSecondary.G, Theme.TextSecondary.B), 1f))
            {
                guide.DashStyle = DashStyle.Dot;
                g.DrawLine(guide, x, plot.Top, x, plot.Bottom);
            }

            double driveVal = _hoverIndex < _driveSeries.Count ? _driveSeries[_hoverIndex] : 0;
            double procVal = _hoverIndex < _topProcessSeries.Count ? _topProcessSeries[_hoverIndex] : 0;
            int secondsAgo = count - 1 - _hoverIndex;

            float dy = plot.Bottom - (float)((Math.Min(maxValue, Math.Max(0, driveVal)) / maxValue) * plot.Height);
            using (SolidBrush db = new SolidBrush(Theme.AccentCyan))
            {
                g.FillEllipse(db, x - 3.5f, dy - 3.5f, 7f, 7f);
            }

            string tip = string.Format("Hace {0}s  |  Disco C: {1:0.00} MB/s  |  Líder: {2:0.00} MB/s", secondsAgo, driveVal, procVal);
            Size sz = TextRenderer.MeasureText(tip, Theme.FontSmallBold);
            int boxW = sz.Width + 14;
            int boxH = 22;
            int boxX = (int)x - boxW / 2;
            if (boxX < plot.Left + 4) boxX = plot.Left + 4;
            if (boxX + boxW > plot.Right - 4) boxX = plot.Right - boxW - 4;
            Rectangle box = new Rectangle(boxX, plot.Top + 6, boxW, boxH);
            using (GraphicsPath p = Theme.CreateRoundedRect(box, 4))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(225, 16, 18, 24)))
            using (Pen pen = new Pen(Theme.BorderStrong))
            {
                g.FillPath(b, p);
                g.DrawPath(pen, p);
            }
            TextRenderer.DrawText(g, tip, Theme.FontSmallBold, box, Theme.TextPrimary, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }
}
