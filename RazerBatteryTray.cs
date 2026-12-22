// RazerBatteryTray - shows your Razer wireless mouse battery percentage in the Windows taskbar tray.
// No dependencies: only Windows' own hid.dll / setupapi.dll + WinForms.
//
// Protocol: Razer's 90-byte HID feature report (struct razer_report in openrazer):
//   [0] status  [1] transaction_id  [2-3] remaining_packets  [4] protocol_type  [5] data_size
//   [6] command_class  [7] command_id  [8-87] arguments  [88] crc (2..87 XOR)  [89] reserved
//   Battery level   : class 0x07, id 0x80 -> arguments[1] (0-255)
//   Charging status : class 0x07, id 0x84 -> arguments[1] (1 = charging)
// Both are read-only "get" commands (high bit of the id = device-to-host); no mouse setting is changed.
// The app never touches the network and writes no files. It only writes to the registry under
// HKCU: the Run key (if you enable "Start with Windows") and its own view setting.
//
// Build: build.bat (uses the .NET Framework 4.x csc.exe that ships with Windows; C# 5 compatible).

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace RazerBatteryTray
{
    static class Native
    {
        public const int DIGCF_PRESENT = 0x02;
        public const int DIGCF_DEVICEINTERFACE = 0x10;
        public const uint GENERIC_READ = 0x80000000;
        public const uint GENERIC_WRITE = 0x40000000;
        public const uint FILE_SHARE_READ = 0x1;
        public const uint FILE_SHARE_WRITE = 0x2;
        public const uint OPEN_EXISTING = 3;
        public const int HIDP_STATUS_SUCCESS = 0x00110000;

        [StructLayout(LayoutKind.Sequential)]
        public struct SP_DEVICE_INTERFACE_DATA
        {
            public int cbSize;
            public Guid InterfaceClassGuid;
            public int Flags;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct HIDD_ATTRIBUTES
        {
            public int Size;
            public ushort VendorID;
            public ushort ProductID;
            public ushort VersionNumber;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct HIDP_CAPS
        {
            public ushort Usage;
            public ushort UsagePage;
            public ushort InputReportByteLength;
            public ushort OutputReportByteLength;
            public ushort FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
            public ushort[] Reserved;
            public ushort NumberLinkCollectionNodes;
            public ushort NumberInputButtonCaps;
            public ushort NumberInputValueCaps;
            public ushort NumberInputDataIndices;
            public ushort NumberOutputButtonCaps;
            public ushort NumberOutputValueCaps;
            public ushort NumberOutputDataIndices;
            public ushort NumberFeatureButtonCaps;
            public ushort NumberFeatureValueCaps;
            public ushort NumberFeatureDataIndices;
        }

        // Note: HidD_* functions return a 1-byte BOOLEAN, not a 4-byte BOOL.
        // Without U1, garbage in the upper register bytes could turn "false" into "true".

        [DllImport("hid.dll")]
        public static extern void HidD_GetHidGuid(out Guid hidGuid);

        [DllImport("hid.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        public static extern bool HidD_GetAttributes(SafeFileHandle h, ref HIDD_ATTRIBUTES attributes);

        [DllImport("hid.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        public static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr preparsedData);

        [DllImport("hid.dll")]
        [return: MarshalAs(UnmanagedType.U1)]
        public static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

        [DllImport("hid.dll")]
        public static extern int HidP_GetCaps(IntPtr preparsedData, out HIDP_CAPS caps);

        [DllImport("hid.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        public static extern bool HidD_SetFeature(SafeFileHandle h, byte[] buffer, int length);

        [DllImport("hid.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        public static extern bool HidD_GetFeature(SafeFileHandle h, byte[] buffer, int length);

        [DllImport("hid.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.U1)]
        public static extern bool HidD_GetProductString(SafeFileHandle h, StringBuilder buffer, int bufferLengthBytes);

        [DllImport("setupapi.dll", SetLastError = true)]
        public static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, int flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        public static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData,
            ref Guid interfaceClassGuid, int memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr deviceInfoSet,
            ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr deviceInterfaceDetailData,
            int deviceInterfaceDetailDataSize, out int requiredSize, IntPtr deviceInfoData);

        [DllImport("setupapi.dll")]
        public static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode,
            IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

        [DllImport("user32.dll")]
        public static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();
    }

    class HidInfo
    {
        public string Path;
        public ushort Pid;
        public int FeatureLen;
        public ushort UsagePage;
        public ushort Usage;
        public string Product;
        public string OpenError;   // null = opened fine
    }

    class QueryResult
    {
        public byte[] Resp;          // response report on success (91 bytes)
        public int Status = -1;      // last status byte seen (-1 = nothing read)
        public bool OtherCommand;    // last response belonged to another command (Synapse may have interleaved)
        public string Error;         // Win32 error

        public bool Ok { get { return Resp != null; } }

        public string Describe()
        {
            if (Error != null) return Error;
            string s;
            switch (Status)
            {
                case -1: s = "no response read"; break;
                case 0x00: s = "no reply yet (00)"; break;
                case 0x01: s = "busy (01)"; break;
                case 0x02: s = "success (02)"; break;
                case 0x03: s = "failed (03)"; break;
                case 0x04: s = "timeout (04), mouse may be off or asleep"; break;
                case 0x05: s = "not supported (05)"; break;
                default: s = "status " + Status.ToString("X2"); break;
            }
            return OtherCommand ? s + ", but the reply was for another command (Synapse?)" : s;
        }
    }

    class BatteryReading
    {
        public bool Ok;
        public int Percent;      // 0-100
        public int Raw;          // 0-255
        public bool Charging;
        public string Product;
        public string Error;

        public static BatteryReading Fail(string error)
        {
            var r = new BatteryReading();
            r.Error = error;
            return r;
        }
    }

    static class Razer
    {
        const ushort VID = 0x1532;
        const int REPORT_LEN = 91; // 1-byte report id (0) + 90-byte Razer report
        const uint SHARE_RW = Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE;

        // Transaction ids differ per device: most new wireless mice use 0x1F,
        // some 0x3F, older ones 0xFF. They are tried in order and the working one is cached.
        static readonly byte[] TransactionIds = { 0x1F, 0x3F, 0xFF, 0x9F };

        // Keep periodic polling and diagnostics from talking to the device at the same time.
        static readonly object IoLock = new object();
        static HidInfo cachedInfo;
        static byte cachedTid;

        public static List<HidInfo> Enumerate()
        {
            var list = new List<HidInfo>();
            Guid hidGuid;
            Native.HidD_GetHidGuid(out hidGuid);
            IntPtr set = Native.SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero,
                Native.DIGCF_PRESENT | Native.DIGCF_DEVICEINTERFACE);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return list;

            try
            {
                for (int i = 0; ; i++)
                {
                    var data = new Native.SP_DEVICE_INTERFACE_DATA();
                    data.cbSize = Marshal.SizeOf(typeof(Native.SP_DEVICE_INTERFACE_DATA));
                    if (!Native.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, i, ref data)) break;

                    int required;
                    Native.SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out required, IntPtr.Zero);
                    if (required <= 0) continue;

                    IntPtr detail = Marshal.AllocHGlobal(required);
                    try
                    {
                        // SP_DEVICE_INTERFACE_DETAIL_DATA_W.cbSize: 8 on x64, 6 on x86
                        Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                        if (!Native.SetupDiGetDeviceInterfaceDetail(set, ref data, detail, required, out required, IntPtr.Zero))
                            continue;
                        string path = Marshal.PtrToStringUni(new IntPtr(detail.ToInt64() + 4));
                        if (path == null || path.IndexOf("vid_1532", StringComparison.OrdinalIgnoreCase) < 0) continue;

                        HidInfo info = ReadInfo(path);
                        if (info != null) list.Add(info);
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(detail);
                    }
                }
            }
            finally
            {
                Native.SetupDiDestroyDeviceInfoList(set);
            }
            return list;
        }

        static HidInfo ReadInfo(string path)
        {
            var info = new HidInfo();
            info.Path = path;
            info.Pid = PidFromPath(path);
            info.Product = "Razer device";

            using (SafeFileHandle h = Native.CreateFile(path, 0, SHARE_RW, IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero))
            {
                if (h.IsInvalid)
                {
                    // Keep it in the list so diagnostics can show it (e.g. another app holds it exclusively)
                    info.OpenError = Win32Message(Marshal.GetLastWin32Error());
                    return info;
                }

                var attr = new Native.HIDD_ATTRIBUTES();
                attr.Size = Marshal.SizeOf(typeof(Native.HIDD_ATTRIBUTES));
                if (Native.HidD_GetAttributes(h, ref attr))
                {
                    if (attr.VendorID != VID) return null;
                    info.Pid = attr.ProductID;
                }

                IntPtr pre;
                if (Native.HidD_GetPreparsedData(h, out pre))
                {
                    try
                    {
                        Native.HIDP_CAPS caps;
                        if (Native.HidP_GetCaps(pre, out caps) == Native.HIDP_STATUS_SUCCESS)
                        {
                            info.FeatureLen = caps.FeatureReportByteLength;
                            info.UsagePage = caps.UsagePage;
                            info.Usage = caps.Usage;
                        }
                    }
                    finally
                    {
                        Native.HidD_FreePreparsedData(pre);
                    }
                }

                var sb = new StringBuilder(128);
                if (Native.HidD_GetProductString(h, sb, sb.Capacity * 2) && sb.Length > 0)
                    info.Product = sb.ToString();
            }
            return info;
        }

        static SafeFileHandle OpenForIo(string path)
        {
            SafeFileHandle h = Native.CreateFile(path, Native.GENERIC_READ | Native.GENERIC_WRITE, SHARE_RW,
                IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero);
            if (!h.IsInvalid) return h;
            h.Dispose();
            // Windows reserves mouse/keyboard collections for itself; opening with zero access
            // still allows feature reports (hidapi does the same).
            return Native.CreateFile(path, 0, SHARE_RW, IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero);
        }

        static byte[] BuildReport(byte tid, byte cmdClass, byte cmdId, byte dataSize)
        {
            var r = new byte[REPORT_LEN];
            // r[0] = report id 0; the Razer report starts at r[1]
            r[1 + 0] = 0x00;       // status (request)
            r[1 + 1] = tid;        // transaction id
            r[1 + 5] = dataSize;
            r[1 + 6] = cmdClass;
            r[1 + 7] = cmdId;
            byte crc = 0;
            for (int i = 2; i < 88; i++) crc ^= r[1 + i];
            r[1 + 88] = crc;
            return r;
        }

        static QueryResult Query(SafeFileHandle h, byte tid, byte cmdClass, byte cmdId, byte dataSize)
        {
            var qr = new QueryResult();
            for (int attempt = 0; attempt < 2; attempt++)
            {
                byte[] req = BuildReport(tid, cmdClass, cmdId, dataSize);
                if (!Native.HidD_SetFeature(h, req, req.Length))
                {
                    qr.Error = "SetFeature: " + Win32Message(Marshal.GetLastWin32Error());
                    return qr;
                }
                Thread.Sleep(60); // the wireless receiver gets the mouse's reply in ~30 ms

                for (int poll = 0; poll < 4; poll++)
                {
                    var resp = new byte[REPORT_LEN];
                    if (!Native.HidD_GetFeature(h, resp, resp.Length))
                    {
                        qr.Error = "GetFeature: " + Win32Message(Marshal.GetLastWin32Error());
                        return qr;
                    }
                    qr.Status = resp[1 + 0];
                    qr.OtherCommand = resp[1 + 6] != cmdClass || resp[1 + 7] != cmdId;
                    if (!qr.OtherCommand)
                    {
                        if (qr.Status == 0x02) { qr.Resp = resp; return qr; }
                        if (qr.Status >= 0x03) return qr; // failed / timeout / not supported: final answer
                    }
                    // 0x00 (not processed yet), 0x01 (busy) or another command's reply: wait a bit
                    Thread.Sleep(50);
                }
            }
            return qr;
        }

        static int Arg(byte[] resp, int index) { return resp[1 + 8 + index]; }

        static int ToPercent(int raw) { return (int)Math.Round(raw * 100.0 / 255.0); }

        static bool IsUsable(HidInfo d) { return d.OpenError == null && d.FeatureLen == REPORT_LEN; }

        static bool IsMouse(HidInfo d) { return d.UsagePage == 0x01 && d.Usage == 0x02; }

        // Mouse collections (usage 01:02) first, then the rest, so another Razer device
        // that reports a battery (keyboard etc.) doesn't shadow the mouse.
        static List<HidInfo> Candidates(List<HidInfo> devices)
        {
            var list = new List<HidInfo>();
            foreach (HidInfo d in devices) if (IsUsable(d) && IsMouse(d)) list.Add(d);
            foreach (HidInfo d in devices) if (IsUsable(d) && !IsMouse(d)) list.Add(d);
            return list;
        }

        static BatteryReading TryDevice(HidInfo info, byte tid)
        {
            using (SafeFileHandle h = OpenForIo(info.Path))
            {
                if (h.IsInvalid) return null;
                QueryResult bat = Query(h, tid, 0x07, 0x80, 0x02);
                if (!bat.Ok) return null;

                var r = new BatteryReading();
                r.Ok = true;
                r.Raw = Arg(bat.Resp, 1);
                r.Percent = ToPercent(r.Raw);
                r.Product = info.Product;

                QueryResult chg = Query(h, tid, 0x07, 0x84, 0x02);
                r.Charging = chg.Ok && Arg(chg.Resp, 1) == 1;
                return r;
            }
        }

        static bool HasValue(BatteryReading r) { return r.Raw > 0 || r.Charging; }

        public static BatteryReading Read()
        {
            lock (IoLock)
            {
                BatteryReading zero = null;
                if (cachedInfo != null)
                {
                    BatteryReading c = TryDevice(cachedInfo, cachedTid);
                    if (c != null && HasValue(c)) return c;
                    if (c != null) zero = c;      // mouse may be asleep; still check whether another interface (e.g. cable) has a value
                    else cachedInfo = null;       // device is gone, rescan
                }

                List<HidInfo> devices = Enumerate();
                foreach (HidInfo d in Candidates(devices))
                {
                    if (cachedInfo != null && string.Equals(d.Path, cachedInfo.Path, StringComparison.OrdinalIgnoreCase))
                        continue; // just tried

                    foreach (byte tid in TransactionIds)
                    {
                        BatteryReading r = TryDevice(d, tid);
                        if (r == null) continue;
                        if (HasValue(r))
                        {
                            cachedInfo = d;
                            cachedTid = tid;
                            return r;
                        }
                        if (zero == null) zero = r;
                        break; // this interface accepted the command; other tids give the same result
                    }
                }

                if (zero != null) return zero;
                return BatteryReading.Fail(devices.Count == 0
                    ? "no Razer device found"
                    : "battery not readable (mouse may be off or asleep)");
            }
        }

        public static string Diagnostics()
        {
            lock (IoLock)
            {
                var sb = new StringBuilder();
                sb.AppendLine("RazerBatteryTray diagnostics, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                sb.AppendLine(Environment.OSVersion + (Environment.Is64BitProcess ? " (64-bit)" : " (32-bit)"));
                List<HidInfo> devices = Enumerate();
                sb.AppendLine("Razer HID interfaces: " + devices.Count);

                foreach (HidInfo d in devices)
                {
                    sb.AppendLine();
                    sb.AppendLine(string.Format("{0} | PID {1:X4} | {2} | usage {3:X4}:{4:X4} | feature {5}",
                        d.Product, d.Pid, InterfaceOf(d.Path), d.UsagePage, d.Usage, d.FeatureLen));
                    if (d.OpenError != null) { sb.AppendLine("   cannot open: " + d.OpenError); continue; }
                    if (d.FeatureLen != REPORT_LEN) { sb.AppendLine("   (not a control interface, skipped)"); continue; }

                    using (SafeFileHandle h = OpenForIo(d.Path))
                    {
                        if (h.IsInvalid)
                        {
                            sb.AppendLine("   cannot open for I/O: " + Win32Message(Marshal.GetLastWin32Error()));
                            continue;
                        }
                        foreach (byte tid in TransactionIds)
                        {
                            QueryResult bat = Query(h, tid, 0x07, 0x80, 0x02);
                            if (!bat.Ok)
                            {
                                sb.AppendLine(string.Format("   tid {0:X2}: {1}", tid, bat.Describe()));
                                continue;
                            }
                            int raw = Arg(bat.Resp, 1);
                            QueryResult chg = Query(h, tid, 0x07, 0x84, 0x02);
                            sb.AppendLine(string.Format("   tid {0:X2}: OK  raw={1}  {2}%  charging={3}",
                                tid, raw, ToPercent(raw), chg.Ok ? Arg(chg.Resp, 1).ToString() : chg.Describe()));
                        }
                    }
                }
                return sb.ToString();
            }
        }

        static string Win32Message(int code)
        {
            return code + " (" + new System.ComponentModel.Win32Exception(code).Message + ")";
        }

        static string InterfaceOf(string path)
        {
            Match m = Regex.Match(path, @"mi_[0-9a-f]{2}(&col[0-9a-f]{2})?", RegexOptions.IgnoreCase);
            return m.Success ? m.Value.ToLowerInvariant() : "-";
        }

        static ushort PidFromPath(string path)
        {
            Match m = Regex.Match(path, @"pid_([0-9a-f]{4})", RegexOptions.IgnoreCase);
            return m.Success ? Convert.ToUInt16(m.Groups[1].Value, 16) : (ushort)0;
        }
    }

    // App icon: build.bat embeds app.ico both as the exe icon (/win32icon) and as a managed
    // resource (/resource). Loading it from the resource gives crisp 16/20/24 px versions for
    // window title bars. Returns null if app.ico was missing at build time; the app still works.
    static class AppIcon
    {
        static Icon cached;
        static bool tried;

        public static Icon Get()
        {
            if (tried) return cached;
            tried = true;
            try
            {
                using (System.IO.Stream s = typeof(AppIcon).Assembly.GetManifestResourceStream("RazerBatteryTray.app.ico"))
                {
                    if (s != null) cached = new Icon(s);
                }
            }
            catch { cached = null; }
            return cached;
        }
    }

    enum BatteryTone { Good, Mid, Low, Charging, Inactive }
    enum TrayStyle { Bar, Badge }

    // Tray icon, two styles (right-click > Style):
    //   Bar   : large digits + level bar underneath (bar length = charge, color = state)
    //   Badge : rounded badge in the state color with dark digits
    // At 16 px (100% scale) every pixel is placed by hand; other scales upscale that drawing.
    static class TrayRenderer
    {
        public static bool TaskbarIsLight()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false))
                {
                    object v = k == null ? null : k.GetValue("SystemUsesLightTheme");
                    return v is int && (int)v == 1;
                }
            }
            catch { return false; }
        }

        // Bold 6x10 digits (2 px strokes)
        static readonly string[][] Bold610 =
        {
            new[] { ".####.", "##..##", "##..##", "##..##", "##..##", "##..##", "##..##", "##..##", "##..##", ".####." }, // 0
            new[] { "..##..", ".###..", "..##..", "..##..", "..##..", "..##..", "..##..", "..##..", "..##..", "..##.." }, // 1
            new[] { ".####.", "##..##", "....##", "....##", "...##.", "..##..", ".##...", "##....", "##....", "######" }, // 2
            new[] { ".####.", "##..##", "....##", "....##", "..###.", "....##", "....##", "....##", "##..##", ".####." }, // 3
            new[] { "....##", "...###", "..####", ".##.##", "##..##", "##..##", "######", "....##", "....##", "....##" }, // 4
            new[] { "######", "##....", "##....", "#####.", "....##", "....##", "....##", "....##", "##..##", ".####." }, // 5
            new[] { ".####.", "##..##", "##....", "##....", "#####.", "##..##", "##..##", "##..##", "##..##", ".####." }, // 6
            new[] { "######", "....##", "....##", "...##.", "...##.", "..##..", "..##..", "..##..", "..##..", "..##.." }, // 7
            new[] { ".####.", "##..##", "##..##", "##..##", ".####.", "##..##", "##..##", "##..##", "##..##", ".####." }, // 8
            new[] { ".####.", "##..##", "##..##", "##..##", "##..##", ".#####", "....##", "....##", "##..##", ".####." }, // 9
        };
        // 7x11: derived from 6x10 by duplicating one column and one row (larger digits for the Bar style)
        static readonly string[][] Bold711 = Widen(Bold610);
        // "100" has three digits, so it uses narrow glyphs
        static readonly string[] One310 = { ".#.", "##.", ".#.", ".#.", ".#.", ".#.", ".#.", ".#.", ".#.", ".#." };
        static readonly string[] Zero410 = { ".##.", "#..#", "#..#", "#..#", "#..#", "#..#", "#..#", "#..#", "#..#", ".##." };

        static string[][] Widen(string[][] src)
        {
            var res = new string[src.Length][];
            for (int i = 0; i < src.Length; i++)
            {
                var rows = new List<string>();
                foreach (string r in src[i]) rows.Add(r.Substring(0, 3) + r.Substring(2));
                rows.Insert(5, rows[5]);
                res[i] = rows.ToArray();
            }
            return res;
        }

        public static Color ToneColor(BatteryTone tone)
        {
            switch (tone)
            {
                case BatteryTone.Good: return Color.FromArgb(0x30, 0xD1, 0x58);
                case BatteryTone.Mid: return Color.FromArgb(0xFF, 0xAA, 0x00);
                case BatteryTone.Low: return Color.FromArgb(0xFF, 0x45, 0x3A);
                case BatteryTone.Charging: return Color.FromArgb(0x1E, 0x90, 0xFF);
                default: return Color.FromArgb(0x8C, 0x8C, 0x8C);
            }
        }

        public static Bitmap Render(int S, string text, float level, BatteryTone tone, bool light, TrayStyle style)
        {
            Color accent = ToneColor(tone);
            Bitmap b16;
            if (style == TrayStyle.Badge)
            {
                b16 = Badge16(text, accent, Color.FromArgb(0x14, 0x14, 0x14));
            }
            else
            {
                Color fg = tone == BatteryTone.Inactive ? accent : (light ? Color.FromArgb(0x1A, 0x1A, 0x1A) : Color.White);
                Color track = light ? Color.FromArgb(60, 0, 0, 0) : Color.FromArgb(70, 255, 255, 255);
                b16 = Bar16(text, level, accent, fg, track);
            }
            if (S == 16) return b16;

            // Scales other than 100%: upscale the 16 px drawing (sharp at exact multiples, smooth otherwise)
            using (b16)
            {
                var bmp = new Bitmap(S, S, PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.InterpolationMode = S % 16 == 0 ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImage(b16, new Rectangle(0, 0, S, S), new Rectangle(0, 0, 16, 16), GraphicsUnit.Pixel);
                }
                return bmp;
            }
        }

        static Bitmap Bar16(string text, float level, Color accent, Color fg, Color track)
        {
            var bmp = new Bitmap(16, 16, PixelFormat.Format32bppArgb);
            Plot(bmp, text, 0, 1, 16, 11, Bold711, fg);                // digit area: y 1..11
            int fillW = level <= 0f ? 0 : Math.Max(1, (int)Math.Round(16 * level));
            for (int x = 0; x < 16; x++)                               // bar: y 14..15
            {
                Color c = x < fillW ? accent : track;
                bmp.SetPixel(x, 14, c);
                bmp.SetPixel(x, 15, c);
            }
            return bmp;
        }

        static Bitmap Badge16(string text, Color accent, Color ink)
        {
            var bmp = new Bitmap(16, 16, PixelFormat.Format32bppArgb);
            for (int y = 0; y < 16; y++)
            {
                for (int x = 0; x < 16; x++)
                {
                    int d = Math.Min(x, 15 - x) + Math.Min(y, 15 - y);
                    if (d == 0) continue;                                // rounded corner
                    bmp.SetPixel(x, y, Color.FromArgb(d == 1 ? 128 : 255, accent));
                }
            }
            Plot(bmp, text, 0, 3, 16, 10, Bold610, ink);              // digit area: y 3..12
            return bmp;
        }

        // Draws text pixel by pixel, centered in the box. "–" and "…" become a dash/dots, "100" uses narrow digits.
        static void Plot(Bitmap bmp, string text, int boxX, int boxY, int boxW, int boxH, string[][] font, Color color)
        {
            int cx = boxX + boxW / 2, cy = boxY + boxH / 2;
            if (text == "–" || text == "-")
            {
                for (int x = cx - 3; x < cx + 3; x++) { bmp.SetPixel(x, cy - 1, color); bmp.SetPixel(x, cy, color); }
                return;
            }
            if (text == "…")
            {
                for (int x = cx - 5; x <= cx + 3; x += 4)
                    for (int dx = 0; dx < 2; dx++) { bmp.SetPixel(x + dx, cy - 1, color); bmp.SetPixel(x + dx, cy, color); }
                return;
            }

            bool narrow = text.Length >= 3;
            var glyphs = new List<string[]>();
            int total = 0;
            foreach (char ch in text)
            {
                string[] g = narrow ? (ch == '1' ? One310 : ch == '0' ? Zero410 : null)
                                    : (ch >= '0' && ch <= '9' ? font[ch - '0'] : null);
                if (g == null) return;
                glyphs.Add(g);
                total += g[0].Length;
            }
            total += glyphs.Count - 1;                                 // 1 px between digits
            if (total > boxW) return;
            int sx = boxX + (boxW - total) / 2;
            int sy = boxY + (boxH - glyphs[0].Length) / 2;
            foreach (string[] g in glyphs)
            {
                for (int r = 0; r < g.Length; r++)
                    for (int c = 0; c < g[r].Length; c++)
                        if (g[r][c] == '#') bmp.SetPixel(sx + c, sy + r, color);
                sx += g[0].Length + 1;
            }
        }
    }

    class TrayApp : ApplicationContext
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string AppName = "RazerBatteryTray";
        const int PollMs = 60 * 1000;
        const int LowThreshold = 15;

        readonly NotifyIcon tray;
        readonly System.Windows.Forms.Timer timer;
        readonly Control invoker;
        readonly ToolStripMenuItem startupItem;
        readonly ToolStripMenuItem diagItem;
        IntPtr currentHIcon = IntPtr.Zero;
        int busy;                 // 1 while a background read is running (Interlocked)
        volatile bool exiting;
        bool lowWarned;
        BatteryReading lastReading;   // kept to redraw the icon when the theme or style changes
        TrayStyle style;
        ToolStripMenuItem barItem, badgeItem;
        const string SettingsKey = @"Software\RazerBatteryTray";


        public TrayApp()
        {
            // Hidden window used to marshal calls from background threads to the UI thread; create its handle now.
            invoker = new Control();
            if (invoker.Handle == IntPtr.Zero) throw new InvalidOperationException("Could not create hidden window");

            var menu = new ContextMenuStrip();
            menu.Items.Add("Refresh now", null, delegate { Refresh(); });
            startupItem = new ToolStripMenuItem("Start with Windows");
            startupItem.Checked = IsStartupEnabled();
            startupItem.Click += delegate { ToggleStartup(); };
            menu.Items.Add(startupItem);
            diagItem = new ToolStripMenuItem("Diagnostics");
            diagItem.Click += delegate { RunDiagnostics(); };
            menu.Items.Add(diagItem);
            style = LoadStyle();
            var viewItem = new ToolStripMenuItem("Style");
            barItem = new ToolStripMenuItem("Number + bar");
            barItem.Click += delegate { SetStyle(TrayStyle.Bar); };
            badgeItem = new ToolStripMenuItem("Color badge");
            badgeItem.Click += delegate { SetStyle(TrayStyle.Badge); };
            viewItem.DropDownItems.Add(barItem);
            viewItem.DropDownItems.Add(badgeItem);
            menu.Items.Add(viewItem);
            UpdateStyleChecks();
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, delegate { ExitThread(); });

            tray = new NotifyIcon();
            tray.ContextMenuStrip = menu;
            tray.Text = "Razer battery: reading…";
            SetIcon("…", 0f, BatteryTone.Inactive);
            tray.Visible = true;
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            tray.MouseClick += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) Refresh();
            };

            timer = new System.Windows.Forms.Timer();
            timer.Interval = PollMs;
            timer.Tick += delegate { Refresh(); };
            timer.Start();

            Refresh();
        }

        void PostToUi(MethodInvoker action)
        {
            if (exiting) return;
            try { invoker.BeginInvoke(action); }
            catch (InvalidOperationException) { } // while shutting down (ObjectDisposedException derives from this)
        }

        void Refresh()
        {
            if (Interlocked.Exchange(ref busy, 1) == 1) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                BatteryReading r;
                try { r = Razer.Read(); }
                catch (Exception ex) { r = BatteryReading.Fail(ex.Message); }
                finally { Interlocked.Exchange(ref busy, 0); }
                PostToUi(delegate { Apply(r); });
            });
        }

        void Apply(BatteryReading r)
        {
            if (exiting) return;
            lastReading = r;
            try
            {
                if (!r.Ok || (r.Raw == 0 && !r.Charging))
                {
                    SetIcon("–", 0f, BatteryTone.Inactive);
                    SetTooltip("Razer: " + (r.Ok ? "mouse is off or asleep" : r.Error));
                    return;
                }

                BatteryTone tone = r.Charging ? BatteryTone.Charging
                                 : r.Percent <= 20 ? BatteryTone.Low
                                 : r.Percent <= 50 ? BatteryTone.Mid
                                 : BatteryTone.Good;
                SetIcon(r.Percent.ToString(), r.Percent / 100f, tone);
                SetTooltip(string.Format("{0}: {1}%{2}", r.Product, r.Percent, r.Charging ? " (charging)" : ""));

                if (!r.Charging && r.Percent <= LowThreshold && !lowWarned)
                {
                    lowWarned = true;
                    tray.ShowBalloonTip(5000, "Mouse battery low",
                        string.Format("{0} is at {1}%. Time to charge it.", r.Product, r.Percent), ToolTipIcon.Warning);
                }
                if (r.Charging || r.Percent > LowThreshold + 5) lowWarned = false;
            }
            catch (Exception ex)
            {
                try { SetTooltip("Razer: error, " + ex.Message); } catch { }
            }
        }

        void SetTooltip(string text)
        {
            // On .NET Framework NotifyIcon.Text is limited to 63 characters; longer throws
            tray.Text = text.Length > 63 ? text.Substring(0, 62) + "…" : text;
        }

        void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            // Redraw when the light/dark theme changes
            PostToUi(delegate
            {
                if (lastReading != null) Apply(lastReading);
                else SetIcon("…", 0f, BatteryTone.Inactive);
            });
        }

        void SetIcon(string text, float level, BatteryTone tone)
        {
            int size = SystemInformation.SmallIconSize.Width;
            if (size < 16) size = 16;

            bool light = TrayRenderer.TaskbarIsLight();
            using (Bitmap bmp = TrayRenderer.Render(size, text, level, tone, light, style))
            {
                IntPtr hIcon = bmp.GetHicon();
                tray.Icon = Icon.FromHandle(hIcon);
                // The shell keeps its own copy, so the old icon can be destroyed now
                if (currentHIcon != IntPtr.Zero) Native.DestroyIcon(currentHIcon);
                currentHIcon = hIcon;
            }
        }

        TrayStyle LoadStyle()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(SettingsKey, false))
                {
                    object v = k == null ? null : k.GetValue("Style");
                    return "Badge".Equals(v as string) ? TrayStyle.Badge : TrayStyle.Bar;
                }
            }
            catch { return TrayStyle.Bar; }
        }

        void SetStyle(TrayStyle s)
        {
            style = s;
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(SettingsKey))
                    k.SetValue("Style", s == TrayStyle.Badge ? "Badge" : "Bar");
            }
            catch { }   // if saving fails it still applies to this session
            UpdateStyleChecks();
            if (lastReading != null) Apply(lastReading);
            else SetIcon("…", 0f, BatteryTone.Inactive);
        }

        void UpdateStyleChecks()
        {
            barItem.Checked = style == TrayStyle.Bar;
            badgeItem.Checked = style == TrayStyle.Badge;
        }

        void RunDiagnostics()
        {
            diagItem.Enabled = false;
            diagItem.Text = "Diagnostics (running…)";
            ThreadPool.QueueUserWorkItem(delegate
            {
                string text;
                try { text = Razer.Diagnostics(); }
                catch (Exception ex) { text = "Error: " + ex; }
                PostToUi(delegate
                {
                    diagItem.Enabled = true;
                    diagItem.Text = "Diagnostics";
                    ShowTextWindow("RazerBatteryTray: Diagnostics", text);
                });
            });
        }

        static void ShowTextWindow(string title, string text)
        {
            var f = new Form();
            f.Text = title;
            f.StartPosition = FormStartPosition.CenterScreen;
            f.Size = new Size(820, 480);
            f.TopMost = true;
            Icon appIcon = AppIcon.Get();
            if (appIcon != null) f.Icon = appIcon; else f.ShowIcon = false;

            var tb = new TextBox();
            tb.Multiline = true;
            tb.ReadOnly = true;
            tb.WordWrap = false;
            tb.ScrollBars = ScrollBars.Both;
            tb.Dock = DockStyle.Fill;
            tb.Font = new Font("Consolas", 10f);
            tb.Text = text;

            var copy = new Button();
            copy.Text = "Copy to clipboard";
            copy.Dock = DockStyle.Bottom;
            copy.Height = 34;
            copy.Click += delegate
            {
                Clipboard.SetText(text);
                copy.Text = "Copied";
            };

            // Dock order: add Fill first, then Bottom
            f.Controls.Add(tb);
            f.Controls.Add(copy);
            f.Show();
            f.Activate();
        }

        static bool IsStartupEnabled()
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, false))
            {
                return k != null && k.GetValue(AppName) != null;
            }
        }

        void ToggleStartup()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (IsStartupEnabled()) k.DeleteValue(AppName, false);
                    else k.SetValue(AppName, "\"" + Application.ExecutablePath + "\"");
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("Could not change the startup setting: " + ex.Message, AppName);
            }
            startupItem.Checked = IsStartupEnabled();
        }

        protected override void ExitThreadCore()
        {
            exiting = true;
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            timer.Stop();
            tray.Visible = false;
            tray.Dispose();
            if (currentHIcon != IntPtr.Zero) Native.DestroyIcon(currentHIcon);
            currentHIcon = IntPtr.Zero;
            invoker.Dispose();
            base.ExitThreadCore();
        }
    }

    static class Program
    {
        [STAThread]
        static void Main()
        {
            bool created;
            using (var mutex = new Mutex(true, "Local\\RazerBatteryTray_SingleInstance", out created))
            {
                if (!created)
                {
                    MessageBox.Show("RazerBatteryTray is already running.\nIts icon may be under the ^ (hidden icons) arrow in the taskbar.",
                        "RazerBatteryTray");
                    return;
                }

                try { Native.SetProcessDPIAware(); } catch { }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new TrayApp());
            }
        }
    }
}
