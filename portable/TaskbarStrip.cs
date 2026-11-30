using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using System.Windows.Forms;

namespace WirelessDeviceBatteryMonitor.Portable
{
    internal sealed class TaskbarStrip : Form
    {
        private readonly DeviceButton[] buttons;
        private readonly ToolTip tooltips = new ToolTip();

        internal TaskbarStrip(string[] labels, ContextMenuStrip menu, Action openPanel)
        {
            Text = "Заряд пристроїв · панель завдань";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = Color.FromArgb(43, 44, 53);

            buttons = new DeviceButton[labels.Length];
            for (int index = 0; index < buttons.Length; index++)
            {
                var button = new DeviceButton(index)
                {
                    AccessibleName = labels[index], BackColor = BackColor, ContextMenuStrip = menu
                };
                button.Click += (sender, args) => openPanel();
                tooltips.SetToolTip(button, labels[index]);
                Controls.Add(button);
                buttons[index] = button;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                const int NoActivate = 0x08000000;
                const int ToolWindow = 0x80;
                var parameters = base.CreateParams;
                parameters.ExStyle |= NoActivate | ToolWindow;
                return parameters;
            }
        }

        internal void Place(Rectangle rectangle)
        {
            if (Size != rectangle.Size)
            {
                Bounds = rectangle;
                using (var shape = BatteryPopup.Rounded(ClientRectangle, 7f * Height / 30))
                {
                    var old = Region;
                    Region = new Region(shape);
                    if (old != null) old.Dispose();
                }

                for (int index = 0; index < buttons.Length; index++)
                {
                    int left = index * ClientSize.Width / buttons.Length;
                    int right = (index + 1) * ClientSize.Width / buttons.Length;
                    buttons[index].Bounds = new Rectangle(left, 0, right - left, ClientSize.Height);
                }
            }
            else if (Location != rectangle.Location) Location = rectangle.Location;

            if (!Visible) Show();
        }

        internal void SetReading(int index, Reading reading, string tooltip)
        {
            var button = buttons[index];
            button.Reading = reading;
            button.AccessibleName = tooltip;
            tooltips.SetToolTip(button, tooltip);
            button.Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) tooltips.Dispose();
            base.Dispose(disposing);
        }

        private sealed class DeviceButton : Button
        {
            private readonly int index;
            internal Reading Reading;

            internal DeviceButton(int index)
            {
                this.index = index;
                FlatStyle = FlatStyle.Flat;
                FlatAppearance.BorderSize = 0;
                DoubleBuffered = true;
                Cursor = Cursors.Hand;
            }

            protected override void OnPaint(PaintEventArgs args)
            {
                var g = args.Graphics;
                g.Clear(BackColor);
                if (ClientRectangle.Contains(PointToClient(MousePosition)))
                {
                    using (var hover = new SolidBrush(Color.FromArgb(65, 68, 82)))
                        g.FillRectangle(hover, ClientRectangle);
                }

                float size = Math.Min(ClientSize.Width - 4, ClientSize.Height - 1);
                if (size <= 0) return;
                var state = g.Save();
                g.TranslateTransform((ClientSize.Width - size) / 2, (ClientSize.Height - size) / 2);
                g.ScaleTransform(size / 32, size / 32);
                Tray.DrawDeviceIcon(g, index, Reading);
                g.Restore(state);
            }

            protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); Invalidate(); }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Invalidate(); }
        }

        internal static Rectangle FindSpace()
        {
            IntPtr taskbar = FindWindow("Shell_TrayWnd", null);
            if (taskbar == IntPtr.Zero || !IsWindowVisible(taskbar)) return Rectangle.Empty;

            NativeRect taskbarRect;
            if (!GetWindowRect(taskbar, out taskbarRect)) return Rectangle.Empty;
            Rectangle screen = Screen.FromHandle(taskbar).Bounds;
            Rectangle bar = Rectangle.Intersect(taskbarRect.ToRectangle(), screen);
            if (bar.Width <= bar.Height || bar.Height < 26 || IsFullscreen(taskbar, screen)) return Rectangle.Empty;

            IntPtr tray = FindWindowEx(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
            NativeRect trayRect;
            if (tray == IntPtr.Zero || !IsWindowVisible(tray) || !GetWindowRect(tray, out trayRect)) return Rectangle.Empty;
            var trayBounds = trayRect.ToRectangle();
            if (trayBounds.Left < bar.Left || !trayBounds.IntersectsWith(bar)) return Rectangle.Empty;

            uint dpi = GetDpiForWindow(taskbar);
            float scale = dpi > 0 ? dpi / 96f : 1f;
            int width = (int)Math.Round(114 * scale);
            int height = Math.Min(bar.Height - 2, (int)Math.Round(38 * scale));
            int gap = (int)Math.Round(4 * scale);
            var slot = new Rectangle(trayBounds.Left - gap - width, bar.Top + (bar.Height - height) / 2, width, height);
            if (!bar.Contains(slot)) return Rectangle.Empty;

            try
            {
                var elements = AutomationElement.FromHandle(taskbar);
                var request = new CacheRequest();
                request.Add(AutomationElement.BoundingRectangleProperty);
                request.Add(AutomationElement.IsOffscreenProperty);
                var controls = new OrCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.RadioButton),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.SplitButton),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Group));

                bool foundVisibleControl = false;
                using (request.Activate())
                foreach (AutomationElement control in elements.FindAll(TreeScope.Descendants, controls))
                {
                    var bounds = control.Cached.BoundingRectangle;
                    if (control.Cached.IsOffscreen || bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0)
                        continue;
                    if (bounds.Bottom <= bar.Top || bounds.Top >= bar.Bottom) continue;
                    foundVisibleControl = true;
                    if (bounds.Right > slot.Left && bounds.Left < slot.Right &&
                        bounds.Bottom > slot.Top && bounds.Top < slot.Bottom) return Rectangle.Empty;
                }

                NativeRect currentTray, currentTaskbar;
                return foundVisibleControl && GetWindowRect(taskbar, out currentTaskbar) &&
                    currentTaskbar.ToRectangle() == taskbarRect.ToRectangle() &&
                    GetWindowRect(tray, out currentTray) && currentTray.ToRectangle() == trayBounds && !IsFullscreen(taskbar, screen)
                    ? slot : Rectangle.Empty;
            }
            catch (ElementNotAvailableException) { return Rectangle.Empty; }
            catch (InvalidOperationException) { return Rectangle.Empty; }
            catch (ArgumentException) { return Rectangle.Empty; }
            catch (COMException) { return Rectangle.Empty; }
            catch (UnauthorizedAccessException) { return Rectangle.Empty; }
        }

        private static bool IsFullscreen(IntPtr taskbar, Rectangle screen)
        {
            IntPtr foreground = GetForegroundWindow();
            NativeRect bounds;
            if (foreground == IntPtr.Zero || foreground == taskbar || !GetWindowRect(foreground, out bounds) ||
                !bounds.ToRectangle().Contains(screen)) return false;
            var name = new StringBuilder(128);
            GetClassName(foreground, name, name.Capacity);
            return name.ToString() != "Progman" && name.ToString() != "WorkerW";
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            internal int Left, Top, Right, Bottom;
            internal Rectangle ToRectangle() { return Rectangle.FromLTRB(Left, Top, Right, Bottom); }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string name, string title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string name, string title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr window, StringBuilder name, int size);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr window, out NativeRect bounds);
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr window);
    }
}
