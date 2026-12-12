// Small Windows API helpers.
using System;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;

namespace LaptopWidget
{
    static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct MEMORYSTATUSEX
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX buffer);

        // system-wide CPU time counters (FILETIME as 100 ns ticks); kernel time includes idle time
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetSystemTimes(out long idleTime, out long kernelTime, out long userTime);

        [StructLayout(LayoutKind.Sequential)]
        struct MARGINS { public int L, R, T, B; }
        [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS m);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;   // 2 = round
        public const int DWMWA_SYSTEMBACKDROP_TYPE = 38;        // 2 = Mica

        public static int SetDwm(IntPtr hwnd, int attr, int value) { return DwmSetWindowAttribute(hwnd, attr, ref value, 4); }
        public static int ExtendFrame(IntPtr hwnd) { var m = new MARGINS { L = -1, R = -1, T = -1, B = -1 }; return DwmExtendFrameIntoClientArea(hwnd, ref m); }

        public static bool IsAdmin()
        {
            using (var id = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }

        public static bool ServiceExists(string name)
        {
            try { using (var sc = new ServiceController(name)) { var _ = sc.Status; return true; } }
            catch { return false; }
        }
    }
}
