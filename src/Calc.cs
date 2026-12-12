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

        /// bytes moved in an interval -> megabits per second (network speeds are quoted in bits: 1 Mbps = 1,000,000 bit/s).
        /// Negative (a counter reset) or a zero-length interval reads as no data.
        public static double? BytesToMbps(long bytes, double seconds)
        {
            if (seconds <= 0 || double.IsNaN(seconds) || bytes < 0) return null;
            return bytes * 8 / seconds / 1e6;
        }

        /// network speed text: "0" idle, one decimal below 10 Mbps, whole numbers above
        public static string Mbps(double v)
        {
            if (double.IsNaN(v) || v <= 0) return "0";
            return v < 10 ? v.ToString("0.0", Inv) : v.ToString("0", Inv);
        }

        /// Windows' DOT11_PHY_TYPE -> the Wi-Fi generation people know ("Wi-Fi 6"), or null when it isn't one of them
        public static string WifiGeneration(int phyType)
        {
            switch (phyType)
            {
                case 7: return "Wi-Fi 4";   // 802.11n (HT)
                case 8: return "Wi-Fi 5";   // 802.11ac (VHT)
                case 10: return "Wi-Fi 6";  // 802.11ax (HE)
                case 11: return "Wi-Fi 7";  // 802.11be (EHT)
                case 4: return "802.11a"; case 5: return "802.11b"; case 6: return "802.11g";
            }
            return null;
        }

        /// signal quality 0-100 % -> 0-4 bars
        public static int SignalBars(int quality)
        {
            if (quality <= 0) return 0;
            if (quality >= 80) return 4;
            if (quality >= 55) return 3;
            if (quality >= 30) return 2;
            return 1;
        }

        /// cards this wide show their details automatically
        public static bool ShouldUnfold(double cardWidth) { return cardWidth >= Settings.UnfoldWidth; }
    }
}
