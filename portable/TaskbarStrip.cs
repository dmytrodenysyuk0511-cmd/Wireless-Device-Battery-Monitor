using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

namespace WirelessDeviceBatteryMonitor.Portable
{
    internal sealed class TaskbarStrip : Form
    {
        private readonly DeviceButton[] buttons;
        private readonly ToolTip tooltips = new ToolTip();
        private readonly ForegroundEvent foregroundChanged;
        private readonly IntPtr foregroundHook;
        internal Rectangle LastPlacement { get; private set; }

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

            const uint SystemForeground = 3;
            const uint SkipOwnProcess = 2;
            foregroundChanged = OnForegroundChanged;
            foregroundHook = SetWinEventHook(SystemForeground, SystemForeground, IntPtr.Zero,
                foregroundChanged, 0, 0, SkipOwnProcess);
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                const int ToolWindow = 0x80;
                var parameters = base.CreateParams;
                parameters.ExStyle |= ToolWindow;
                return parameters;
            }
        }

        internal void Place(Rectangle rectangle)
        {
            LastPlacement = rectangle;
            // Keep a pressed button under the pointer until it can receive MouseUp.
            if (Visible && MouseButtons != MouseButtons.None && Bounds.Contains(MousePosition)) return;
            Rectangle placement = DisplayPlacement(rectangle);
            if (Size != placement.Size)
            {
                Bounds = placement;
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
            else if (Location != placement.Location) Location = placement.Location;

            if (!Visible) Show();
        }

        private void OnForegroundChanged(IntPtr hook, uint eventType, IntPtr window, int objectId, int childId,
            uint eventThread, uint time)
        {
            if (!IsDisposed && Visible && !LastPlacement.IsEmpty && IsStartSurface(window)) Place(LastPlacement);
        }

        private static Rectangle DisplayPlacement(Rectangle rectangle)
        {
            IntPtr foreground = GetForegroundWindow();
            if (!IsStartSurface(foreground)) return rectangle;

            // The shell's foreground band can cover the taskbar during Start. Use the adjacent screen area.
            IntPtr taskbar = FindWindow("Shell_TrayWnd", null);
            NativeRect taskbarRect, foregroundRect;
            if (taskbar == IntPtr.Zero || !GetWindowRect(taskbar, out taskbarRect) ||
                !GetWindowRect(foreground, out foregroundRect)) return rectangle;
            var bar = taskbarRect.ToRectangle();
            var screen = Screen.FromHandle(taskbar).Bounds;
            var next = rectangle;
            next.Y = bar.Top < screen.Top + screen.Height / 2 ? bar.Bottom + 4 : bar.Top - rectangle.Height - 4;
            return screen.Contains(next) && !foregroundRect.ToRectangle().IntersectsWith(next) ? next : rectangle;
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
            if (disposing)
            {
                if (foregroundHook != IntPtr.Zero) UnhookWinEvent(foregroundHook);
                tooltips.Dispose();
            }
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

        internal static Rectangle FindSpace(Rectangle previous)
        {
            IntPtr taskbar = FindWindow("Shell_TrayWnd", null);
            if (taskbar == IntPtr.Zero || !IsWindowVisible(taskbar)) return Rectangle.Empty;

            NativeRect taskbarRect;
            if (!GetWindowRect(taskbar, out taskbarRect)) return Rectangle.Empty;
            Rectangle screen = Screen.FromHandle(taskbar).Bounds;
            Rectangle bar = Rectangle.Intersect(taskbarRect.ToRectangle(), screen);
            if (bar.Width <= bar.Height || bar.Height < 26) return Rectangle.Empty;

            IntPtr foreground = GetForegroundWindow();
            bool canRetain = !previous.IsEmpty && bar.Contains(previous);
            // Start and Search temporarily hide Explorer's notification area and accessibility providers.
            if (canRetain && IsStartSurface(foreground)) return previous;
            if (IsFullscreen(taskbar, screen, foreground)) return Rectangle.Empty;

            IntPtr tray = FindWindowEx(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
            NativeRect trayRect;
            if (tray == IntPtr.Zero || !IsWindowVisible(tray) || !GetWindowRect(tray, out trayRect))
                return canRetain && (foreground == taskbar || IsStartSurface(GetForegroundWindow())) ? previous : Rectangle.Empty;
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
                IntPtr currentForeground = GetForegroundWindow();
                if (currentForeground != foreground && canRetain && IsStartSurface(currentForeground)) return previous;
                return foundVisibleControl && GetWindowRect(taskbar, out currentTaskbar) &&
                    currentTaskbar.ToRectangle() == taskbarRect.ToRectangle() &&
                    GetWindowRect(tray, out currentTray) && currentTray.ToRectangle() == trayBounds &&
                    !IsFullscreen(taskbar, screen, currentForeground)
                    ? slot : Rectangle.Empty;
            }
            catch (ElementNotAvailableException) { return Rectangle.Empty; }
            catch (InvalidOperationException) { return Rectangle.Empty; }
            catch (ArgumentException) { return Rectangle.Empty; }
            catch (COMException) { return Rectangle.Empty; }
            catch (UnauthorizedAccessException) { return Rectangle.Empty; }
        }

        private static bool IsStartSurface(IntPtr window)
        {
            int processId;
            if (window == IntPtr.Zero || GetWindowThreadProcessId(window, out processId) == 0) return false;
            const uint QueryLimitedInformation = 0x1000;
            using (var process = OpenProcess(QueryLimitedInformation, false, processId))
            {
                if (process.IsInvalid) return false;
                var image = new StringBuilder(512);
                int length = image.Capacity;
                if (!QueryFullProcessImageName(process, 0, image, ref length)) return false;
                string name = Path.GetFileNameWithoutExtension(image.ToString());
                return name.Equals("StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("SearchHost", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("SearchApp", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("SearchUI", StringComparison.OrdinalIgnoreCase);
            }
        }

        private static bool IsFullscreen(IntPtr taskbar, Rectangle screen, IntPtr foreground)
        {
            NativeRect bounds;
            if (foreground == IntPtr.Zero || foreground == taskbar || !GetWindowRect(foreground, out bounds) ||
                !bounds.ToRectangle().Contains(screen)) return false;
            var name = new StringBuilder(128);
            GetClassName(foreground, name, name.Capacity);
            return name.ToString() != "Progman" && name.ToString() != "WorkerW" && !IsStartSurface(foreground);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            internal int Left, Top, Right, Bottom;
            internal Rectangle ToRectangle() { return Rectangle.FromLTRB(Left, Top, Right, Bottom); }
        }

        private delegate void ForegroundEvent(IntPtr hook, uint eventType, IntPtr window, int objectId, int childId,
            uint eventThread, uint time);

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
        private static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);
        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr window);
        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr module, ForegroundEvent callback,
            uint processId, uint threadId, uint flags);
        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("kernel32.dll")]
        private static extern SafeProcessHandle OpenProcess(uint access, bool inheritHandle, int processId);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder image, ref int size);
    }
}
