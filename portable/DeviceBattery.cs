using System;
using System.Diagnostics;
using System.Text;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Threading;

namespace WirelessDeviceBatteryMonitor.Portable
{
    internal enum Charge { Unknown, Discharging, Charging, Full }

    internal sealed class Reading
    {
        internal readonly bool ReceiverPresent;
        internal readonly int? Percent;
        internal readonly Charge Charge;

        internal Reading(bool present, int? percent = null, Charge charge = Charge.Unknown)
        {
            ReceiverPresent = present;
            Percent = percent;
            Charge = charge;
        }
    }

    internal static class DeviceBattery
    {
        internal const string MouseName = "Bloody R72 Ultra (MN-60D)";
        internal const string KeyboardName = "Hellyberry HK60 Wireless";

        internal static Reading[] Read()
        {
            string[] interfaces = Hid.PresentInterfaces();
            return new[] { ReadMouse(interfaces), ReadKeyboard(interfaces) };
        }

        private static Reading ReadMouse(string[] interfaces)
        {
            // When plugged in, the mouse itself has current data. The dongle can retain an older reading.
            Reading wired = ReadMouseInterface(interfaces, "3082");
            if (wired.Percent.HasValue) return wired;
            Reading wireless = ReadMouseInterface(interfaces, "3031");
            return wireless.ReceiverPresent ? wireless : wired;
        }

        private static Reading ReadMouseInterface(string[] interfaces, string productId)
        {
            string id = "VID_1956&PID_" + productId;
            string commandPath = Find(interfaces, id + "&MI_02#");
            string eventPath = Find(interfaces, id + "&MI_01&COL05#");
            if (commandPath == null || eventPath == null) return new Reading(false);

            using (var command = new Hid(commandPath))
            using (var events = new Hid(eventPath, readOnly: true))
            {
                if (!command.IsOpen || !events.IsOpen) return new Reading(true);
                events.Flush();
                // Request a status broadcast on the separate vendor input collection.
                if (!command.SendFeature(new byte[] { 0, 0x80, 0xff, 0, 0, 0, 0, 0, 0x80 }))
                    return new Reading(true);
                byte[] packet = events.ReadMatching(8, r => r[0] == 0x06 && r[1] == 0x56 && r[2] <= 100);
                if (packet == null) return new Reading(true);
                return new Reading(true, packet[2], packet[3] != 0 ? Charge.Charging : Charge.Discharging);
            }
        }

        private static Reading ReadKeyboard(string[] interfaces)
        {
            string path = Find(interfaces, "VID_379A&PID_A002&MI_01&COL01#");
            if (path == null) return new Reading(false);

            using (var hid = new Hid(path))
            {
                if (!hid.IsOpen) return new Reading(true);
                hid.Flush();
                if (!hid.Write(new byte[]
                {
                    0x13, 0x4a, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x5e
                })) return new Reading(true);
                byte[] packet = hid.ReadMatching(20, r => r[0] == 0x13 && r[1] == 0x4a &&
                    r[2] == 1 && r[3] == 0 && r[4] == 2 && HasValidChecksum(r));
                if (packet == null || packet[5] > 100) return new Reading(true);

                byte flags = packet[6];
                return new Reading(true, packet[5], packet[5] == 100 && (flags & 15) == 1 ? Charge.Full :
                    (flags >> 4) == 1 ? Charge.Charging : Charge.Discharging);
            }
        }

        private static bool HasValidChecksum(byte[] report)
        {
            int sum = 0;
            for (int i = 0; i < report.Length - 1; i++) sum += report[i];
            return (sum & 255) == report[report.Length - 1];
        }

        private static string Find(string[] interfaces, string id)
        {
            return Array.Find(interfaces, path => path.IndexOf("hid#" + id,
                StringComparison.OrdinalIgnoreCase) >= 0);
        }
    }

    internal sealed class Hid : IDisposable
    {
        private const uint ReadWrite = 0xc0000000;
        private const uint ShareReadWrite = 3;
        private const uint OpenExisting = 3;
        private const uint OverlappedFlag = 0x40000000;
        private const int IoPending = 997;
        private const int TimeoutMs = 800;
        private readonly SafeFileHandle handle;

