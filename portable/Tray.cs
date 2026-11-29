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
                var readings = DeviceBattery.Read();
                File.WriteAllLines(args[1], readings.Select((reading, index) =>
                    DeviceBattery.Names[index] + " | " + Tray.Describe(reading)));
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
        private readonly NotifyIcon icon;
        private readonly Timer timer = new Timer { Interval = 30000 };
        private readonly BatteryPopup popup;
        private bool refreshing;
        private bool exiting;
        private string iconState;

        internal Tray()
        {
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            popup = new BatteryPopup(Refresh);
            var menu = new ContextMenuStrip();
            menu.Items.Add("Показати заряд", null, (sender, args) => ShowPopup());
            menu.Items.Add("Оновити заряд", null, (sender, args) => Refresh());
            menu.Items.Add("Вийти", null, (sender, args) => ExitThread());
            icon = new NotifyIcon
            {
                Text = "Заряд пристроїв", Icon = CreateIcon(null), ContextMenuStrip = menu, Visible = true
            };
            icon.MouseClick += (sender, args) =>
            {
                if (args.Button == MouseButtons.Left && !popup.Visible) ShowPopup();
            };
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
                var readings = await Task.Run(() => DeviceBattery.Read());
                if (exiting) return;
                popup.SetReadings(readings);

                Reading lowest = readings.Where(r => r.Percent.HasValue).OrderBy(r => r.Percent.Value).FirstOrDefault();
                string nextState = lowest == null ? "unknown" : Describe(lowest);
                if (iconState != nextState)
                {
                    Icon previous = icon.Icon;
                    icon.Icon = CreateIcon(lowest);
                    previous.Dispose();
                    iconState = nextState;
                }

                string[] labels = { "Миша", "Клавіатура", "Навушники" };
                icon.Text = string.Join("\n", readings.Select((r, i) => labels[i] + " " +
                    (r.Percent.HasValue ? r.Percent.Value + "%" : "—")));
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
            if (!reading.Percent.HasValue) return reading.ReceiverPresent ? "Заряд недоступний" : "Приймач від’єднано";
            string suffix = reading.Charge == Charge.Charging ? " · заряджається" :
                reading.Charge == Charge.Full ? " · заряджено" : "";
            return reading.Percent.Value + "%" + suffix;
        }

        private static Icon CreateIcon(Reading reading)
        {
            using (var image = new Bitmap(32, 32))
            using (var graphics = Graphics.FromImage(image))
            using (var border = new Pen(Color.FromArgb(32, 39, 48), 3.5f))
            using (var edge = new Pen(Color.White, 2f))
            using (var shell = BatteryPopup.Rounded(new RectangleF(2.5f, 8.5f, 23, 15), 4))
            using (var fill = new SolidBrush(BatteryPopup.SignalColor(reading)))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.FillRectangle(Brushes.White, 25, 13, 4, 6);
                graphics.DrawRectangle(border, 26, 13, 3, 6);
                graphics.FillPath(border.Brush, shell);
                graphics.DrawPath(border, shell);
                graphics.DrawPath(edge, shell);
                if (reading != null && reading.Percent.GetValueOrDefault() > 0)
                    graphics.FillRectangle(fill, 5, 11, Math.Max(1, 18f * reading.Percent.Value / 100), 10);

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
            icon.Visible = false;
            icon.Icon.Dispose();
            icon.ContextMenuStrip.Dispose();
            icon.Dispose();
            base.ExitThreadCore();
        }

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr icon);
    }
}
