using System;
using System.ComponentModel;
using System.Diagnostics;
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
        private static readonly int ProcessId = Process.GetCurrentProcess().Id;
        private readonly DeviceButton[] buttons;
        private readonly ToolTip tooltips = new ToolTip();
        private IntPtr taskbar;
        internal Rectangle LastPlacement { get; private set; }

        internal TaskbarStrip(string[] labels, ContextMenuStrip menu, Action openPanel)
        {
            Text = "Заряд пристроїв · панель завдань";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            TopLevel = false;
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
                const int NoParentNotify = 4;
                const int Layered = 0x80000;
                var parameters = base.CreateParams;
                // Composite the strip independently of Explorer's taskbar background.
                parameters.ExStyle |= NoParentNotify | Layered;
                parameters.Parent = taskbar;
                return parameters;
            }
        }

        internal bool Place(Rectangle rectangle)
        {
            if (rectangle.IsEmpty) return false;
            IntPtr host = FindWindow("Shell_TrayWnd", null);
            var origin = new NativePoint { X = rectangle.Left, Y = rectangle.Top };
            if (host == IntPtr.Zero || !ScreenToClient(host, ref origin)) return false;

            var placement = new Rectangle(origin.X, origin.Y, rectangle.Width, rectangle.Height);
            bool attach = host != taskbar || !IsHandleCreated || !IsWindow(Handle);
            if (!attach && Visible)
            {
                // Keep a pressed button under the pointer until it receives MouseUp.
                if (MouseButtons != MouseButtons.None && LastPlacement.Contains(MousePosition)) return true;
                SetPlacement(placement);
                LastPlacement = rectangle;
                return true;
            }

            // A child of the taskbar stays in its layer when Start covers desktop windows.
            // Match Explorer's DPI awareness while Windows creates the child.
            IntPtr context = GetWindowDpiAwarenessContext(host);
            IntPtr previousContext = context == IntPtr.Zero ? IntPtr.Zero : SetThreadDpiAwarenessContext(context);
            if (previousContext == IntPtr.Zero) return false;
            try
            {
                taskbar = host;
                SetPlacement(placement);
                if (attach && IsHandleCreated) RecreateHandle();
                if (!Visible) Show();
                const uint UseAlpha = 2;
                if (!SetLayeredWindowAttributes(Handle, 0, 255, UseAlpha)) return false;
                const uint KeepPositionAndSizeWithoutActivation = 0x13;
                SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, KeepPositionAndSizeWithoutActivation);
                LastPlacement = rectangle;
                return Visible;
            }
            catch (Win32Exception) { return false; }
            finally { SetThreadDpiAwarenessContext(previousContext); }
        }

        private void SetPlacement(Rectangle placement)
        {
            if (Bounds == placement) return;
            bool resize = Size != placement.Size;
            Bounds = placement;
            if (!resize) return;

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

        // A missing layout means Explorer is still replacing its taskbar controls.
        internal static Rectangle? FindSpace(Rectangle previous)
        {
            IntPtr taskbar = FindWindow("Shell_TrayWnd", null);
            if (taskbar == IntPtr.Zero || !IsWindowVisible(taskbar)) return Rectangle.Empty;

            NativeRect taskbarRect;
            if (!GetWindowRect(taskbar, out taskbarRect)) return null;
            Rectangle screen = Screen.FromHandle(taskbar).Bounds;
            Rectangle bar = Rectangle.Intersect(taskbarRect.ToRectangle(), screen);
            if (bar.Width <= bar.Height || bar.Height < 26) return Rectangle.Empty;

            IntPtr foreground = GetForegroundWindow();
            if (IsStartSurface(foreground)) return null;
            if (IsFullscreen(taskbar, screen, foreground)) return Rectangle.Empty;

            IntPtr tray = FindWindowEx(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
            NativeRect trayRect;
            if (tray == IntPtr.Zero || !IsWindowVisible(tray) || !GetWindowRect(tray, out trayRect))
                return null;
            var trayBounds = trayRect.ToRectangle();
            if (trayBounds.Left < bar.Left || !trayBounds.IntersectsWith(bar)) return null;

            uint dpi = GetDpiForWindow(taskbar);
            float scale = dpi > 0 ? dpi / 96f : 1f;
            int width = (int)Math.Round(114 * scale);
            int height = Math.Min(bar.Height - 2, (int)Math.Round(38 * scale));
            int gap = (int)Math.Round(4 * scale);
            var slot = new Rectangle(trayBounds.Left - gap - width, bar.Top + (bar.Height - height) / 2, width, height);
            // Leave room for a transient notification icon so it does not move the strip.
            var slotWithSpareRoom = slot;
            slotWithSpareRoom.Offset(-(int)Math.Round(32 * scale), 0);
            bool slotClear = bar.Contains(slot);
            bool spareRoomClear = bar.Contains(slotWithSpareRoom);
            bool previousClear = !previous.IsEmpty && bar.Contains(previous) && previous.Size == slot.Size &&
                previous.Top == slot.Top && previous.Right <= slot.Right;

            try
            {
                var elements = AutomationElement.FromHandle(taskbar);
                var request = new CacheRequest();
                request.Add(AutomationElement.BoundingRectangleProperty);
                request.Add(AutomationElement.IsOffscreenProperty);
                request.Add(AutomationElement.ProcessIdProperty);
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
                    if (control.Cached.ProcessId == ProcessId) continue;
                    var bounds = control.Cached.BoundingRectangle;
                    if (control.Cached.IsOffscreen || bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0)
                        continue;
                    if (bounds.Bottom <= bar.Top || bounds.Top >= bar.Bottom) continue;
                    foundVisibleControl = true;
                    if (Intersects(bounds, slot)) slotClear = false;
                    if (Intersects(bounds, slotWithSpareRoom)) spareRoomClear = false;
                    if (Intersects(bounds, previous)) previousClear = false;
                }

                NativeRect currentTray, currentTaskbar;
                IntPtr currentForeground = GetForegroundWindow();
                if (!foundVisibleControl || !GetWindowRect(taskbar, out currentTaskbar) ||
                    currentTaskbar.ToRectangle() != taskbarRect.ToRectangle() ||
                    !IsWindowVisible(tray) || !GetWindowRect(tray, out currentTray) ||
                    currentTray.ToRectangle() != trayBounds || IsStartSurface(currentForeground)) return null;
                if (IsFullscreen(taskbar, screen, currentForeground)) return Rectangle.Empty;
                if (previousClear) return previous;
                if (spareRoomClear) return slotWithSpareRoom;
                return slotClear ? slot : Rectangle.Empty;
            }
            catch (ElementNotAvailableException) { return null; }
            catch (InvalidOperationException) { return null; }
            catch (ArgumentException) { return null; }
            catch (COMException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        private static bool Intersects(System.Windows.Rect bounds, Rectangle slot)
        {
            return bounds.Right > slot.Left && bounds.Left < slot.Right &&
                bounds.Bottom > slot.Top && bounds.Top < slot.Bottom;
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

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            internal int X, Y;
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
        private static extern bool IsWindow(IntPtr window);
        [DllImport("user32.dll")]
        private static extern bool ScreenToClient(IntPtr window, ref NativePoint point);
        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr window, out NativeRect bounds);
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);
        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr window);
        [DllImport("user32.dll")]
        private static extern IntPtr GetWindowDpiAwarenessContext(IntPtr window);
        [DllImport("user32.dll")]
        private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")]
        private static extern bool SetLayeredWindowAttributes(IntPtr window, uint colorKey, byte alpha, uint flags);
        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("kernel32.dll")]
        private static extern SafeProcessHandle OpenProcess(uint access, bool inheritHandle, int processId);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder image, ref int size);
    }
}
