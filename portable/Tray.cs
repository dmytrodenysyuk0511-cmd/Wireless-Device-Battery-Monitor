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
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using (var tray = new Tray()) Application.Run(tray);
            }
        }
    }

    internal sealed class Tray : ApplicationContext
    {
        private static readonly string[] DeviceLabels = { "Миша", "Клавіатура", "Навушники" };
        private readonly NotifyIcon[] icons = new NotifyIcon[DeviceLabels.Length];
        private readonly DeviceBattery devices = new DeviceBattery();
        private readonly ContextMenuStrip menu;
        private readonly Timer timer = new Timer { Interval = 30000 };
        private readonly BatteryPopup popup;
        private bool refreshing;
        private bool exiting;

        internal Tray()
        {
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            popup = new BatteryPopup(Refresh);
            menu = new ContextMenuStrip();
            menu.Items.Add("Показати заряд", null, (sender, args) => ShowPopup());
            menu.Items.Add("Оновити заряд", null, (sender, args) => Refresh());
            menu.Items.Add("Вийти", null, (sender, args) => ExitThread());
            for (int i = 0; i < icons.Length; i++)
            {
                icons[i] = new NotifyIcon
                {
                    Text = DeviceLabels[i], Icon = CreateIcon(i, null), ContextMenuStrip = menu, Visible = true
                };
                icons[i].MouseClick += (sender, args) =>
                {
                    if (args.Button == MouseButtons.Left && !popup.Visible) ShowPopup();
                };
            }
            timer.Tick += (sender, args) => Refresh();
            timer.Start();
            Refresh();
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
            using (var border = new Pen(Color.FromArgb(30, 37, 47), 5f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var edge = new Pen(Color.White, 2.75f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var track = BatteryPopup.Rounded(new RectangleF(4, 26, 24, 5), 2.5f))
            using (var fill = new SolidBrush(BatteryPopup.SignalColor(reading)))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                var saved = graphics.Save();
                graphics.TranslateTransform(-12, -17);
                BatteryPopup.DrawDeviceGlyph(graphics, index, border);
                BatteryPopup.DrawDeviceGlyph(graphics, index, edge);
                graphics.Restore(saved);
                graphics.FillPath(border.Brush, track);
                if (reading != null && reading.Percent.HasValue)
                {
                    float width = 22f * reading.Percent.Value / 100;
                    if (width > 0) graphics.FillRectangle(fill, 5, 27, Math.Max(2, width), 3);
                }
                else
                {
                    graphics.FillRectangle(fill, 11, 27, 10, 3);
                }

                IntPtr handle = image.GetHicon();
                try { return (Icon)Icon.FromHandle(handle).Clone(); }
                finally { DestroyIcon(handle); }
            }
        }

        protected override void ExitThreadCore()
        {
            exiting = true;
            timer.Dispose();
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
