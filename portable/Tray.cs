using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

[assembly: System.Reflection.AssemblyTitle("Wireless Device Battery Monitor")]
[assembly: System.Reflection.AssemblyDescription("Заряд бездротових пристроїв")]
[assembly: System.Reflection.AssemblyProduct("Wireless Device Battery Monitor")]

namespace WirelessDeviceBatteryMonitor.Portable
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "--read-once")
            {
                using (var devices = new DeviceBattery())
                {
                    var readings = devices.Read();
                    File.WriteAllLines(args[1], readings.Select((reading, index) =>
                        DeviceBattery.Names[index] + " | " + Tray.Describe(reading)));
                }
                return;
            }

            bool firstInstance;
            using (var mutex = new Mutex(true, @"Local\WirelessDeviceBatteryMonitor.BloodyHellyberry", out firstInstance))
            {
                if (!firstInstance) return;
                SetProcessDPIAware();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using (var tray = new Tray()) Application.Run(tray);
            }
        }

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();
    }

    internal sealed class Tray : ApplicationContext
    {
        private static readonly string[] DeviceLabels = { "Миша", "Клавіатура", "Навушники" };
        private readonly NotifyIcon[] icons = new NotifyIcon[DeviceLabels.Length];
        private readonly DeviceBattery devices = new DeviceBattery();
        private readonly ContextMenuStrip menu;
        private readonly Timer timer = new Timer { Interval = 30000 };
        private readonly Timer taskbarTimer = new Timer { Interval = 700 };
        private readonly BatteryPopup popup;
        private readonly TaskbarStrip strip;
        private bool refreshing;
        private bool locatingTaskbar;
        private bool exiting;

        internal Tray()
        {
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            popup = new BatteryPopup(Refresh);
            menu = new ContextMenuStrip();
            menu.Items.Add("Показати заряд", null, (sender, args) => menu.BeginInvoke((Action)ShowPopup));
            menu.Items.Add("Оновити заряд", null, (sender, args) => Refresh());
            menu.Items.Add("Вийти", null, (sender, args) => ExitThread());
            strip = new TaskbarStrip(DeviceLabels, menu, ShowPopup);
            for (int i = 0; i < icons.Length; i++)
            {
                icons[i] = new NotifyIcon
                {
                    Text = DeviceLabels[i], Icon = CreateIcon(i, null), ContextMenuStrip = menu, Visible = true
                };
                icons[i].MouseClick += (sender, args) =>
                {
                    if (args.Button == MouseButtons.Left) ShowPopup();
                };
            }
            timer.Tick += (sender, args) => Refresh();
            timer.Start();
            taskbarTimer.Tick += (sender, args) => PlaceStrip();
            taskbarTimer.Start();
            PlaceStrip();
            Refresh();
        }

        private async void PlaceStrip()
        {
            if (locatingTaskbar || exiting) return;
            locatingTaskbar = true;
            try
            {
                var previous = strip.LastPlacement;
                var slot = await Task.Run(() => TaskbarStrip.FindSpace(previous));
                if (exiting) return;
                bool showStrip = !slot.IsEmpty;
                if (showStrip) strip.Place(slot);
                else if (strip.Visible) strip.Hide();
                foreach (var icon in icons)
                    if (icon.Visible == showStrip) icon.Visible = !showStrip;
            }
            finally { locatingTaskbar = false; }
        }

        private void ShowPopup()
        {
            popup.ShowAt(Cursor.Position);
            Refresh();
        }

        private async void Refresh()
        {
            if (refreshing || exiting) return;
            refreshing = true;
            popup.SetRefreshing(true);
            try
            {
                var readings = await Task.Run(() => devices.Read());
                if (exiting) return;
                popup.SetReadings(readings);

                for (int i = 0; i < icons.Length; i++)
                {
                    var icon = icons[i];
                    Reading reading = readings[i];
                    string tooltip = DeviceLabels[i] + " · " + Describe(reading);
                    if (icon.Text == tooltip) continue;
                    Icon previous = icon.Icon;
                    icon.Text = tooltip;
                    icon.Icon = CreateIcon(i, reading);
                    strip.SetReading(i, reading, tooltip);
                    previous.Dispose();
                }
            }
            finally
            {
                refreshing = false;
                if (!exiting) popup.SetRefreshing(false);
            }
        }

        internal static string Describe(Reading reading)
        {
            if (reading == null) return "Зчитування…";
            if (!reading.Percent.HasValue) return reading.Note ??
                (reading.ReceiverPresent ? "Заряд недоступний" : "Приймач від’єднано");
            if (reading.Note != null) return reading.Percent.Value + "% · " + reading.Note;
            string suffix = reading.Charge == Charge.Charging ? " · заряджається" :
                reading.Charge == Charge.Full ? " · заряджено" : "";
            return reading.Percent.Value + "%" + suffix;
        }

        private static Icon CreateIcon(int index, Reading reading)
        {
            using (var image = new Bitmap(32, 32))
            using (var graphics = Graphics.FromImage(image))
            {
                DrawDeviceIcon(graphics, index, reading);
                IntPtr handle = image.GetHicon();
                try { return (Icon)Icon.FromHandle(handle).Clone(); }
                finally { DestroyIcon(handle); }
            }
        }

        internal static void DrawDeviceIcon(Graphics graphics, int index, Reading reading)
        {
            int? percent = reading == null ? null : reading.Percent;
            Color accent = BatteryPopup.SignalColor(reading);
            using (var shadow = new Pen(Color.FromArgb(20, 28, 40), 4.25f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var glyph = new Pen(Color.White, 2.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var battery = BatteryPopup.Rounded(new RectangleF(17, 23, 12, 8), 2))
            using (var edge = new Pen(Color.White, 2f))
            using (var fill = new SolidBrush(accent))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                DrawTrayDevice(graphics, index, shadow);
                DrawTrayDevice(graphics, index, glyph);

                graphics.FillPath(shadow.Brush, battery);
                graphics.FillRectangle(Brushes.White, 29, 25, 3, 4);
                graphics.DrawPath(edge, battery);
                if (!percent.HasValue)
                    graphics.FillRectangle(fill, 21, 26, 4, 2);
                else if (percent.Value > 0)
                {
                    float width = Math.Max(1.5f, 8f * percent.Value / 100);
                    graphics.FillRectangle(fill, 19, 25, width, 4);
                }
            }
        }

        private static void DrawTrayDevice(Graphics graphics, int index, Pen pen)
        {
            if (index == 0)
            {
                using (var outline = BatteryPopup.Rounded(new RectangleF(4, 3.5f, 15, 20), 7))
                    graphics.DrawPath(pen, outline);
                graphics.DrawLine(pen, 11.5f, 7, 11.5f, 10);
                graphics.DrawLine(pen, 4.5f, 12, 18.5f, 12);
            }
            else if (index == 1)
            {
                using (var outline = BatteryPopup.Rounded(new RectangleF(2.5f, 6.5f, 23, 12.5f), 2.5f))
                    graphics.DrawPath(pen, outline);
                graphics.DrawLine(pen, 6.5f, 11, 8, 11);
                graphics.DrawLine(pen, 13, 11, 14.5f, 11);
                graphics.DrawLine(pen, 19.5f, 11, 21, 11);
                graphics.DrawLine(pen, 9, 15, 19, 15);
            }
            else
            {
                graphics.DrawArc(pen, 3.5f, 3.5f, 19.5f, 19.5f, 180, 180);
                graphics.DrawLine(pen, 3.5f, 13, 3.5f, 17);
                graphics.DrawLine(pen, 23, 13, 23, 17);
                using (var left = BatteryPopup.Rounded(new RectangleF(3.5f, 14, 5, 7), 2))
                using (var right = BatteryPopup.Rounded(new RectangleF(18, 14, 5, 7), 2))
                {
                    graphics.DrawPath(pen, left);
                    graphics.DrawPath(pen, right);
                }
            }
        }

        protected override void ExitThreadCore()
        {
            exiting = true;
            timer.Dispose();
            taskbarTimer.Dispose();
            strip.Dispose();
            popup.Dispose();
            foreach (var icon in icons)
            {
                icon.Visible = false;
                icon.Icon.Dispose();
                icon.Dispose();
            }
            menu.Dispose();
            devices.Dispose();
            base.ExitThreadCore();
        }

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr icon);
    }
}
