// Raw CSV log, one row per second, saved next to the program (logs\ in the install folder).
//   logs\last-24h.csv   the most recent 24 hours of recorded data (time the laptop was asleep or off doesn't count,
//                       so a long sleep can't leave it empty). Rebuilt when the widget starts, when the laptop goes to
//                       sleep, when the logs folder is opened from the tray, and when the widget quits; not on a timer,
//                       so the log itself adds only ~16 MB of disk writes a day (one ~200-byte row a second, flushed
//                       every 10 s).
//   logs\parts\*.csv    where the rows are written as they come in: one file per hour of recording. Only the parts
//                       needed for the last 24 recorded hours are kept; older ones are deleted.
// Values are the raw 1-second readings (the widget itself shows 5-second medians).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace LaptopWidget
{
    public sealed class CsvLog : IDisposable
    {
        public const int MaxCores = 16;
        public const int KeepRows = 24 * 3600;      // 24 hours of 1-second rows
        public const int RowsPerPart = 3600;        // one part file per hour of recording
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        public string Folder { get; private set; }
        public string PartsFolder { get { return Path.Combine(Folder, "parts"); } }
        public string Last24hPath { get { return Path.Combine(Folder, "last-24h.csv"); } }
        public string LastError { get; private set; }
        public Func<WeatherInfo> Weather;   // outdoor readings, supplied by the window

        readonly object _lock = new object();
        class Part { public string Path; public int Rows; }
        readonly List<Part> _parts = new List<Part>();   // oldest first; the last one is being written
        StreamWriter _w;
        DateTime _lastFlush = DateTime.MinValue;

        public static readonly string Header = string.Join(",", new[] {
            "timestamp", "cpu_temp_c" }
            .Concat(Enumerable.Range(1, MaxCores).Select(i => "core" + i + "_c"))
            .Concat(new[] {
            "cpu_package_c", "cpu_load_pct", "cpu_clock_mhz", "cpu_package_w", "throttled_thermal", "throttled_power",
            "battery_temp_c", "battery_pct", "power_state", "battery_v", "battery_a", "battery_w",
            "disk_temp_c", "ram_used_gb", "ram_total_gb", "storage_used_gb", "storage_total_gb",
            "top_cpu_app", "top_cpu_pct", "outdoor_temp_c", "outdoor_humidity_pct",
            // added later, always at the end, so older rows just leave them empty
            "top_cpu_services", "disk_read_mbs", "disk_write_mbs",
            "wifi_link_mbps", "wifi_link_rx_mbps", "wifi_link_tx_mbps", "wifi_signal_pct", "wifi_down_mbps", "wifi_up_mbps" }));   // never the Wi-Fi name

        public CsvLog() : this(null) { }

        /// folder: where to keep the log (null = next to the program, or the user's local app data if that isn't writable)
        public CsvLog(string folder)
        {
            if (folder == null)
            {
                string exeDir = Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location);
                folder = Path.Combine(exeDir, "logs");
                try { Directory.CreateDirectory(folder); File.WriteAllText(Path.Combine(folder, ".write-test"), ""); File.Delete(Path.Combine(folder, ".write-test")); }
                catch { folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LaptopWidget", "logs"); }
            }
            Folder = folder;
            Directory.CreateDirectory(Folder);
            bool firstRun = !Directory.Exists(PartsFolder);
            Directory.CreateDirectory(PartsFolder);
            if (firstRun) MigrateOldFiles();
            foreach (string f in Directory.GetFiles(PartsFolder, "*.csv").OrderBy(f => f, StringComparer.Ordinal))
            {
                int rows = CountRows(f);
                if (rows <= 0) { TryDelete(f); continue; }   // empty, unreadable or different columns
                _parts.Add(new Part { Path = f, Rows = rows });
            }
            Prune();
            Rebuild();
        }

        // ---------------- files ----------------

        /// earlier versions kept current.csv + last-24h.csv: both become parts, so no recorded data is lost
        void MigrateOldFiles()
        {
            foreach (string name in new[] { "last-24h.csv", "current.csv" })
            {
                string p = Path.Combine(Folder, name);
                try
                {
                    if (!File.Exists(p)) continue;
                    DateTime? first = FirstTimestamp(p);
                    if (first.HasValue && CountRows(p) > 0) File.Move(p, UniquePartPath(first.Value));
                    else File.Delete(p);
                }
                catch { }
            }
        }

        string UniquePartPath(DateTime start)
        {
            string baseName = Path.Combine(PartsFolder, start.ToString("yyyyMMdd-HHmmss", Inv));
            string p = baseName + ".csv";
            for (int i = 2; File.Exists(p); i++) p = baseName + "-" + i + ".csv";
            return p;
        }

        static DateTime? FirstTimestamp(string path)
        {
            try
            {
                using (var r = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)))
                {
                    r.ReadLine();
                    string first = r.ReadLine();
                    DateTime t;
                    if (first != null && DateTime.TryParseExact(first.Split(',')[0], "yyyy-MM-dd HH:mm:ss", Inv, DateTimeStyles.None, out t)) return t;
                }
            }
            catch { }
            return null;
        }

        /// how many extra empty columns a file with this header needs to match today's columns (-1: not compatible)
        static int PadFor(string header)
        {
            if (header == Header) return 0;
            if (header != null && Header.StartsWith(header + ",", StringComparison.Ordinal))
                return Header.Split(',').Length - header.Split(',').Length;
            return -1;
        }

        static int CountRows(string path)
        {
            try
            {
                using (var r = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)))
                {
                    if (PadFor(r.ReadLine()) < 0) return -1;
                    int n = 0;
                    while (r.ReadLine() != null) n++;
                    return n;
                }
            }
            catch { return -1; }
        }

        static void TryDelete(string p) { try { File.Delete(p); } catch { } }

        /// keep only the newest parts that together hold the last 24 recorded hours
        void Prune()
        {
            int sum = 0, keepFrom = 0;
            for (int i = _parts.Count - 1; i >= 0; i--)
            {
                sum += _parts[i].Rows;
                if (sum >= KeepRows) { keepFrom = i; break; }
            }
            for (int i = 0; i < keepFrom; i++) TryDelete(_parts[i].Path);
            _parts.RemoveRange(0, keepFrom);
        }

        /// last-24h.csv = the newest 24 hours of rows from the parts (written to a temp file, then swapped in)
        void Rebuild()
        {
            try
            {
                if (_w != null) _w.Flush();
                var rows = new List<string>(KeepRows + RowsPerPart);
                foreach (Part part in _parts)
                {
                    using (var r = new StreamReader(new FileStream(part.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)))
                    {
                        int pad = PadFor(r.ReadLine());
                        if (pad < 0) continue;
                        string padding = new string(',', pad);
                        string line;
                        while ((line = r.ReadLine()) != null) if (line.Length > 0) rows.Add(pad > 0 ? line + padding : line);
                    }
                }
                int skip = Math.Max(0, rows.Count - KeepRows);
                string tmp = Last24hPath + ".tmp";
                using (var w = new StreamWriter(tmp, false, Utf8))
                {
                    w.WriteLine(Header);
                    for (int i = skip; i < rows.Count; i++) w.WriteLine(rows[i]);
                }
                if (File.Exists(Last24hPath)) File.Delete(Last24hPath);
                File.Move(tmp, Last24hPath);
                LastError = null;
            }
            catch (Exception ex) { LastError = ex.Message; }   // e.g. open in Excel: tried again next time
        }

        /// bring last-24h.csv up to date now (sleep, opening the folder, quitting)
        public void Refresh() { lock (_lock) Rebuild(); }

        void StartPart(DateTime now)
        {
            if (_w != null) { _w.Dispose(); _w = null; }
            var part = new Part { Path = UniquePartPath(now), Rows = 0 };
            _w = new StreamWriter(new FileStream(part.Path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete), Utf8);
            _w.WriteLine(Header);
            _parts.Add(part);
        }

        // ---------------- rows ----------------

        static string N(double? v, string fmt) { return v.HasValue ? v.Value.ToString(fmt, Inv) : ""; }
        static string B(bool? v) { return v.HasValue ? (v.Value ? "1" : "0") : ""; }
        static string Q(string s) { return s == null ? "" : (s.IndexOfAny(new[] { ',', '"', '\n' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s); }

        public void Write(Snapshot s)
        {
            lock (_lock)
            {
                DateTime now = s.Time;
                try
                {
                    // a new part every hour of recording; then drop parts older than 24 recorded hours
                    if (_w == null || _parts[_parts.Count - 1].Rows >= RowsPerPart)
                    {
                        bool rolled = _w != null;
                        StartPart(now);
                        if (rolled) Prune();
                    }
                }
                catch (Exception ex) { LastError = ex.Message; return; }

                var cells = new List<string>(64);
                cells.Add(now.ToString("yyyy-MM-dd HH:mm:ss", Inv));
                double? cpuMedian = null;
                if (s.RawCores.Length > 0)
                {
                    var o = s.RawCores.OrderBy(x => x).ToArray(); int n = o.Length;
                    cpuMedian = n % 2 == 1 ? o[n / 2] : (o[n / 2 - 1] + o[n / 2]) / 2;
                }
                cells.Add(N(cpuMedian, "0.0"));
                for (int i = 0; i < MaxCores; i++) cells.Add(i < s.RawCores.Length ? s.RawCores[i].ToString("0.0", Inv) : "");
                cells.Add(N(s.RawCpuPackage, "0.0"));
                cells.Add(N(s.CpuLoad, "0.0"));
                cells.Add(N(s.AvgClockMHz, "0"));
                cells.Add(N(s.PackageWatts, "0.00"));
                cells.Add(B(s.RawThermal));
                cells.Add(B(s.RawPower));
                cells.Add(N(s.RawBatTemp, "0.0"));
                cells.Add(s.BatteryOk ? N(s.Percent, "0.0") : "");
                string state = !s.BatteryOk ? "" : s.Charging ? "charging" : s.Discharging ? "discharging" : s.OnAC ? "plugged_in" : "idle";
                cells.Add(state);
                cells.Add(s.BatteryOk ? s.Voltage.ToString("0.000", Inv) : "");
                double amps = s.Charging ? s.ChargeA : s.Discharging ? -s.DischargeA : 0, watts = s.Charging ? s.ChargeW : s.Discharging ? -s.DischargeW : 0;
                cells.Add(s.BatteryOk ? amps.ToString("0.000", Inv) : "");   // + charging, - discharging
                cells.Add(s.BatteryOk ? watts.ToString("0.00", Inv) : "");
                cells.Add(N(s.RawDiskTemp, "0"));
                cells.Add(s.RamTotalGB > 0 ? s.RamUsedGB.ToString("0.00", Inv) : "");
                cells.Add(s.RamTotalGB > 0 ? s.RamTotalGB.ToString("0.00", Inv) : "");
                cells.Add(s.DiskTotalGB > 0 ? s.DiskUsedGB.ToString("0.0", Inv) : "");
                cells.Add(s.DiskTotalGB > 0 ? s.DiskTotalGB.ToString("0.0", Inv) : "");
                AppCpu top = s.TopCpu.Length > 0 ? s.TopCpu[0] : null;
                cells.Add(Q(top != null ? top.Name : null));
                cells.Add(top != null ? top.Percent.ToString("0.0", Inv) : "");
                WeatherInfo w = Weather != null ? Weather() : null;
                bool hasW = w != null && w.Updated != default(DateTime);
                cells.Add(hasW ? w.TempC.ToString("0.0", Inv) : "");
                cells.Add(hasW ? w.Humidity.ToString("0", Inv) : "");
                cells.Add(Q(top != null ? top.Detail : null));   // svchost: the Windows services doing the work
                cells.Add(N(s.DiskReadMBs, "0.00"));
                cells.Add(N(s.DiskWriteMBs, "0.00"));
                WifiInfo wf = s.Wifi != null && s.Wifi.Connected ? s.Wifi : null;
                cells.Add(wf != null ? N(wf.LinkMbps, "0") : "");
                cells.Add(wf != null ? N(wf.LinkRxMbps, "0") : "");
                cells.Add(wf != null ? N(wf.LinkTxMbps, "0") : "");
                cells.Add(wf != null && wf.Signal.HasValue ? wf.Signal.Value.ToString(Inv) : "");
                cells.Add(wf != null ? N(wf.DownMbps, "0.00") : "");
                cells.Add(wf != null ? N(wf.UpMbps, "0.00") : "");
                try
                {
                    _w.WriteLine(string.Join(",", cells));
                    _parts[_parts.Count - 1].Rows++;
                    if ((now - _lastFlush).TotalSeconds >= 10) { _w.Flush(); _lastFlush = now; }
                }
                catch (Exception ex) { LastError = ex.Message; }
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_w != null) { try { _w.Flush(); } catch { } }
                Rebuild();
                if (_w != null) { _w.Dispose(); _w = null; }
            }
        }
    }
}
