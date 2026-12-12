// Battery temperature auto-detection for any Windows laptop.
//  1. Windows' battery class driver (IOCTL_BATTERY_QUERY_INFORMATION / BatteryTemperature): no admin, no extra driver,
//     but only some laptop models implement it.
//  2. The laptop's own BIOS: parse the ACPI tables (DSDT/SSDTs, which Windows keeps in the registry), list the fields the
//     BIOS declares in the Embedded Controller, pick names that look like a battery temperature, and keep the first one
//     whose live value is plausible. Reading the EC needs the PawnIO driver and admin (read-only).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace LaptopWidget
{
    public interface IBatteryTemp
    {
        double? Read();          // degrees C, or null
        string Description { get; }
    }

    public class BatteryStatic
    {
        public double DesignWh, FullWh;   // design (rated) capacity and current full-charge capacity
        public int? Cycles;
        public string Chemistry;
        public double HealthPct { get { return DesignWh > 0 ? 100.0 * FullWh / DesignWh : 0; } }
    }

    // ---------- 1. Windows battery driver ----------
    public sealed class IoctlBatteryTemp : IBatteryTemp
    {
        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }
        [StructLayout(LayoutKind.Sequential)]
        struct BATTERY_QUERY_INFORMATION { public uint BatteryTag; public int InformationLevel; public int AtRate; }

        [DllImport("setupapi.dll", SetLastError = true)] static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr h, int flags);
        [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr info, ref Guid g, int i, ref SP_DEVICE_INTERFACE_DATA d);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA d, IntPtr detail, int size, out int required, IntPtr info);
        [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(IntPtr h, uint code, ref uint inBuf, int inSize, out uint outBuf, int outSize, out int ret, IntPtr ov);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(IntPtr h, uint code, ref BATTERY_QUERY_INFORMATION inBuf, int inSize, out uint outBuf, int outSize, out int ret, IntPtr ov);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        static Guid GUID_DEVICE_BATTERY = new Guid("72631e54-78a4-11d0-bcf7-00aa00b7b32a");
        const uint IOCTL_BATTERY_QUERY_TAG = 0x294040, IOCTL_BATTERY_QUERY_INFORMATION = 0x294044;
        readonly string _path;

        IoctlBatteryTemp(string path) { _path = path; }
        public string Description { get { return "Windows battery driver"; } }

        static List<string> BatteryPaths()
        {
            var paths = new List<string>();
            IntPtr set = SetupDiGetClassDevs(ref GUID_DEVICE_BATTERY, IntPtr.Zero, IntPtr.Zero, 0x12);   // PRESENT | DEVICEINTERFACE
            if (set == new IntPtr(-1)) return paths;
            try
            {
                for (int i = 0; ; i++)
                {
                    var did = new SP_DEVICE_INTERFACE_DATA(); did.cbSize = Marshal.SizeOf(did);
                    if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref GUID_DEVICE_BATTERY, i, ref did)) break;
                    int need;
                    SetupDiGetDeviceInterfaceDetail(set, ref did, IntPtr.Zero, 0, out need, IntPtr.Zero);
                    IntPtr buf = Marshal.AllocHGlobal(need);
                    try
                    {
                        Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                        if (SetupDiGetDeviceInterfaceDetail(set, ref did, buf, need, out need, IntPtr.Zero))
                            paths.Add(Marshal.PtrToStringUni(new IntPtr(buf.ToInt64() + 4)));
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return paths;
        }

        public double? Read()
        {
            IntPtr h = CreateFile(_path, 0xC0000000, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
            if (h == new IntPtr(-1)) return null;
            try
            {
                uint wait = 0, tag; int ret;
                if (!DeviceIoControl(h, IOCTL_BATTERY_QUERY_TAG, ref wait, 4, out tag, 4, out ret, IntPtr.Zero) || tag == 0) return null;
                var q = new BATTERY_QUERY_INFORMATION { BatteryTag = tag, InformationLevel = 2 };   // BatteryTemperature
                uint raw;
                if (!DeviceIoControl(h, IOCTL_BATTERY_QUERY_INFORMATION, ref q, Marshal.SizeOf(q), out raw, 4, out ret, IntPtr.Zero)) return null;
                double c = raw / 10.0 - 273.15;                     // tenths of a kelvin
                return c > 0 && c < 80 ? c : (double?)null;
            }
            finally { CloseHandle(h); }
        }

        /// design capacity (the manufacturer's rating), what the battery holds now, cycle count and chemistry.
        /// From Windows' battery driver (IOCTL_BATTERY_QUERY_INFORMATION / BatteryInformation): no admin needed.
        public static BatteryStatic QueryStatic()
        {
            foreach (string p in BatteryPaths())
            {
                IntPtr h = CreateFile(p, 0xC0000000, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
                if (h == new IntPtr(-1)) continue;
                try
                {
                    uint wait = 0, tag; int ret;
                    if (!DeviceIoControl(h, IOCTL_BATTERY_QUERY_TAG, ref wait, 4, out tag, 4, out ret, IntPtr.Zero) || tag == 0) continue;
                    var q = new BATTERY_QUERY_INFORMATION { BatteryTag = tag, InformationLevel = 0 };   // BatteryInformation
                    var info = new byte[36];
                    if (!DeviceIoControl(h, IOCTL_BATTERY_QUERY_INFORMATION, ref q, Marshal.SizeOf(q), info, info.Length, out ret, IntPtr.Zero) || ret < 36) continue;
                    // BATTERY_INFORMATION: Capabilities, Technology, Reserved[3], Chemistry[4], DesignedCapacity, FullChargedCapacity,
                    // DefaultAlert1, DefaultAlert2, CriticalBias, CycleCount (capacities in mWh)
                    uint design = BitConverter.ToUInt32(info, 12), full = BitConverter.ToUInt32(info, 16), cycles = BitConverter.ToUInt32(info, 32);
                    if (design == 0 || design == 0xFFFFFFFF || full == 0xFFFFFFFF) continue;
                    return new BatteryStatic
                    {
                        DesignWh = design / 1000.0, FullWh = full / 1000.0,
                        Cycles = cycles > 0 && cycles < 100000 ? (int?)cycles : null,
                        Chemistry = Encoding.ASCII.GetString(info, 8, 4).TrimEnd('\0', ' ')
                    };
                }
                finally { CloseHandle(h); }
            }
            return null;
        }
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(IntPtr h, uint code, ref BATTERY_QUERY_INFORMATION inBuf, int inSize, byte[] outBuf, int outSize, out int ret, IntPtr ov);

        public static IBatteryTemp Probe(StringBuilder log)
        {
            foreach (string p in BatteryPaths())
            {
                var t = new IoctlBatteryTemp(p);
                double? v = t.Read();
                log.AppendLine("battery driver " + p + ": " + (v.HasValue ? v.Value.ToString("0.0") + " C" : "temperature not supported"));
                if (v.HasValue) return t;
            }
            return null;
        }
    }

    // ---------- 2. Embedded Controller field declared by the BIOS ----------
    public sealed class EcBatteryTemp : IBatteryTemp
    {
        readonly AcpiEc _ec; readonly byte _addr; readonly int _bits; readonly string _name;
        public EcBatteryTemp(AcpiEc ec, string name, byte addr, int bits) { _ec = ec; _name = name; _addr = addr; _bits = bits; }
        public string Description { get { return "EC field " + _name + " at 0x" + _addr.ToString("X2") + " (from the BIOS ACPI tables)"; } }

        public double? Read()
        {
            if (_bits == 16)
            {
                int raw = _ec.ReadWord(_addr);
                // tenths of a kelvin (the ACPI convention), accepted between 0 and 80 C
                if (raw >= 2732 && raw <= 3532) return raw / 10.0 - 273.15;
                return null;
            }
            int b = _ec.ReadByte(_addr);
            return b >= 5 && b <= 80 ? b : (double?)null;   // plain degrees C
        }
    }

    public static class BatteryProbe
    {
        // field names BIOS vendors use for the battery temperature
        static readonly Regex Word16 = new Regex(@"^(B[0-9A-Z]?TM|BTM[0-9P]?|BTMP|B[0-9]TMP|BATM|BTEM|TBAT|BAT[0-9]T)$");
        static readonly Regex Byte8 = new Regex(@"^(B[0-9]TP|BTP[0-9]?|BTMP|BTEM|TBAT|BATT|BT[0-9]T)$");

        public static IBatteryTemp Detect(AcpiEc ec, StringBuilder log)
        {
            IBatteryTemp t = null;
            try { t = IoctlBatteryTemp.Probe(log); } catch (Exception ex) { log.AppendLine("battery driver probe failed: " + ex.Message); }
            if (t != null) return t;

            if (ec == null) { log.AppendLine("EC not available (needs PawnIO + admin)"); return null; }
            List<AcpiTables.EcField> fields;
            try { fields = AcpiTables.EcFields(); }
            catch (Exception ex) { log.AppendLine("ACPI tables unreadable: " + ex.Message); return null; }
            log.AppendLine("BIOS declares " + fields.Count + " EC fields");

            // 16-bit kelvin fields first (most common), then 8-bit Celsius fields
            var candidates = fields.Where(f => f.Bits == 16 && f.Bit == 0 && Word16.IsMatch(f.Name))
                          .Concat(fields.Where(f => f.Bits == 8 && f.Bit == 0 && Byte8.IsMatch(f.Name)));
            foreach (AcpiTables.EcField f in candidates)
            {
                if (f.Offset > 255) continue;
                var c = new EcBatteryTemp(ec, f.Name, (byte)f.Offset, f.Bits);
                double? v1 = c.Read(); System.Threading.Thread.Sleep(50); double? v2 = c.Read();
                log.AppendLine("candidate " + f.Name + " @0x" + f.Offset.ToString("X2") + " (" + f.Bits + " bit): " +
                               (v1.HasValue ? v1.Value.ToString("0.0") : "-") + " / " + (v2.HasValue ? v2.Value.ToString("0.0") : "-"));
                if (v1.HasValue && v2.HasValue && Math.Abs(v1.Value - v2.Value) < 2) return c;
            }
            log.AppendLine("no battery temperature field found");
            return null;
        }
    }

    // ---------- minimal ACPI AML reader: EmbeddedControl OperationRegions and their Field() lists ----------
    public static class AcpiTables
    {
        public class EcField { public string Region, Name; public int Offset, Bit, Bits; }

        static IEnumerable<byte[]> Tables()
        {
            using (RegistryKey acpi = Registry.LocalMachine.OpenSubKey(@"HARDWARE\ACPI"))
            {
                if (acpi == null) yield break;
                foreach (string sig in acpi.GetSubKeyNames())
                {
                    if (sig != "DSDT" && !sig.StartsWith("SSD")) continue;
                    foreach (byte[] t in Blobs(acpi.OpenSubKey(sig))) yield return t;
                }
            }
        }
        static IEnumerable<byte[]> Blobs(RegistryKey k)
        {
            if (k == null) yield break;
            using (k)
            {
                var v = k.GetValue("00000000") as byte[];
                if (v != null) yield return v;
                foreach (string sub in k.GetSubKeyNames())
                    foreach (byte[] b in Blobs(k.OpenSubKey(sub))) yield return b;
            }
        }

        public static List<EcField> EcFields()
        {
            var all = new List<EcField>();
            foreach (byte[] t in Tables()) all.AddRange(Parse(t));
            return all;
        }

        static int PkgLength(byte[] b, int i, out int next)
        {
            int lead = b[i], n = lead >> 6;
            if (n == 0) { next = i + 1; return lead & 0x3F; }
            int val = lead & 0x0F;
            for (int k = 0; k < n; k++) val |= b[i + 1 + k] << (4 + 8 * k);
            next = i + 1 + n; return val;
        }
        static bool Lead(byte c) { return c == 0x5F || (c >= 0x41 && c <= 0x5A); }
        static bool Tail(byte c) { return Lead(c) || (c >= 0x30 && c <= 0x39); }
        static string NameSeg(byte[] b, int i)
        {
            if (i + 4 > b.Length || !Lead(b[i]) || !Tail(b[i + 1]) || !Tail(b[i + 2]) || !Tail(b[i + 3])) return null;
            return Encoding.ASCII.GetString(b, i, 4);
        }
        static string NameString(byte[] b, int i, out int next)
        {
            next = i;
            while (i < b.Length && (b[i] == 0x5C || b[i] == 0x5E)) i++;
            if (i >= b.Length) return null;
            var segs = new List<string>(); int count;
            if (b[i] == 0x00) { next = i + 1; return ""; }
            if (b[i] == 0x2E) { count = 2; i++; }
            else if (b[i] == 0x2F) { count = b[i + 1]; i += 2; }
            else count = 1;
            for (int k = 0; k < count; k++) { string s = NameSeg(b, i); if (s == null) return null; segs.Add(s); i += 4; }
            next = i; return string.Join(".", segs);
        }

        static List<EcField> Parse(byte[] b)
        {
            // EmbeddedControl regions: OperationRegion = 5B 80 NameString RegionSpace(0x03) ...
            var regions = new HashSet<string>();
            for (int i = 36; i < b.Length - 3; i++)
            {
                if (b[i] != 0x5B || b[i + 1] != 0x80) continue;
                int j; string n = NameString(b, i + 2, out j);
                if (n != null && j < b.Length && b[j] == 0x03) regions.Add(Last(n));
            }
            var fields = new List<EcField>();
            if (regions.Count == 0) return fields;
            // Field = 5B 81 PkgLength NameString FieldFlags FieldList
            for (int i = 36; i < b.Length - 3; i++)
            {
                if (b[i] != 0x5B || b[i + 1] != 0x81) continue;
                try
                {
                    int j; int len = PkgLength(b, i + 2, out j); int end = i + 2 + len;
                    string region = NameString(b, j, out j);
                    if (region == null || !regions.Contains(Last(region)) || end > b.Length) continue;
                    j++;   // flags
                    int bit = 0;
                    while (j < end)
                    {
                        byte c = b[j];
                        if (c == 0x00) { int n2; bit += PkgLength(b, j + 1, out n2); j = n2; }      // reserved / offset
                        else if (c == 0x01) j += 3;                                                // AccessField
                        else if (c == 0x03) j += 4;                                                // ExtendedAccessField
                        else if (c == 0x02) break;                                                 // ConnectField
                        else
                        {
                            string nm = NameSeg(b, j); if (nm == null) break;
                            int n3; int width = PkgLength(b, j + 4, out n3); j = n3;
                            fields.Add(new EcField { Region = Last(region), Name = nm, Offset = bit / 8, Bit = bit % 8, Bits = width });
                            bit += width;
                        }
                    }
                }
                catch (IndexOutOfRangeException) { }
            }
            return fields;
        }
        static string Last(string path) { int k = path.LastIndexOf('.'); return k >= 0 ? path.Substring(k + 1) : path; }
    }
}
