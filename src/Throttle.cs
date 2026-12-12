// CPU throttling detection (Intel), read-only.
// Reads the CPU's own throttling flags through the signed PawnIO driver and its signed IntelMSR module:
//   MSR_PERF_LIMIT_REASONS (0x64F): why the cores are being held below the requested speed (newer module versions)
//   IA32_PACKAGE_THERM_STATUS (0x1B1): thermal and power-limit status bits (allowed by every module version)
using System;
using System.IO;
using System.Runtime.InteropServices;

namespace LaptopWidget
{
    /// A loaded PawnIO module (generic wrapper around PawnIOLib.dll).
    public sealed class PawnIoModule : IDisposable
    {
        [DllImport("PawnIOLib.dll")] static extern int pawnio_open(out IntPtr handle);
        [DllImport("PawnIOLib.dll")] static extern int pawnio_load(IntPtr handle, byte[] blob, UIntPtr size);
        [DllImport("PawnIOLib.dll")] static extern int pawnio_execute(IntPtr handle, [MarshalAs(UnmanagedType.LPStr)] string name,
            ulong[] input, UIntPtr inSize, ulong[] output, UIntPtr outSize, out UIntPtr returnSize);
        [DllImport("PawnIOLib.dll")] static extern int pawnio_close(IntPtr handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool SetDllDirectory(string path);

        IntPtr _h;
        public string Error { get; private set; }
        public bool IsOpen { get { return _h != IntPtr.Zero; } }

        public PawnIoModule(byte[] blob)
        {
            try
            {
                SetDllDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PawnIO"));
                IntPtr h;
                int hr = pawnio_open(out h);
                if (hr < 0) { Error = "PawnIO not available (0x" + hr.ToString("X8") + ")"; return; }
                hr = pawnio_load(h, blob, (UIntPtr)blob.Length);
                if (hr < 0) { pawnio_close(h); Error = "module not supported here (0x" + hr.ToString("X8") + ")"; return; }
                _h = h;
            }
            catch (Exception ex) { Error = ex.Message; }
        }

        /// runs a module function; returns its output, or null if it failed (e.g. access denied for that MSR)
        public ulong[] Execute(string name, ulong[] input, int outCount)
        {
            if (!IsOpen) return null;
            var output = new ulong[outCount]; UIntPtr n;
            int hr = pawnio_execute(_h, name, input, (UIntPtr)input.Length, output, (UIntPtr)outCount, out n);
            return hr < 0 ? null : output;
        }

        public void Dispose() { if (_h != IntPtr.Zero) { pawnio_close(_h); _h = IntPtr.Zero; } }
    }

    public struct ThrottleSample
    {
        public bool Thermal;     // held back by temperature (thermal limit or PROCHOT)
        public bool Power;       // held back by a power / current limit (PL1, PL2, EDP...)
        public string Reasons;   // human-readable detail, e.g. "PL1 power limit"
    }

    public sealed class IntelThrottle : IDisposable
    {
        const uint PERF_LIMIT_REASONS = 0x64F, PACKAGE_THERM_STATUS = 0x1B1;
        readonly PawnIoModule _msr;
        bool _useLimitReasons;
        public string Source { get; private set; }

        public IntelThrottle(byte[] intelMsrBlob)
        {
            _msr = new PawnIoModule(intelMsrBlob);
            if (!_msr.IsOpen) { Source = null; return; }
            _useLimitReasons = Read(PERF_LIMIT_REASONS).HasValue;
            if (_useLimitReasons) Source = "CPU limit-reason register (MSR 0x64F)";
            else if (Read(PACKAGE_THERM_STATUS).HasValue) Source = "CPU thermal status register (MSR 0x1B1)";
            else Source = null;
        }

        public bool IsAvailable { get { return Source != null; } }
        public string Error { get { return _msr.Error; } }

        ulong? Read(uint msr)
        {
            ulong[] r = _msr.Execute("ioctl_read_msr", new ulong[] { msr }, 1);
            return r == null ? (ulong?)null : r[0];
        }

        public ThrottleSample? Sample()
        {
            if (!IsAvailable) return null;
            if (_useLimitReasons)
            {
                ulong? v = Read(PERF_LIMIT_REASONS);
                if (!v.HasValue) return null;
                ulong x = v.Value;
                // live status bits (Intel SDM vol. 4, client MSR_CORE_PERF_LIMIT_REASONS)
                bool prochot = (x & (1UL << 0)) != 0, thermal = (x & (1UL << 1)) != 0, ratl = (x & (1UL << 5)) != 0,
                     vrTherm = (x & (1UL << 6)) != 0, edp = (x & (1UL << 8)) != 0, pl1 = (x & (1UL << 10)) != 0, pl2 = (x & (1UL << 11)) != 0;
                var reasons = new System.Collections.Generic.List<string>();
                if (thermal || prochot) reasons.Add(prochot && !thermal ? "PROCHOT" : "thermal limit");
                if (ratl) reasons.Add("running-average thermal limit");
                if (vrTherm) reasons.Add("voltage regulator hot");
                if (pl1) reasons.Add("PL1 power limit");
                if (pl2) reasons.Add("PL2 power limit");
                if (edp) reasons.Add("current limit");
                return new ThrottleSample { Thermal = thermal || prochot || ratl || vrTherm, Power = pl1 || pl2 || edp, Reasons = string.Join(", ", reasons) };
            }
            else
            {
                ulong? v = Read(PACKAGE_THERM_STATUS);
                if (!v.HasValue) return null;
                ulong x = v.Value;
                bool thermal = (x & 1UL) != 0, power = (x & (1UL << 10)) != 0;   // bit 0: thermal status, bit 10: power limitation status
                return new ThrottleSample { Thermal = thermal, Power = power,
                                            Reasons = thermal ? "thermal limit" : power ? "power limit" : "" };
            }
        }

        public void Dispose() { _msr.Dispose(); }
    }
}
