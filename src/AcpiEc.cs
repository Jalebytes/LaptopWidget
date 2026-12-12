// READ-ONLY access to the ACPI Embedded Controller through the signed PawnIO driver
// and its signed LpcACPIEC module (that module only allows ports 0x62/0x66).
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace LaptopWidget
{
    public sealed class AcpiEc : IDisposable
    {
        [DllImport("PawnIOLib.dll")] static extern int pawnio_open(out IntPtr handle);
        [DllImport("PawnIOLib.dll")] static extern int pawnio_load(IntPtr handle, byte[] blob, UIntPtr size);
        [DllImport("PawnIOLib.dll")] static extern int pawnio_execute(IntPtr handle, [MarshalAs(UnmanagedType.LPStr)] string name,
            ulong[] input, UIntPtr inSize, ulong[] output, UIntPtr outSize, out UIntPtr returnSize);
        [DllImport("PawnIOLib.dll")] static extern int pawnio_close(IntPtr handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool SetDllDirectory(string path);

        const ushort EC_SC = 0x66, EC_DATA = 0x62;
        const byte RD_EC = 0x80;
        IntPtr _h = IntPtr.Zero;
        readonly Mutex _mutex;
        public string Error { get; private set; }
        public bool IsOpen { get { return _h != IntPtr.Zero; } }

        public AcpiEc(byte[] moduleBlob)
        {
            _mutex = new Mutex(false, @"Global\Access_EC");   // shared with other EC tools
            try
            {
                string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                SetDllDirectory(Path.Combine(pf, "PawnIO"));
                IntPtr h;
                int hr = pawnio_open(out h);
                if (hr < 0) { Error = "PawnIO not available (0x" + hr.ToString("X8") + "). Is PawnIO installed and are we admin?"; return; }
                hr = pawnio_load(h, moduleBlob, (UIntPtr)moduleBlob.Length);
                if (hr < 0) { pawnio_close(h); Error = "PawnIO module load failed (0x" + hr.ToString("X8") + ")"; return; }
                _h = h;
            }
            catch (Exception ex) { Error = ex.Message; }
        }

        byte In(ushort port)
        {
            ulong[] o = new ulong[1]; UIntPtr n;
            int hr = pawnio_execute(_h, "ioctl_pio_read", new ulong[] { port }, (UIntPtr)1, o, (UIntPtr)1, out n);
            if (hr < 0) throw new IOException("pio_read 0x" + hr.ToString("X8"));
            return (byte)o[0];
        }
        void Out(ushort port, byte value)
        {
            UIntPtr n;
            int hr = pawnio_execute(_h, "ioctl_pio_write", new ulong[] { port, value }, (UIntPtr)2, new ulong[0], UIntPtr.Zero, out n);
            if (hr < 0) throw new IOException("pio_write 0x" + hr.ToString("X8"));
        }
        bool WaitStatus(int bit, bool set)
        {
            for (int i = 0; i < 4000; i++)
            {
                if (((In(EC_SC) & (1 << bit)) != 0) == set) return true;
                if (i > 200) Thread.SpinWait(50);
            }
            return false;
        }

        // Standard ACPI EC "read" transaction. Returns -1 on timeout/busy.
        int ReadByteUnlocked(byte addr)
        {
            if (!WaitStatus(1, false)) return -1;   // IBF clear
            Out(EC_SC, RD_EC);
            if (!WaitStatus(1, false)) return -1;
            Out(EC_DATA, addr);
            if (!WaitStatus(0, true)) return -1;    // OBF set
            return In(EC_DATA);
        }

        /// Read a little-endian 16-bit EC register. Reads twice and only accepts a stable value,
        /// because Windows' own ACPI driver uses the same EC channel at the same time.
        public int ReadWord(byte addr)
        {
            if (!IsOpen) return -1;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (!_mutex.WaitOne(200)) continue;
                try
                {
                    int lo1 = ReadByteUnlocked(addr), hi1 = ReadByteUnlocked((byte)(addr + 1));
                    int lo2 = ReadByteUnlocked(addr), hi2 = ReadByteUnlocked((byte)(addr + 1));
                    if (lo1 >= 0 && hi1 >= 0 && lo1 == lo2 && hi1 == hi2) return lo1 | (hi1 << 8);
                }
                catch (Exception ex) { Error = ex.Message; }
                finally { _mutex.ReleaseMutex(); }
                Thread.Sleep(15);
            }
            return -1;
        }

        public int ReadByte(byte addr)
        {
            if (!IsOpen) return -1;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (!_mutex.WaitOne(200)) continue;
                try
                {
                    int a = ReadByteUnlocked(addr), b = ReadByteUnlocked(addr);
                    if (a >= 0 && a == b) return a;
                }
                catch (Exception ex) { Error = ex.Message; }
                finally { _mutex.ReleaseMutex(); }
                Thread.Sleep(15);
            }
            return -1;
        }

        public void Dispose()
        {
            if (_h != IntPtr.Zero) { pawnio_close(_h); _h = IntPtr.Zero; }
            _mutex.Dispose();
        }
    }

}

