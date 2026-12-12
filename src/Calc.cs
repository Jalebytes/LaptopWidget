// Small calculations shared by the widget and its unit tests (no UI, no hardware).
using System;
using System.Globalization;
using System.Linq;

namespace LaptopWidget
{
    public static class Calc
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// bytes per second (Windows' performance counters) -> MB/s (1 MB = 1,048,576 bytes); never negative
        public static double BytesToMBs(double bytesPerSecond)
        {
            return double.IsNaN(bytesPerSecond) || bytesPerSecond <= 0 ? 0 : bytesPerSecond / 1048576.0;
        }

        /// disk speed text: "0" when idle, one decimal below 10 MB/s, whole numbers above
        public static string MBs(double v)
        {
            if (double.IsNaN(v) || v <= 0) return "0";
            return v < 10 ? v.ToString("0.0", Inv) : v.ToString("0", Inv);
        }

        /// top of the disk-speed chart scale: the smallest tidy value at or above the peak (at least 5 MB/s)
        public static double NiceMax(double peak)
        {
            foreach (double n in new double[] { 5, 10, 20, 50, 100, 200, 500, 1000, 2000, 5000, 10000 }) if (peak <= n) return n;
            return 10000;
        }

        /// the PhysicalDisk counter instance for the disk that holds Windows (e.g. "0 C:"); all disks ("_Total")
        /// when it can't be told apart; null when Windows has no disk counters at all
        public static string PickDiskInstance(string[] instances, string driveLetter)
        {
            if (instances == null || instances.Length == 0) return null;
            string hit = instances.FirstOrDefault(n => n != "_Total" && n.Split(' ').Any(part => part.Equals(driveLetter, StringComparison.OrdinalIgnoreCase)));
            return hit ?? (instances.Contains("_Total") ? "_Total" : null);
        }

        /// how many columns (vertical layout) or cards per row (horizontal) a flow of this width holds
        public static int Columns(double flowWidth, double itemWidth)
        {
            if (itemWidth <= 0 || double.IsNaN(flowWidth)) return 1;
            return Math.Max(1, (int)Math.Round((flowWidth + 8) / itemWidth));
        }

        /// cards this wide show their details automatically
        public static bool ShouldUnfold(double cardWidth) { return cardWidth >= Settings.UnfoldWidth; }
    }
}
