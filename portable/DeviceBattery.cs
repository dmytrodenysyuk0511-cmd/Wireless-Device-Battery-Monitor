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
        internal readonly string Note;

        internal Reading(bool present, int? percent = null, Charge charge = Charge.Unknown, string note = null)
        {
            ReceiverPresent = present;
            Percent = percent;
            Charge = charge;
            Note = note;
        }
    }

    internal sealed class DeviceBattery : IDisposable
    {
        internal const string MouseName = "Bloody R72 Ultra (MN-60D)";
        internal const string KeyboardName = "Hellyberry HK60 Wireless";
        internal const string HeadsetName = "GAMEPRO Genesis Mercury Pro (HSW120B)";
        internal static readonly string[] Names = { MouseName, KeyboardName, HeadsetName };
        private readonly MouseInput wiredMouse = new MouseInput("3082");
        private readonly MouseInput wirelessMouse = new MouseInput("3031");
        private readonly object sync = new object();
        private bool disposed;

        internal Reading[] Read()
        {
            lock (sync)
            {
                if (disposed) return new[] { new Reading(false), new Reading(false), new Reading(false) };
                string[] interfaces = Hid.PresentInterfaces();
                return new[] { ReadMouse(interfaces), ReadKeyboard(interfaces), ReadHeadset(interfaces) };
            }
        }

        private static Reading ReadHeadset(string[] interfaces)
        {
            const string receiver = "VID_3654&PID_4255";
            // The generic USB IDs are shared. Check the audio interface's model name as well.
            bool present = Find(interfaces, receiver + "&MI_03&COL02#") != null &&
                Hid.HasUsbAudioModel(receiver + "&MI_00", "HSW120");
            return new Reading(present, note: present ? "Немає даних про заряд через 2,4 ГГц" : null);
        }

        private Reading ReadMouse(string[] interfaces)
        {
            // When plugged in, the mouse itself has current data. The dongle can retain an older reading.
            wiredMouse.Update(interfaces);
            wirelessMouse.Update(interfaces);
            Reading wired = wiredMouse.Read();
            if (wired.Percent.HasValue) return wired;
            Reading wireless = wirelessMouse.Read();
            return wireless.ReceiverPresent ? wireless : wired;
        }

        public void Dispose()
        {
            lock (sync)
            {
                disposed = true;
                wiredMouse.Dispose();
                wirelessMouse.Dispose();
            }
        }

        private sealed class MouseInput : IDisposable
        {
            private readonly string usbId;
            private string commandPath;
            private string eventPath;
            private Hid events;
            private Reading lastReading;

            internal MouseInput(string productId) { usbId = "VID_1956&PID_" + productId; }

            internal void Update(string[] interfaces)
            {
                commandPath = Find(interfaces, usbId + "&MI_02#");
                string path = Find(interfaces, usbId + "&MI_01&COL05#");
                if (!string.Equals(path, eventPath, StringComparison.OrdinalIgnoreCase))
                {
                    Dispose();
                    eventPath = path;
                }
                if (commandPath != null && eventPath != null && (events == null || !events.IsOpen))
                {
                    if (events != null) events.Dispose();
                    events = new Hid(eventPath, readOnly: true);
                }
            }

            internal Reading Read()
            {
                if (commandPath == null || eventPath == null) return new Reading(false);
                if (events == null || !events.IsOpen) return new Reading(true);

                // Status broadcast also emits a CPI event. The official editor turns it into an on-screen overlay.
                var editors = Process.GetProcessesByName("Wireless M-Esport Editor");
                bool editorRunning = editors.Length != 0;
                foreach (var editor in editors) editor.Dispose();
                if (editorRunning)
                {
                    byte[] notification = events.ReadMatching(8, IsBatteryReport, 30);
                    if (notification != null) return Save(notification);
                    return lastReading == null ? new Reading(true, note: "Відкрито редактор Bloody") :
                        new Reading(true, lastReading.Percent, lastReading.Charge, "Останній показник");
                }

                byte[] packet;
                using (var command = new Hid(commandPath))
                {
                    events.Flush();
                    if (!command.IsOpen || !command.SendFeature(new byte[] { 0, 0x80, 0xff, 0, 0, 0, 0, 0, 0x80 }))
                        return new Reading(true);
                    packet = events.ReadMatching(8, IsBatteryReport);
                }
                if (packet == null) return new Reading(true);
                return Save(packet);
            }

            private static bool IsBatteryReport(byte[] data) { return data[0] == 0x06 && data[1] == 0x56 && data[2] <= 100; }

            private Reading Save(byte[] packet)
            {
                lastReading = new Reading(true, packet[2], packet[3] != 0 ? Charge.Charging : Charge.Discharging);
                return lastReading;
            }

            public void Dispose()
            {
                if (events != null) events.Dispose();
                events = null;
                lastReading = null;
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

        internal static bool HasUsbAudioModel(string interfaceId, string model)
        {
            const uint UsbEnumeratorAndPresent = 0x101;
            const uint StringProperty = 0x12;
            var description = new DevicePropertyKey
            {
                Format = new Guid("540b947e-8b40-45bc-a8a2-6a0b894cbda2"), Id = 4
            };
            uint length;
            if (CM_Get_Device_ID_List_Size(out length, "USB", UsbEnumeratorAndPresent) != 0 || length < 2)
                return false;

            var ids = new char[length];
            if (CM_Get_Device_ID_List("USB", ids, length, UsbEnumeratorAndPresent) != 0) return false;
            string prefix = "USB\\" + interfaceId + "\\";
            foreach (string id in new string(ids).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries))
            {
                uint node;
                if (!id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || CM_Locate_DevNode(out node, id, 0) != 0)
                    continue;

                uint type;
                var name = new byte[128];
                uint byteCount = (uint)name.Length;
                if (CM_Get_DevNode_Property(node, ref description, out type, name, ref byteCount, 0) == 0 &&
                    type == StringProperty && string.Equals(Encoding.Unicode.GetString(name, 0, (int)byteCount).TrimEnd('\0'),
                        model, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        internal void Flush() { HidD_FlushQueue(handle); }
        internal bool SendFeature(byte[] command) { return HidD_SetFeature(handle, command, command.Length); }
        internal bool Write(byte[] command) { return Transfer(command, false, TimeoutMs); }

        internal byte[] ReadMatching(int reportSize, Predicate<byte[]> matches, int timeoutMs = TimeoutMs)
        {
            var timer = Stopwatch.StartNew();
            var report = new byte[reportSize];
            while (timer.ElapsedMilliseconds < timeoutMs)
            {
                if (!Transfer(report, true, Math.Max(1, timeoutMs - (int)timer.ElapsedMilliseconds))) break;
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

        [StructLayout(LayoutKind.Sequential)]
        private struct DevicePropertyKey
        {
            internal Guid Format;
            internal uint Id;
        }

        [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_Interface_List_SizeW")]
        private static extern uint CM_Get_Device_Interface_List_Size(out uint length, ref Guid type, IntPtr id, uint flags);
        [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_Interface_ListW", CharSet = CharSet.Unicode)]
        private static extern uint CM_Get_Device_Interface_List(ref Guid type, IntPtr id, [Out] char[] buffer, uint length, uint flags);
        [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_ID_List_SizeW", CharSet = CharSet.Unicode)]
        private static extern uint CM_Get_Device_ID_List_Size(out uint size, string filter, uint flags);
        [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_ID_ListW", CharSet = CharSet.Unicode)]
        private static extern uint CM_Get_Device_ID_List(string filter, [Out] char[] buffer, uint size, uint flags);
        [DllImport("cfgmgr32.dll", EntryPoint = "CM_Locate_DevNodeW", CharSet = CharSet.Unicode)]
        private static extern uint CM_Locate_DevNode(out uint node, string id, uint flags);
        [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_DevNode_PropertyW")]
        private static extern uint CM_Get_DevNode_Property(uint node, ref DevicePropertyKey key, out uint type,
            [Out] byte[] data, ref uint length, uint flags);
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
