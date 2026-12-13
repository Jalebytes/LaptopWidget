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

        /// Windows' DOT11_AUTH_ALGORITHM -> the name people see in router settings
        public static string SecurityName(int auth, bool enabled)
        {
            if (!enabled) return "Open (no password)";
            switch (auth)
            {
                case 1: return "Open"; case 2: return "WEP (outdated)"; case 3: return "WPA-Enterprise"; case 4: return "WPA-Personal (outdated)";
                case 6: return "WPA2-Enterprise"; case 7: return "WPA2-Personal"; case 8: return "WPA3-Enterprise (192-bit)";
                case 9: return "WPA3-Personal"; case 10: return "Enhanced Open"; case 11: return "WPA3-Enterprise";
            }
            return null;
        }

        /// channel centre frequency (kHz) -> band
        public static string Band(long kHz)
        {
            if (kHz >= 2400000 && kHz < 2500000) return "2.4 GHz";
            if (kHz >= 4900000 && kHz < 5925000) return "5 GHz";
            if (kHz >= 5925000 && kHz <= 7125000) return "6 GHz";
            return null;
        }

        /// What a router says about itself in its beacons (information elements Windows already received; nothing is sent).
        public class RouterInfo
        {
            public string Maker, Model, Generation;   // maker / model only if the router includes them (WPS data)
            public int? Streams, MaxWidthMHz, WidthMHz;   // antenna streams, widest channel it supports, width in use
        }

        public static RouterInfo ParseBeacon(byte[] ie)
        {
            var r = new RouterInfo();
            if (ie == null) return r;
            bool ht = false, vht = false, he = false, eht = false;
            var wps = new System.Collections.Generic.List<byte>();
            int i = 0;
            while (i + 2 <= ie.Length)
            {
                int id = ie[i], len = ie[i + 1], d = i + 2;
                if (d + len > ie.Length) break;
                if (id == 45 && len >= 7)        // HT capabilities: 40 MHz support, streams from the MCS set (one byte per stream)
                {
                    ht = true;
                    if ((ie[d] & 0x02) != 0) r.MaxWidthMHz = Math.Max(r.MaxWidthMHz ?? 0, 40); else r.MaxWidthMHz = Math.Max(r.MaxWidthMHz ?? 0, 20);
                    int s = 0; for (int k = 0; k < 4; k++) if (ie[d + 3 + k] != 0) s++;
                    if (s > 0) r.Streams = Math.Max(r.Streams ?? 0, s);
                }
                else if (id == 61 && len >= 2)   // HT operation: is 40 MHz in use?
                {
                    if ((ie[d + 1] & 0x04) != 0) r.WidthMHz = Math.Max(r.WidthMHz ?? 20, 40); else r.WidthMHz = r.WidthMHz ?? 20;
                }
                else if (id == 191 && len >= 12) // VHT capabilities: 80 / 160 MHz support, streams from the Rx MCS map
                {
                    vht = true;
                    int set = (ie[d] >> 2) & 0x03;
                    r.MaxWidthMHz = Math.Max(r.MaxWidthMHz ?? 0, set == 0 ? 80 : 160);
                    int map = ie[d + 4] | (ie[d + 5] << 8), s = 0;
                    for (int k = 0; k < 8; k++) if (((map >> (2 * k)) & 3) != 3) s++;
                    if (s > 0) r.Streams = Math.Max(r.Streams ?? 0, s);
                }
                else if (id == 192 && len >= 3)  // VHT operation: width in use
                {
                    int w = ie[d];
                    if (w == 1) r.WidthMHz = Math.Max(r.WidthMHz ?? 0, ie[d + 2] != 0 ? 160 : 80);
                    else if (w >= 2) r.WidthMHz = Math.Max(r.WidthMHz ?? 0, 160);
                }
                else if (id == 255 && len >= 1)  // extensions: HE (Wi-Fi 6) and EHT (Wi-Fi 7) capabilities
                {
                    int ext = ie[d];
                    if (ext == 35) he = true;
                    if (ext == 108) eht = true;
                }
                else if (id == 221 && len >= 4 && ie[d] == 0x00 && ie[d + 1] == 0x50 && ie[d + 2] == 0xF2 && ie[d + 3] == 0x04)
                    for (int k = d + 4; k < d + len; k++) wps.Add(ie[k]);   // WPS data (may span several elements)
                i = d + len;
            }
            r.Generation = eht ? "Wi-Fi 7" : he ? "Wi-Fi 6" : vht ? "Wi-Fi 5" : ht ? "Wi-Fi 4" : null;
            // WPS attributes: 2-byte type, 2-byte length (big-endian)
            string manufacturer = null, modelName = null, modelNumber = null, deviceName = null;
            for (int k = 0; k + 4 <= wps.Count; )
            {
                int type = (wps[k] << 8) | wps[k + 1], len = (wps[k + 2] << 8) | wps[k + 3];
                if (k + 4 + len > wps.Count) break;
                string v = Printable(wps.GetRange(k + 4, len).ToArray());
                if (type == 0x1021) manufacturer = v; else if (type == 0x1023) modelName = v;
                else if (type == 0x1024) modelNumber = v; else if (type == 0x1011) deviceName = v;
                k += 4 + len;
            }
            r.Maker = manufacturer;
            string model = modelName;
            if (model != null && modelNumber != null && model.IndexOf(modelNumber, StringComparison.OrdinalIgnoreCase) < 0) model += " " + modelNumber;
            r.Model = model ?? deviceName;
            return r;
        }

        /// only readable text from a router's broadcast (it is shown on screen); at most 40 characters
        static string Printable(byte[] b)
        {
            var sb = new System.Text.StringBuilder();
            foreach (byte c in b) { if (c >= 32 && c < 127) sb.Append((char)c); if (sb.Length >= 40) break; }
            string s = sb.ToString().Trim();
            return s.Length == 0 || s == "0" || s.Equals("N/A", StringComparison.OrdinalIgnoreCase) ? null : s;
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
