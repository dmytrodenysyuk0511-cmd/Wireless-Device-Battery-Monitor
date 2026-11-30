using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace WirelessDeviceBatteryMonitor.Portable
{
    internal sealed class BatteryPopup : Form
    {
        private static readonly string[] ShortNames =
        {
            "Bloody R72 Ultra", "Hellyberry HK60 Wireless", "GAMEPRO Genesis Mercury Pro"
        };
        private readonly DeviceTile[] tiles = new DeviceTile[ShortNames.Length];
        private readonly Button refreshButton;
        private readonly ToolTip tips = new ToolTip();
        private readonly bool light;
        private readonly Color textColor;
        private readonly Color lineColor;

        internal BatteryPopup(Action refresh)
        {
            light = !SystemInformation.HighContrast && Equals(Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "SystemUsesLightTheme", 0), 1);
            textColor = light ? Color.FromArgb(24, 34, 48) : Color.FromArgb(242, 246, 251);
            lineColor = light ? Color.FromArgb(210, 218, 229) : Color.FromArgb(59, 71, 89);
            BackColor = light ? Color.FromArgb(246, 248, 252) : Color.FromArgb(21, 27, 38);
            Text = "Заряд пристроїв";
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            FormBorderStyle = FormBorderStyle.None;
            ClientSize = new Size(360, 268);
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            DoubleBuffered = true;
            KeyPreview = true;

            var header = new Label
            {
                AutoSize = false, Bounds = new Rectangle(18, 15, 247, 33), Text = Text,
                ForeColor = textColor, TextAlign = ContentAlignment.MiddleLeft, Font = Styles.Title
            };
            Controls.Add(header);
            refreshButton = AddButton("↻", "Оновити заряд", 273, refresh);
            AddButton("×", "Закрити панель", 312, Hide);
            for (int i = 0; i < tiles.Length; i++)
            {
                tiles[i] = new DeviceTile(i, ShortNames[i], light)
                {
                    Bounds = new Rectangle(14, 57 + 67 * i, 332, 60)
                };
                Controls.Add(tiles[i]);
            }
        }

        private Button AddButton(string symbol, string label, int x, Action action)
        {
            var button = new Button
            {
                Bounds = new Rectangle(x, 15, 34, 31), Text = symbol, AccessibleName = label,
                FlatStyle = FlatStyle.Flat, ForeColor = textColor, BackColor = BackColor,
                Font = Styles.Button, Cursor = Cursors.Hand, UseVisualStyleBackColor = false
            };
            button.FlatAppearance.BorderColor = lineColor;
            button.FlatAppearance.MouseOverBackColor = light ? Color.FromArgb(227, 234, 244) : Color.FromArgb(38, 49, 66);
            button.Click += (sender, args) => action();
            Controls.Add(button);
            tips.SetToolTip(button, label);
            return button;
        }

        internal void ShowAt(Point anchor)
        {
            var monitor = Screen.FromPoint(anchor);
            Rectangle area = monitor.WorkingArea;
            Rectangle bounds = monitor.Bounds;
            int x = anchor.X - Width / 2;
            int y = anchor.Y - Height - 10;
            if (area.Top > bounds.Top) y = Math.Max(area.Top, anchor.Y) + 10;
            if (area.Left > bounds.Left) x = area.Left + 10;
            if (area.Right < bounds.Right) x = area.Right - Width - 10;
            if (area.Left > bounds.Left || area.Right < bounds.Right) y = anchor.Y - Height / 2;
            Location = new Point(
                Math.Max(area.Left + 7, Math.Min(x, area.Right - Width - 7)),
                Math.Max(area.Top + 7, Math.Min(y, area.Bottom - Height - 7)));
            if (!Visible) Show();
            BringToFront();
            Activate();
        }

        internal void SetReadings(Reading[] readings)
        {
            for (int i = 0; i < tiles.Length; i++) tiles[i].SetReading(readings[i]);
        }

        internal void SetRefreshing(bool busy)
        {
            refreshButton.Enabled = !busy;
            refreshButton.Text = busy ? "…" : "↻";
        }

        protected override CreateParams CreateParams
        {
            get
            {
                const int DropShadow = 0x20000;
                var parameters = base.CreateParams;
                parameters.ClassStyle |= DropShadow;
                return parameters;
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (ClientSize.Width < 30 || ClientSize.Height < 30) return;
            using (var path = Rounded(ClientRectangle, 14))
            {
                var old = Region;
                Region = new Region(path);
                if (old != null) old.Dispose();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var edge = new Pen(lineColor))
            using (var path = Rounded(new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), 14))
                e.Graphics.DrawPath(edge, path);
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (IsHandleCreated && Visible)
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    if (!IsDisposed && Visible && GetForegroundWindow() != Handle) Hide();
                });
            }
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        protected override bool ProcessCmdKey(ref Message message, Keys key)
        {
            if (key != Keys.Escape) return base.ProcessCmdKey(ref message, key);
            Hide();
            return true;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) tips.Dispose();
            base.Dispose(disposing);
        }

        internal static Color SignalColor(Reading reading)
        {
            if (reading == null || !reading.Percent.HasValue) return Color.FromArgb(123, 138, 159);
            if (reading.Charge == Charge.Charging || reading.Charge == Charge.Full) return Color.FromArgb(98, 173, 248);
            if (reading.Percent.Value <= 20) return Color.FromArgb(248, 131, 106);
            return Color.FromArgb(99, 207, 157);
        }

        internal static GraphicsPath Rounded(RectangleF rectangle, float radius)
        {
            float d = 2 * radius;
            var path = new GraphicsPath();
            path.AddArc(rectangle.Left, rectangle.Top, d, d, 180, 90);
            path.AddArc(rectangle.Right - d, rectangle.Top, d, d, 270, 90);
            path.AddArc(rectangle.Right - d, rectangle.Bottom - d, d, d, 0, 90);
            path.AddArc(rectangle.Left, rectangle.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private static class Styles
        {
            internal static readonly Font Title = new Font("Segoe UI", 14, FontStyle.Bold);
            internal static readonly Font Button = new Font("Segoe UI", 12);
            internal static readonly Font Device = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            internal static readonly Font Detail = new Font("Segoe UI", 8.5f);
            internal static readonly Font Value = new Font("Segoe UI", 17, FontStyle.Bold);
        }

        private sealed class DeviceTile : Control
        {
            private readonly int index;
            private readonly string device;
            private readonly Color primary;
            private readonly Color secondary;
            private readonly Color surface;
            private readonly Color track;
            private readonly Color glyphColor;
            private Reading reading;

            internal DeviceTile(int index, string device, bool light)
            {
                this.index = index;
                this.device = device;
                DoubleBuffered = true;
                AccessibleRole = AccessibleRole.StaticText;
                AccessibleName = device;
                primary = light ? Color.FromArgb(27, 36, 50) : Color.FromArgb(239, 244, 251);
                secondary = light ? Color.FromArgb(69, 86, 109) : Color.FromArgb(173, 189, 210);
                surface = light ? Color.White : Color.FromArgb(30, 39, 53);
                track = light ? Color.FromArgb(223, 231, 242) : Color.FromArgb(55, 71, 92);
                glyphColor = light ? Color.FromArgb(46, 85, 139) : Color.FromArgb(177, 207, 247);
            }

            internal void SetReading(Reading value)
            {
                reading = value;
                AccessibleName = device + " · " + Tray.Describe(reading);
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float scale = Height / 60f;
                using (var card = Rounded(ClientRectangle, 11 * scale))
                using (var tile = new SolidBrush(surface)) g.FillPath(tile, card);
                using (var iconSurface = Rounded(new RectangleF(10 * scale, 12 * scale, 36 * scale, 36 * scale), 9 * scale))
                using (var brush = new SolidBrush(track)) g.FillPath(brush, iconSurface);

                var saved = g.Save();
                g.ScaleTransform(scale, scale);
                using (var pen = new Pen(glyphColor, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    DrawDeviceGlyph(g, index, pen);
                g.Restore(saved);

                int left = (int)(56 * scale);
                int right = Width - (int)(13 * scale);
                int nameWidth = right - left - (int)(57 * scale);
                const TextFormatFlags oneLine = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
                TextRenderer.DrawText(g, device, Styles.Device, new Rectangle(left, (int)(10 * scale), nameWidth,
                    (int)(22 * scale)), primary, oneLine);
                int? percent = reading == null ? null : reading.Percent;
                TextRenderer.DrawText(g, percent.HasValue ? percent.Value + "%" : "—", Styles.Value,
                    new Rectangle(right - (int)(59 * scale), (int)(6 * scale), (int)(59 * scale), (int)(30 * scale)),
                    percent.HasValue ? primary : secondary, oneLine | TextFormatFlags.Right | TextFormatFlags.NoPadding);

                string detail = !percent.HasValue ? Tray.Describe(reading) : reading.Note ??
                    (reading.Charge == Charge.Charging ? "Заряджається" : reading.Charge == Charge.Full ? "Заряджено" : null);
                if (detail != null)
                    TextRenderer.DrawText(g, detail, Styles.Detail, new Rectangle(left, (int)(34 * scale), right - left,
                        (int)(20 * scale)), secondary, oneLine);
                else
                {
                    float barWidth = right - left;
                    var bar = new RectangleF(left, 40 * scale, barWidth, 7 * scale);
                    using (var background = Rounded(bar, 3.5f * scale))
                    using (var brush = new SolidBrush(track)) g.FillPath(brush, background);
                    if (percent.GetValueOrDefault() > 0)
                    {
                        bar.Width = Math.Max(7 * scale, barWidth * percent.Value / 100);
                        using (var foreground = Rounded(bar, 3.5f * scale))
                        using (var brush = new SolidBrush(SignalColor(reading))) g.FillPath(brush, foreground);
                    }
                }
            }

        }

        internal static void DrawDeviceGlyph(Graphics g, int index, Pen pen)
        {
            if (index == 0)
            {
                using (var outline = Rounded(new RectangleF(21, 20, 14, 20), 7)) g.DrawPath(pen, outline);
                g.DrawLine(pen, 28, 23, 28, 28);
            }
            else if (index == 1)
            {
                using (var outline = Rounded(new RectangleF(18, 23, 20, 14), 3)) g.DrawPath(pen, outline);
                g.DrawLine(pen, 22, 28, 23, 28);
                g.DrawLine(pen, 27, 28, 28, 28);
                g.DrawLine(pen, 32, 28, 34, 28);
                g.DrawLine(pen, 23, 32, 33, 32);
            }
            else
            {
                g.DrawArc(pen, 19, 20, 18, 18, 180, 180);
                g.DrawLine(pen, 19, 29, 19, 34);
                g.DrawLine(pen, 37, 29, 37, 34);
                using (var left = Rounded(new RectangleF(19, 30, 4.5f, 9), 2)) g.DrawPath(pen, left);
                using (var right = Rounded(new RectangleF(32.5f, 30, 4.5f, 9), 2)) g.DrawPath(pen, right);
            }
        }
    }
}
