// --log-selftest <dir>: checks the rolling 24-hour log with made-up readings (no hardware, no window).
//   1. old-style files (current.csv with the previous columns, last-24h.csv) are carried over
//   2. 25 hours of rows with a 26-hour sleep in the middle: last-24h.csv must hold exactly the newest 24 h of rows
//   3. restarting continues the log
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace LaptopWidget
{
    static class LogSelfTest
    {
        public static int Run(string dir)
        {
            var report = new StringBuilder();
            bool ok = true;
            Action<bool, string> check = (cond, what) => { report.AppendLine((cond ? "PASS  " : "FAIL  ") + what); if (!cond) ok = false; };
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                Directory.CreateDirectory(dir);
                var inv = CultureInfo.InvariantCulture;

                // 1. files from the previous version: 31 rows in last-24h.csv, 100 rows in current.csv (old columns)
                string oldHeader = CsvLog.Header.Substring(0, CsvLog.Header.IndexOf(",top_cpu_services"));   // the columns before the later additions
                DateTime t0 = new DateTime(2026, 12, 10, 12, 0, 0);
                File.WriteAllLines(Path.Combine(dir, "last-24h.csv"), new[] { oldHeader }.Concat(Enumerable.Range(0, 31).Select(i => OldRow(t0.AddSeconds(i), oldHeader))));
                File.WriteAllLines(Path.Combine(dir, "current.csv"), new[] { oldHeader }.Concat(Enumerable.Range(0, 100).Select(i => OldRow(t0.AddHours(1).AddSeconds(i), oldHeader))));

                var log = new CsvLog(dir);
                check(!File.Exists(Path.Combine(dir, "current.csv")), "old current.csv moved into parts");
                string[] l24 = File.ReadAllLines(log.Last24hPath);
                check(l24.Length == 1 + 131, "carried-over data in last-24h.csv: " + (l24.Length - 1) + " rows (expect 131)");
                check(l24[0] == CsvLog.Header, "last-24h.csv has today's columns");
                check(l24[1].Split(',').Length == CsvLog.Header.Split(',').Length, "old rows padded to the new column count");

                // 2. 10 hours of recording, a 26-hour sleep, then 15 more hours
                DateTime t = t0.AddDays(1);
                int written = 0;
                for (int i = 0; i < 10 * 3600; i++) { log.Write(Snap(t)); t = t.AddSeconds(1); written++; }
                t = t.AddHours(26);
                DateTime afterSleep = t;
                for (int i = 0; i < 15 * 3600; i++) { log.Write(Snap(t)); t = t.AddSeconds(1); written++; }
                DateTime lastWritten = t.AddSeconds(-1);
                log.Refresh();
                l24 = File.ReadAllLines(log.Last24hPath);
                int rows = l24.Length - 1;
                check(rows == CsvLog.KeepRows, "last-24h.csv rows after 25 h recorded with a 26 h sleep: " + rows + " (expect " + CsvLog.KeepRows + ")");
                DateTime first = DateTime.ParseExact(l24[1].Substring(0, 19), "yyyy-MM-dd HH:mm:ss", inv);
                DateTime last = DateTime.ParseExact(l24[rows].Substring(0, 19), "yyyy-MM-dd HH:mm:ss", inv);
                check(last == lastWritten, "newest row is the last one written (" + last.ToString("yyyy-MM-dd HH:mm:ss", inv) + ")");
                check(first < afterSleep && first == lastWritten.AddSeconds(-(CsvLog.KeepRows - 1)).AddHours(-26),
                      "oldest row is from before the sleep (" + first.ToString("yyyy-MM-dd HH:mm:ss", inv) + "): sleep didn't wipe the day");
                int partCount = Directory.GetFiles(log.PartsFolder, "*.csv").Length;
                check(partCount <= 26, "old parts pruned: " + partCount + " part files kept");
                long mb = Directory.GetFiles(log.PartsFolder).Sum(f => new FileInfo(f).Length) / (1024 * 1024);
                check(mb < 40, "parts on disk: " + mb + " MB");
                bool ordered = true;
                for (int i = 2; i <= rows; i += 997) if (string.CompareOrdinal(l24[i].Substring(0, 19), l24[i - 1].Substring(0, 19)) < 0) ordered = false;
                check(ordered, "rows in time order");
                check(l24[rows].Contains(",\"Windows Update 18.2%, Delivery Optimization 6.1%\",12.50,3.25,"), "svchost services and disk speed columns written");
                check(l24[rows].EndsWith(",146,173,130,78,9.14,0.21"), "Wi-Fi columns written (link, receive/send link, signal, live down/up)");
                check(!l24[rows].Contains("HomeNet"), "the Wi-Fi name is never logged");
                log.Dispose();

                // 3. restart: continues, still 24 h
                var log2 = new CsvLog(dir);
                for (int i = 0; i < 50; i++) { log2.Write(Snap(t)); t = t.AddSeconds(1); }
                log2.Dispose();
                l24 = File.ReadAllLines(log2.Last24hPath);
                check(l24.Length - 1 == CsvLog.KeepRows && l24[l24.Length - 1].StartsWith(t.AddSeconds(-1).ToString("yyyy-MM-dd HH:mm:ss", inv)),
                      "after a restart: still " + (l24.Length - 1) + " rows, ending with the newest");
                check(log2.LastError == null, "no write errors" + (log2.LastError != null ? ": " + log2.LastError : ""));
            }
            catch (Exception ex) { report.AppendLine("FAIL  exception: " + ex); ok = false; }
            report.AppendLine(ok ? "ALL PASSED" : "SOME FAILED");
            File.WriteAllText(Path.Combine(dir, "log-selftest.txt"), report.ToString());
            return ok ? 0 : 1;
        }

        static string OldRow(DateTime t, string header)
        {
            int cols = header.Split(',').Length;
            return t.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + new string(',', cols - 1);
        }

        static Snapshot Snap(DateTime t)
        {
            return new Snapshot
            {
                Time = t, DiskReadMBs = 12.5, DiskWriteMBs = 3.25,
                Wifi = new WifiInfo { HasAdapter = true, Connected = true, Name = "HomeNet", LinkMbps = 146, LinkRxMbps = 173, LinkTxMbps = 130, Signal = 78, DownMbps = 9.14, UpMbps = 0.21 },
                RawCores = new[] { 50.0, 52.0, 51.0, 53.0 }, CpuLoad = 40, BatteryOk = true, Percent = 80, Voltage = 7.6,
                Charging = true, ChargeA = 1.9, ChargeW = 14.8, RamTotalGB = 12, RamUsedGB = 9, DiskTotalGB = 475, DiskUsedGB = 240,
                TopCpu = new[] { new AppCpu { Name = "svchost", Count = 90, Percent = 24.3, Detail = "Windows Update 18.2%, Delivery Optimization 6.1%" } }
            };
        }
    }
}