        internal Hid(string path, bool readOnly = false)
        {
            handle = CreateFile(path, readOnly ? 0x80000000 : ReadWrite, ShareReadWrite, IntPtr.Zero, OpenExisting,
                OverlappedFlag, IntPtr.Zero);
        }

        internal bool IsOpen { get { return !handle.IsInvalid; } }

        internal static string[] PresentInterfaces()
        {
            Guid hidGuid;
            HidD_GetHidGuid(out hidGuid);
            for (int attempt = 0; attempt < 3; attempt++)
            {
                uint length;
                if (CM_Get_Device_Interface_List_Size(out length, ref hidGuid, IntPtr.Zero, 0) != 0 || length < 2)
                    return new string[0];

                var buffer = new char[length];
                uint status = CM_Get_Device_Interface_List(ref hidGuid, IntPtr.Zero, buffer, length, 0);
                if (status == 0) return new string(buffer).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
                if (status != 0x1a) break; // The list grew between sizing and enumeration.
            }
            return new string[0];
        }

        internal void Flush() { HidD_FlushQueue(handle); }
        internal bool SendFeature(byte[] command) { return HidD_SetFeature(handle, command, command.Length); }
        internal bool Write(byte[] command) { return Transfer(command, false, TimeoutMs); }

        internal byte[] ReadMatching(int reportSize, Predicate<byte[]> matches)
        {
            var timer = Stopwatch.StartNew();
            var report = new byte[reportSize];
            while (timer.ElapsedMilliseconds < TimeoutMs)
            {
                if (!Transfer(report, true, Math.Max(1, TimeoutMs - (int)timer.ElapsedMilliseconds))) break;
                if (matches(report)) return report;
            }
            return null;
        }

        private bool Transfer(byte[] buffer, bool read, int timeout)
        {
            using (var signal = new EventWaitHandle(false, EventResetMode.ManualReset))
            {
                var native = new NativeOverlapped { EventHandle = signal.SafeWaitHandle.DangerousGetHandle() };
                IntPtr operation = Marshal.AllocHGlobal(Marshal.SizeOf(native));
                GCHandle pinned = GCHandle.Alloc(buffer, GCHandleType.Pinned);
                try
                {
                    Marshal.StructureToPtr(native, operation, false);
                    IntPtr bytes = pinned.AddrOfPinnedObject();
                    bool completed = read ? ReadFile(handle, bytes, buffer.Length, IntPtr.Zero, operation)
                        : WriteFile(handle, bytes, buffer.Length, IntPtr.Zero, operation);
                    if (!completed && Marshal.GetLastWin32Error() != IoPending) return false;

                    uint transferred;
                    if (!completed && !signal.WaitOne(timeout))
                    {
                        CancelIoEx(handle, operation);
                        GetOverlappedResult(handle, operation, out transferred, true);
                        return false;
                    }
                    return GetOverlappedResult(handle, operation, out transferred, false) && transferred == buffer.Length;
                }
                finally
                {
                    pinned.Free();
                    Marshal.FreeHGlobal(operation);
                }
            }
        }

        public void Dispose() { handle.Dispose(); }

        [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_Interface_List_SizeW")]
        private static extern uint CM_Get_Device_Interface_List_Size(out uint length, ref Guid type, IntPtr id, uint flags);
        [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_Interface_ListW", CharSet = CharSet.Unicode)]
        private static extern uint CM_Get_Device_Interface_List(ref Guid type, IntPtr id, [Out] char[] buffer, uint length, uint flags);
        [DllImport("hid.dll")]
        private static extern void HidD_GetHidGuid(out Guid guid);
        [DllImport("hid.dll")]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_FlushQueue(SafeFileHandle device);
        [DllImport("hid.dll")]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_SetFeature(SafeFileHandle device, byte[] buffer, int length);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security,
            uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadFile(SafeFileHandle device, IntPtr buffer, int length, IntPtr transferred, IntPtr operation);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool WriteFile(SafeFileHandle device, IntPtr buffer, int length, IntPtr transferred, IntPtr operation);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CancelIoEx(SafeFileHandle device, IntPtr operation);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetOverlappedResult(SafeFileHandle device, IntPtr operation, out uint transferred, bool wait);
    }
}
