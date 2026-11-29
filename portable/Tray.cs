using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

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
                File.WriteAllLines(args[1], new[]
                {
                    DeviceBattery.MouseName + " | " + Tray.Describe(readings[0]),
                    DeviceBattery.KeyboardName + " | " + Tray.Describe(readings[1])
                });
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
        private readonly string[] names = { DeviceBattery.MouseName, DeviceBattery.KeyboardName };
        private readonly NotifyIcon[] icons = new NotifyIcon[2];
        private readonly ToolStripMenuItem[] captions = new ToolStripMenuItem[2];
        private readonly Timer timer = new Timer { Interval = 30000 };
        private bool refreshing;
        private bool exiting;

        internal Tray()
        {
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            for (int index = 0; index < icons.Length; index++)
            {
                captions[index] = new ToolStripMenuItem(names[index]) { Enabled = false };
                var menu = new ContextMenuStrip();
                menu.Items.Add(captions[index]);
                menu.Items.Add("Оновити заряд", null, (sender, args) => Refresh());
                menu.Items.Add("Вийти", null, (sender, args) => ExitThread());
                icons[index] = new NotifyIcon
                {
                    Text = names[index], Icon = CreateIcon(index, null), ContextMenuStrip = menu, Visible = true
                };
                icons[index].MouseClick += (sender, args) => { if (args.Button == MouseButtons.Left) Refresh(); };
            }
            timer.Tick += (sender, args) => Refresh();
            timer.Start();
            Refresh();
        }

        private async void Refresh()
        {
            if (refreshing || exiting) return;
            refreshing = true;
            try
            {
                var readings = await Task.Run(() => DeviceBattery.Read());
                if (exiting) return;
                for (int index = 0; index < icons.Length; index++)
                {
                    var icon = icons[index];
                    string summary = names[index] + " · " + Describe(readings[index]);
                    if (icon.Text == summary) continue;
                    icon.Text = summary.Length <= 63 ? summary : summary.Substring(0, 63);
                    captions[index].Text = summary;
                    Icon previous = icon.Icon;
                    icon.Icon = CreateIcon(index, readings[index]);
                    previous.Dispose();
                }
            }
            finally { refreshing = false; }
        }

        internal static string Describe(Reading reading)
        {
            if (reading.Percent == null) return reading.ReceiverPresent ? "заряд недоступний" : "приймач від’єднано";
            string suffix = reading.Charge == Charge.Charging ? " · заряджається" :
                reading.Charge == Charge.Full ? " · заряджено" : "";
            return reading.Percent + "%" + suffix;
        }

        private static Icon CreateIcon(int index, Reading reading)
        {
            int? percent = reading == null ? null : reading.Percent;
            string label = percent.HasValue ? percent.Value.ToString() : "?";
            Color color = !percent.HasValue ? Color.DimGray :
                reading.Charge == Charge.Charging || reading.Charge == Charge.Full ? Color.FromArgb(23, 98, 160) :
                percent.Value <= 20 ? Color.FromArgb(159, 48, 31) : Color.FromArgb(29, 101, 69);

            using (var image = new Bitmap(32, 32))
            using (var graphics = Graphics.FromImage(image))
            using (var paint = new SolidBrush(color))
            using (var font = new Font("Segoe UI", label.Length > 2 ? 12 : 16, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var align = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                if (index == 0) graphics.FillEllipse(paint, 0, 0, 32, 32);
                else graphics.FillRectangle(paint, 1, 4, 30, 24);
                graphics.DrawString(label, font, Brushes.White, new RectangleF(0, 0, 32, 31), align);
                IntPtr handle = image.GetHicon();
                try { return (Icon)Icon.FromHandle(handle).Clone(); }
                finally { DestroyIcon(handle); }
            }
        }

        protected override void ExitThreadCore()
        {
            exiting = true;
            timer.Dispose();
            foreach (var item in icons)
            {
                item.Visible = false;
                item.Icon.Dispose();
                item.ContextMenuStrip.Dispose();
                item.Dispose();
            }
            base.ExitThreadCore();
        }

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr icon);
    }
}
