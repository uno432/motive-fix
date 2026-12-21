// MV7+ control protocol over USB HID (Windows). Port of mv7/protocol.py.
//
// Report layout (64 bytes, report id 1, vendor collection usage page 0xFF01):
//   01 <n> | 11 22 <seq> <flag> 08 <len> 70 <len> <op> 02 <addr:4> <value...> | <crc16 BE>
//   op: 01 get, 02 set, 03 response/ack, 04 change notification
//   crc: CRC-16/ARC over 11 22 ... value
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace MotiveFix
{
    public sealed class Mv7Device : IDisposable
    {
        public const ushort Vid = 0x14ED;
        public const ushort PidMv7Plus = 0x1019;
        const int ReportLen = 64;

        // Raised on the reader thread for every value the mic reports (notifications and acks).
        public event Action<uint, byte[]> ValueReported;
        // Raised once (reader thread) when the device stops responding / is unplugged.
        public event Action Disconnected;

        public string Path { get; private set; }

        SafeFileHandle readHandle, writeHandle;
        Thread reader;
        volatile bool stopping;
        readonly object writeLock = new object();
        readonly object pendingLock = new object();
        readonly Dictionary<uint, Pending> pending = new Dictionary<uint, Pending>();
        byte seq = 0x40;

        class Pending { public readonly ManualResetEventSlim Done = new ManualResetEventSlim(); public byte[] Value; }

        Mv7Device() { }

        public static Mv7Device Open()
        {
            string path = FindControlPath();
            if (path == null) return null;
            var d = new Mv7Device { Path = path };
            d.readHandle = Native.CreateFile(path, Native.GENERIC_READ | Native.GENERIC_WRITE, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE,
                IntPtr.Zero, Native.OPEN_EXISTING, Native.FILE_FLAG_OVERLAPPED, IntPtr.Zero);
            d.writeHandle = Native.CreateFile(path, Native.GENERIC_READ | Native.GENERIC_WRITE, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE,
                IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero);
            if (d.readHandle.IsInvalid || d.writeHandle.IsInvalid) { d.Dispose(); return null; }
            Native.HidD_SetNumInputBuffers(d.readHandle, 64);
            d.reader = new Thread(d.ReadLoop) { IsBackground = true, Name = "MV7 reader" };
            d.reader.Start();
            return d;
        }

        // ---------------------------------------------------------------- requests
        public byte[] Get(uint addr, int timeoutMs = 1000)
        {
            var p = new Pending();
            lock (pendingLock) pending[addr] = p;
            try
            {
                Write(Frame(0x01, addr, new byte[0], 0x03));
                if (!p.Done.Wait(timeoutMs)) throw new TimeoutException("No reply from the microphone for " + addr.ToString("X8"));
                return p.Value;
            }
            finally { lock (pendingLock) { Pending cur; if (pending.TryGetValue(addr, out cur) && cur == p) pending.Remove(addr); } }
        }

        // Sends a set exactly like MOTIV Mix (set, then a short status request) and waits for the mic's
        // status reply (op 09). The mic drops sets that arrive before it has finished the previous one.
        public bool Set(uint addr, byte[] value, int timeoutMs = 300)
        {
            setAck.Reset();
            Write(Frame(0x02, addr, value, 0x00));
            lock (writeLock)
            {
                seq++;
                var body = new List<byte> { 0x11, 0x22, seq, 0x03, 0x08, 0x05, 0x70, 0x05, 0x01, 0x00, 0x00 };
                AppendCrc(body);
                WriteRaw(Pad(body));
            }
            return setAck.Wait(timeoutMs);
        }

        readonly ManualResetEventSlim setAck = new ManualResetEventSlim();

        byte[] Frame(byte op, uint addr, byte[] value, byte flag)
        {
            lock (writeLock)
            {
                seq++;
                byte innerLen = (byte)(1 + 1 + 4 + value.Length + 2);
                var body = new List<byte> { 0x11, 0x22, seq, flag, 0x08, innerLen, 0x70, innerLen, op, 0x02,
                    (byte)(addr >> 24), (byte)(addr >> 16), (byte)(addr >> 8), (byte)addr };
                body.AddRange(value);
                AppendCrc(body);
                return Pad(body);
            }
        }

        static void AppendCrc(List<byte> body)
        {
            ushort crc = Crc16Arc(body, body.Count);
            body.Add((byte)(crc >> 8));
            body.Add((byte)crc);
        }

        static byte[] Pad(List<byte> body)
        {
            var report = new byte[ReportLen];
            report[0] = 0x01;
            report[1] = (byte)body.Count;
            body.CopyTo(report, 2);
            return report;
        }

        public static ushort Crc16Arc(IList<byte> data, int count)
        {
            ushort crc = 0;
            for (int i = 0; i < count; i++)
            {
                crc ^= data[i];
                for (int b = 0; b < 8; b++) crc = (crc & 1) != 0 ? (ushort)((crc >> 1) ^ 0xA001) : (ushort)(crc >> 1);
            }
            return crc;
        }

        void Write(byte[] report) { lock (writeLock) WriteRaw(report); }

        void WriteRaw(byte[] report)
        {
            uint written;
            if (writeHandle == null || writeHandle.IsInvalid || !Native.WriteFile(writeHandle, report, (uint)report.Length, out written, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not send to the microphone");
        }

        // ---------------------------------------------------------------- reader thread
        void ReadLoop()
        {
            IntPtr buf = Marshal.AllocHGlobal(ReportLen);
            IntPtr ov = Marshal.AllocHGlobal(32);                 // OVERLAPPED (x64)
            IntPtr ev = Native.CreateEvent(IntPtr.Zero, true, false, null);
            bool lost = false;
            try
            {
                while (!stopping)
                {
                    for (int i = 0; i < 32; i++) Marshal.WriteByte(ov, i, 0);
                    Marshal.WriteIntPtr(ov, 24, ev);
                    Native.ResetEvent(ev);
                    uint n;
                    if (!Native.ReadFile(readHandle, buf, ReportLen, out n, ov))
                    {
                        int err = Marshal.GetLastWin32Error();
                        if (err != Native.ERROR_IO_PENDING) { lost = true; break; }
                        while (Native.WaitForSingleObject(ev, 250) != 0)
                        {
                            if (stopping) { Native.CancelIoEx(readHandle, ov); Native.GetOverlappedResult(readHandle, ov, out n, true); return; }
                        }
                        if (!Native.GetOverlappedResult(readHandle, ov, out n, false)) { lost = true; break; }
                    }
                    if (n == 0) continue;
                    var report = new byte[n];
                    Marshal.Copy(buf, report, 0, (int)n);
                    Dispatch(report);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
                Marshal.FreeHGlobal(ov);
                Native.CloseHandle(ev);
                if (lost && !stopping) { var h = Disconnected; if (h != null) h(); }
            }
        }

        void Dispatch(byte[] r)
        {
            if (r.Length < 2 || r[0] != 0x01) return;
            int n = r[1];
            if (n < 11 || 2 + n > r.Length) return;
            // body = r[2 .. 2+n)
            if (r[2] != 0x11 || r[3] != 0x22 || r[8] != 0x70) return;
            ushort crc = Crc16Arc(new ArraySegment<byte>(r, 2, n - 2), n - 2);
            if ((r[2 + n - 2] << 8 | r[2 + n - 1]) != crc) return;
            byte op = r[10];
            if (op == 0x09) { setAck.Set(); return; }      // status reply that follows a set
            if (n < 16) return;
            uint addr = (uint)(r[12] << 24 | r[13] << 16 | r[14] << 8 | r[15]);
            var value = new byte[n - 16];
            Array.Copy(r, 16, value, 0, value.Length);

            if (op == 0x03)
            {
                Pending p = null;
                lock (pendingLock) { if (pending.TryGetValue(addr, out p)) pending.Remove(addr); }
                if (p != null) { p.Value = value; p.Done.Set(); return; }
            }
            if (op == 0x03 || op == 0x04)
            {
                var h = ValueReported;
                if (h != null) h(addr, value);
            }
        }

        public void Dispose()
        {
            stopping = true;
            if (reader != null && reader.IsAlive && reader != Thread.CurrentThread) reader.Join(1000);
            if (readHandle != null) readHandle.Dispose();
            if (writeHandle != null) writeHandle.Dispose();
        }

        // ---------------------------------------------------------------- discovery
        public static string FindControlPath()
        {
            Guid hidGuid;
            Native.HidD_GetHidGuid(out hidGuid);
            IntPtr info = Native.SetupDiGetClassDevs(ref hidGuid, null, IntPtr.Zero, Native.DIGCF_PRESENT | Native.DIGCF_DEVICEINTERFACE);
            if (info == new IntPtr(-1)) return null;
            try
            {
                for (uint i = 0; ; i++)
                {
                    var ifd = new Native.SP_DEVICE_INTERFACE_DATA();
                    ifd.cbSize = Marshal.SizeOf(ifd);
                    if (!Native.SetupDiEnumDeviceInterfaces(info, IntPtr.Zero, ref hidGuid, i, ref ifd)) return null;
                    uint need;
                    Native.SetupDiGetDeviceInterfaceDetail(info, ref ifd, IntPtr.Zero, 0, out need, IntPtr.Zero);
                    IntPtr detail = Marshal.AllocHGlobal((int)need);
                    try
                    {
                        Marshal.WriteInt32(detail, 8);   // cbSize of SP_DEVICE_INTERFACE_DETAIL_DATA_W on x64
                        if (!Native.SetupDiGetDeviceInterfaceDetail(info, ref ifd, detail, need, out need, IntPtr.Zero)) continue;
                        string path = Marshal.PtrToStringUni(detail + 4);
                        string lower = path.ToLowerInvariant();
                        if (!lower.Contains(string.Format("vid_{0:x4}&pid_{1:x4}", Vid, PidMv7Plus))) continue;
                        if (UsagePage(path) == 0xFF01) return path;
                    }
                    finally { Marshal.FreeHGlobal(detail); }
                }
            }
            finally { Native.SetupDiDestroyDeviceInfoList(info); }
        }

        static int UsagePage(string path)
        {
            using (var h = Native.CreateFile(path, Native.GENERIC_READ | Native.GENERIC_WRITE, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE,
                IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) return -1;
                IntPtr pp;
                if (!Native.HidD_GetPreparsedData(h, out pp)) return -1;
                try
                {
                    var caps = new Native.HIDP_CAPS();
                    Native.HidP_GetCaps(pp, ref caps);
                    return caps.UsagePage;
                }
                finally { Native.HidD_FreePreparsedData(pp); }
            }
        }
    }

    static class Native
    {
        public const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
        public const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3, FILE_FLAG_OVERLAPPED = 0x40000000;
        public const uint DIGCF_PRESENT = 0x2, DIGCF_DEVICEINTERFACE = 0x10;
        public const int ERROR_IO_PENDING = 997;

        [StructLayout(LayoutKind.Sequential)]
        public struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential)]
        public struct HIDP_CAPS
        {
            public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
            public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices,
                NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices,
                NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
        }

        [DllImport("hid.dll")] public static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll")] public static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr pp);
        [DllImport("hid.dll")] public static extern bool HidD_FreePreparsedData(IntPtr pp);
        [DllImport("hid.dll")] public static extern int HidP_GetCaps(IntPtr pp, ref HIDP_CAPS caps);
        [DllImport("hid.dll")] public static extern bool HidD_SetNumInputBuffers(SafeFileHandle h, uint n);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, EntryPoint = "SetupDiGetClassDevsW")]
        public static extern IntPtr SetupDiGetClassDevs(ref Guid g, string enumerator, IntPtr parent, uint flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        public static extern bool SetupDiEnumDeviceInterfaces(IntPtr info, IntPtr devInfo, ref Guid g, uint index, ref SP_DEVICE_INTERFACE_DATA d);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "SetupDiGetDeviceInterfaceDetailW")]
        public static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr info, ref SP_DEVICE_INTERFACE_DATA d, IntPtr detail, uint size, out uint need, IntPtr devInfo);
        [DllImport("setupapi.dll")] public static extern bool SetupDiDestroyDeviceInfoList(IntPtr info);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")]
        public static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool WriteFile(SafeFileHandle h, byte[] buf, uint len, out uint written, IntPtr ov);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool ReadFile(SafeFileHandle h, IntPtr buf, uint len, out uint read, IntPtr ov);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetOverlappedResult(SafeFileHandle h, IntPtr ov, out uint n, bool wait);
        [DllImport("kernel32.dll")] public static extern bool CancelIoEx(SafeFileHandle h, IntPtr ov);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateEventW")]
        public static extern IntPtr CreateEvent(IntPtr sa, bool manualReset, bool initial, string name);
        [DllImport("kernel32.dll")] public static extern bool ResetEvent(IntPtr ev);
        [DllImport("kernel32.dll")] public static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
    }
}
