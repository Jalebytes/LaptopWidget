// Background sampler: reads all sensors once per second on its own thread.
// CPU temperatures come from LibreHardwareMonitor (on the signed PawnIO driver),
// the battery temperature from the embedded controller (read-only, via PawnIO's LpcACPIEC module),
// everything else from standard Windows APIs.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;
using LibreHardwareMonitor.Hardware;

namespace LaptopWidget
{
    public class HistPoint
    {
        public DateTime T;
        public double? Cpu;
        public double? Bat;
        public double? Disk;        // median disk (SSD) temperature in the step
        public double? DiskRead;    // system disk read speed, MB/s (average over the step)
        public double? DiskWrite;   // system disk write speed, MB/s (average over the step)
        public string Throttle;     // "thermal" / "power" if the CPU was throttled during the step, else null
        public double? Load;        // median total CPU load (%) in the step
        public string TopApp;       // the app using the most CPU at the end of the step
        public double TopAppPct;
    }

    public class AppMem
    {
        public string Name;
        public int Count;
        public long Bytes;
    }

    public class AppCpu
    {
        public string Name;
        public int Count;
        public double Percent;      // share of the whole CPU (all cores), like Task Manager
        public double AvgPercent;   // average over the last 2 minutes
        public TimeSpan HighFor;    // how long it has stayed high (flagged when it's long enough)
        public bool Flagged;        // consistently high CPU
        public string Detail;       // svchost: the Windows services doing the work, e.g. "Windows Update 18.2%, Delivery Optimization 6.1%"
        public string MainDetail;   // svchost: just the busiest service's name
    }

    /// One immutable reading of everything the widget shows.
    public class Snapshot
    {
        public bool IsAdmin, PawnIoInstalled, HasEc;
        public string LibErr, EcErr;

        public double? CpuTemp;       // median of all cores in the latest 5 s step
        public double? CpuPackage;
        public int CoreCount;
        public double? BatTemp;       // median battery temperature in the latest 5 s step
        public string BatSource;      // where the battery temperature comes from (or why there is none)
        public KeyValuePair<int, double>[] Cores = new KeyValuePair<int, double>[0];   // core number -> median temp of the step
        public HistPoint[] History = new HistPoint[0];

        public bool BatteryOk;
        public string BatteryErr;
        public double Voltage, ChargeW, DischargeW, ChargeA, DischargeA;
        public bool Charging, Discharging, OnAC;
        public double? Percent;
        public BatteryStatic BatteryInfo;   // design vs full-charge capacity (health), cycles, chemistry

        // system disk (from the drive's own sensor, via Windows' storage service; needs admin)
        public double? DiskTemp;            // median in the latest 5 s step
        public double? DiskTempLimit;       // the drive's own warning temperature
        public double? DiskWear;            // % of rated write endurance used
        public string DiskModel;
        public double? DiskReadMBs, DiskWriteMBs;   // system disk read / write speed this second (MB/s)
        public double? DiskReadAvg, DiskWriteAvg;   // average over the latest 5 s step
        public string DiskIoName;                   // which disk the speeds are for, e.g. "0 C:"
        public WifiInfo Wifi;                       // Wi-Fi name, link speed, live download / upload (null: not read yet)

        // raw values of this 1-second sample (for the CSV log; the shown values are 5 s medians)
        public DateTime Time;
        public double[] RawCores = new double[0];
        public double? RawCpuPackage, RawBatTemp, RawDiskTemp;
        public bool? RawThermal, RawPower;   // throttled this second (by temperature / by a power limit)

        public double? CpuLoad;       // total CPU load %, all processes (from Windows' system CPU counters)
        public AppCpu[] TopCpu = new AppCpu[0];
        public AppCpu[] FlaggedApps = new AppCpu[0];   // apps with consistently high CPU (may be outside the top 5)

        // throttling over the last 30 seconds
        public string ThrottleSource;        // how it's detected, or null if it can't be
        public double ThrottleThermalPct;    // % of the last 30 s held back by temperature
        public double ThrottlePowerPct;      // % of the last 30 s held back by a power / current limit
        public string ThrottleReasons;       // most recent reasons, e.g. "PL1 power limit"
        public double? AvgClockMHz;          // average core clock
        public double? PackageWatts;         // CPU package power

        public double RamTotalGB, RamUsedGB;
        public AppMem[] TopApps = new AppMem[0];
        public string DiskName;
        public double DiskTotalGB, DiskUsedGB;
    }

    public sealed class Sampler : IDisposable
    {
        public const int StepSec = 5;        // every 5 s: median -> main reading AND a new plot point
        public const int PlotPoints = 60;    // 60 x 5 s = 5 minutes

        readonly bool _demo;
        readonly object _lock = new object();
        Snapshot _latest;
        Thread _thread;
        volatile bool _run = true;

        Computer _lhm;
        AcpiEc _ec;
        IntelThrottle _thr;
        readonly Queue<ThrottleSample> _thrWindow = new Queue<ThrottleSample>();   // last 30 s
        bool _stepThermal, _stepPower;
        string _lastReasons;
        double? _clock, _pkgW, _minTjDistance;
        IBatteryTemp _bat;
        string _batSource = "detecting...";
        public string BatteryProbeLog = "";
        readonly SortedDictionary<int, List<double>> _coreBuckets = new SortedDictionary<int, List<double>>();
        KeyValuePair<int, double>[] _lastCores = new KeyValuePair<int, double>[0];
        string _libErr, _ecErr;
        readonly bool _isAdmin;

        readonly List<double> _bucket = new List<double>();
        readonly List<double> _pkgBucket = new List<double>();
        readonly List<double> _batBucket = new List<double>();
        readonly List<HistPoint> _history = new List<HistPoint>();
        DateTime _bucketStart = DateTime.Now;
        double? _lastMed, _lastPkg, _lastBat;
        readonly Random _rng = new Random();
        double _demoCpu = 55, _demoBat = 31;

        public Sampler(bool demo)
        {
            _demo = demo;
            _isAdmin = Native.IsAdmin();
        }

        public Snapshot Latest { get { lock (_lock) return _latest; } }

        public void Start()
        {
            _thread = new Thread(Loop) { IsBackground = true, Name = "sampler" };
            _thread.Start();
        }

        void OpenHardware()
        {
            if (_demo) return;
            try
            {
                _lhm = new Computer { IsCpuEnabled = true };
                _lhm.Open();
            }
            catch (Exception ex) { _lhm = null; _libErr = ex.Message; }

            // embedded controller (read-only) through PawnIO's signed LpcACPIEC module
            try
            {
                using (var rs = typeof(Computer).Assembly.GetManifestResourceStream("LibreHardwareMonitor.Resources.PawnIo.LpcACPIEC.bin"))
                using (var ms = new MemoryStream())
                {
                    rs.CopyTo(ms);
                    _ec = new AcpiEc(ms.ToArray());
                }
                if (!_ec.IsOpen) { _ecErr = _ec.Error; _ec.Dispose(); _ec = null; }
            }
            catch (Exception ex) { _ec = null; _ecErr = ex.Message; }

            // throttling flags: the signed IntelMSR module (Intel CPUs only; read-only)
            try
            {
                using (var rs = typeof(Computer).Assembly.GetManifestResourceStream("LibreHardwareMonitor.Resources.PawnIo.IntelMSR.bin"))
                using (var ms = new MemoryStream())
                {
                    rs.CopyTo(ms);
                    _thr = new IntelThrottle(ms.ToArray());
                }
                if (!_thr.IsAvailable) { _thr.Dispose(); _thr = null; }
            }
            catch { _thr = null; }

            // battery temperature: auto-detect the source on this laptop
            var log = new System.Text.StringBuilder();
            try { _bat = BatteryProbe.Detect(_ec, log); } catch (Exception ex) { log.AppendLine("detection failed: " + ex.Message); }
            BatteryProbeLog = log.ToString();
            _batSource = _bat != null ? _bat.Description
                       : _ec == null ? "not available without admin + PawnIO" : "no battery temperature sensor found on this laptop";
        }

        void Loop()
        {
            OpenHardware();
            bool pawnIo = Native.ServiceExists("PawnIO");
            while (_run)
            {
                DateTime now = DateTime.Now;
                var s = new Snapshot { IsAdmin = _isAdmin, PawnIoInstalled = pawnIo, LibErr = _libErr, EcErr = _ecErr, HasEc = _ec != null || _demo };

                ReadMemoryAndProcesses(s);   // first, so the step's plot point can record the CPU load and top app
                ReadDiskIo(s);               // also before the step closes (in ReadTemperatures)
                ReadWifi(s, now);
                ReadTemperatures(now, s);
                ReadBattery(s);
                // capacity / health changes slowly: refresh once a minute
                if (_staticTick++ % 60 == 0) { try { _batStatic = IoctlBatteryTemp.QueryStatic(); } catch { } }
                s.BatteryInfo = _batStatic;
                ReadDisk(s);
                ReadDiskSensor(s, now);
                s.Time = now;
                var log = _log; if (log != null) { try { log.Write(s); } catch { } }

                lock (_lock) _latest = s;

                // sample once per second: sleep only for what's left of this second
                int left = 1000 - (int)(DateTime.Now - now).TotalMilliseconds;
                if (left > 0) Thread.Sleep(left);
            }
            if (_ec != null) { try { _ec.Dispose(); } catch { } }
            if (_thr != null) { try { _thr.Dispose(); } catch { } }
            if (_lhm != null) { try { _lhm.Close(); } catch { } }
        }

        static double Median(IEnumerable<double> values)
        {
            var s = values.OrderBy(v => v).ToArray();
            int n = s.Length;
            if (n % 2 == 1) return s[n / 2];
            return (s[n / 2 - 1] + s[n / 2]) / 2;
        }

        void ReadTemperatures(DateTime now, Snapshot s)
        {
            int cores = 0;
            var rawCores = new List<double>(); double? rawPkg = null, rawBat = null;
            if (_demo)
            {
                _demoCpu = Math.Max(40, Math.Min(95, _demoCpu + (_rng.NextDouble() - 0.48) * 4));
                for (int i = 1; i <= 4; i++) { double v = _demoCpu + (_rng.NextDouble() - 0.5) * 6; _bucket.Add(v); AddCore(i, v); rawCores.Add(v); }
                _pkgBucket.Add(_demoCpu + 2); rawPkg = _demoCpu + 2; cores = 4;
                _demoBat = Math.Max(25, Math.Min(48, _demoBat + (_rng.NextDouble() - 0.45) * 0.3));
                _batBucket.Add(_demoBat); rawBat = _demoBat;
            }
            else
            {
                if (_lhm != null)
                {
                    try
                    {
                        var clocks = new List<double>();
                        double? pkgW = null, minDist = null;
                        foreach (IHardware h in _lhm.Hardware)
                        {
                            if (h.HardwareType != HardwareType.Cpu) continue;
                            h.Update();
                            foreach (ISensor sensor in h.Sensors)
                            {
                                if (!sensor.Value.HasValue) continue;
                                float val = sensor.Value.Value;
                                bool isCore = System.Text.RegularExpressions.Regex.IsMatch(sensor.Name, @"^CPU Core #\d+$");
                                if (sensor.SensorType == SensorType.Clock && isCore && val > 0) clocks.Add(val);
                                else if (sensor.SensorType == SensorType.Power && sensor.Name == "CPU Package") pkgW = val;
                                else if (sensor.SensorType == SensorType.Temperature)
                                {
                                    // "CPU Core #1".."#n" only; skip "Core Max", "Core Average"
                                    var m = System.Text.RegularExpressions.Regex.Match(sensor.Name, @"^CPU Core #(\d+)$");
                                    if (m.Success) { _bucket.Add(val); AddCore(int.Parse(m.Groups[1].Value), val); rawCores.Add(val); cores++; }
                                    else if (sensor.Name == "CPU Package") { _pkgBucket.Add(val); rawPkg = val; }
                                    else if (sensor.Name.EndsWith("Distance to TjMax")) minDist = minDist.HasValue ? Math.Min(minDist.Value, val) : val;
                                }
                            }
                        }
                        _clock = clocks.Count > 0 ? clocks.Average() : (double?)null;
                        _pkgW = pkgW; _minTjDistance = minDist;
                    }
                    catch { }
                }
                if (_bat != null)
                {
                    try { double? bt = _bat.Read(); if (bt.HasValue) { _batBucket.Add(bt.Value); rawBat = bt.Value; } } catch { }
                }
            }
            s.CoreCount = cores;
            s.RawCores = rawCores.ToArray(); s.RawCpuPackage = rawPkg; s.RawBatTemp = rawBat;
            SampleThrottle(s);

            // every 5 s the medians become BOTH the shown readings and the newest plot point
            if ((now - _bucketStart).TotalSeconds >= StepSec)
            {
                DateTime stepEnd = _bucketStart.AddSeconds(StepSec);   // fixed 5 s clock, no drift
                if (_bucket.Count > 0 || _batBucket.Count > 0)
                {
                    if (_bucket.Count > 0) _lastMed = Median(_bucket);
                    if (_coreBuckets.Count > 0)
                        _lastCores = _coreBuckets.Where(kv => kv.Value.Count > 0).Select(kv => new KeyValuePair<int, double>(kv.Key, Median(kv.Value))).ToArray();
                    _lastPkg = _pkgBucket.Count > 0 ? Median(_pkgBucket) : (double?)null;
                    if (_batBucket.Count > 0) _lastBat = Median(_batBucket);
                    var top = _topCpu.Length > 0 ? _topCpu[0] : null;
                    if (_diskBucket.Count > 0) _lastDisk = Median(_diskBucket);
                    _history.Add(new HistPoint
                    {
                        T = stepEnd,
                        Cpu = _bucket.Count > 0 ? _lastMed : null,
                        Bat = _batBucket.Count > 0 ? _lastBat : null,
                        Disk = _diskBucket.Count > 0 ? _lastDisk : null,
                        DiskRead = _readBucket.Count > 0 ? _readBucket.Average() : (double?)null,
                        DiskWrite = _writeBucket.Count > 0 ? _writeBucket.Average() : (double?)null,
                        Load = _loadBucket.Count > 0 ? Median(_loadBucket) : (double?)null,
                        Throttle = _stepThermal ? "thermal" : _stepPower ? "power" : null,
                        TopApp = top != null ? top.Name : null,
                        TopAppPct = top != null ? top.Percent : 0
                    });
                    while (_history.Count > PlotPoints) _history.RemoveAt(0);
                }
                if (_readBucket.Count > 0) { _lastRead = _readBucket.Average(); _lastWrite = _writeBucket.Average(); }
                _bucket.Clear(); _pkgBucket.Clear(); _batBucket.Clear(); _loadBucket.Clear(); _diskBucket.Clear();
                _readBucket.Clear(); _writeBucket.Clear();
                _stepThermal = false; _stepPower = false;
                foreach (var l in _coreBuckets.Values) l.Clear();
                _bucketStart = (now - stepEnd).TotalSeconds >= StepSec ? now : stepEnd;   // resync after a long stall
            }
            // before the first step completes, show the running median so the widget isn't blank
            s.CpuTemp = _lastMed ?? (_bucket.Count > 0 ? Median(_bucket) : (double?)null);
            s.CpuPackage = _lastPkg;
            s.BatTemp = _lastBat ?? (_batBucket.Count > 0 ? Median(_batBucket) : (double?)null);
            s.History = _history.ToArray();
            s.Cores = _lastCores.Length > 0 ? _lastCores
                    : _coreBuckets.Where(kv => kv.Value.Count > 0).Select(kv => new KeyValuePair<int, double>(kv.Key, Median(kv.Value))).ToArray();
            s.BatSource = _demo ? "demo" : _batSource;
        }

        /// one throttling sample per second; the card shows the share of the last 30 s
        void SampleThrottle(Snapshot s)
        {
            ThrottleSample? t = null;
            if (_thr != null)
            {
                try { t = _thr.Sample(); } catch { }
                s.ThrottleSource = _thr.Source;
            }
            else if (_minTjDistance.HasValue)
            {
                // fallback without the CPU's own flags: a core within 3 C of its maximum is being held back by temperature
                t = new ThrottleSample { Thermal = _minTjDistance.Value <= 3, Reasons = _minTjDistance.Value <= 3 ? "at maximum temperature" : "" };
                s.ThrottleSource = "core temperature vs. TjMax (estimate)";
            }
            if (t.HasValue)
            {
                s.RawThermal = t.Value.Thermal; s.RawPower = t.Value.Power;
                _thrWindow.Enqueue(t.Value);
                while (_thrWindow.Count > 30) _thrWindow.Dequeue();
                if (t.Value.Thermal) _stepThermal = true;
                if (t.Value.Power) _stepPower = true;
                if (!string.IsNullOrEmpty(t.Value.Reasons)) _lastReasons = t.Value.Reasons;
            }
            if (_thrWindow.Count > 0)
            {
                s.ThrottleThermalPct = 100.0 * _thrWindow.Count(x => x.Thermal) / _thrWindow.Count;
                s.ThrottlePowerPct = 100.0 * _thrWindow.Count(x => x.Power) / _thrWindow.Count;
                s.ThrottleReasons = _thrWindow.Any(x => x.Thermal || x.Power) ? _lastReasons : null;
            }
            s.AvgClockMHz = _clock;
            s.PackageWatts = _pkgW;
        }

        void AddCore(int core, double v)
        {
            List<double> l;
            if (!_coreBuckets.TryGetValue(core, out l)) { l = new List<double>(); _coreBuckets[core] = l; }
            l.Add(v);
        }

        static ManagementObject First(string scope, string query)
        {
            using (var searcher = new ManagementObjectSearcher(scope, query))
            using (var results = searcher.Get())
                foreach (ManagementObject mo in results) return mo;
            return null;
        }

        static void ReadBattery(Snapshot s)
        {
            try
            {
                ManagementObject st = First(@"root\wmi", "SELECT Voltage, ChargeRate, DischargeRate, Charging, Discharging, PowerOnline, RemainingCapacity FROM BatteryStatus");
                if (st == null) { s.BatteryErr = "no battery found"; return; }
                ManagementObject full = First(@"root\wmi", "SELECT FullChargedCapacity FROM BatteryFullChargedCapacity");
                double v = Convert.ToDouble(st["Voltage"]) / 1000.0;              // mV -> V
                double chgW = Math.Abs(Convert.ToDouble(st["ChargeRate"])) / 1000.0;   // mW -> W
                double disW = Math.Abs(Convert.ToDouble(st["DischargeRate"])) / 1000.0;
                s.Voltage = v; s.ChargeW = chgW; s.DischargeW = disW;
                s.ChargeA = v > 0 ? chgW / v : 0; s.DischargeA = v > 0 ? disW / v : 0;
                s.Charging = (bool)st["Charging"]; s.Discharging = (bool)st["Discharging"]; s.OnAC = (bool)st["PowerOnline"];
                if (full != null)
                {
                    double fc = Convert.ToDouble(full["FullChargedCapacity"]);
                    if (fc > 0) s.Percent = Math.Min(100.0, 100.0 * Convert.ToDouble(st["RemainingCapacity"]) / fc);
                }
                s.BatteryOk = true;
            }
            catch (Exception ex) { s.BatteryErr = ex.Message; }
        }

        int _staticTick;
        BatteryStatic _batStatic;
        int _procTick;
        AppMem[] _topApps = new AppMem[0];
        AppCpu[] _topCpu = new AppCpu[0];
        Dictionary<int, TimeSpan> _prevProcCpu = new Dictionary<int, TimeSpan>();
        DateTime _prevProcTime;
        long _prevIdle, _prevKernel, _prevUser;
        double? _load;
        readonly List<double> _loadBucket = new List<double>();

        // ---- "consistently high CPU" tracking, per app ----
        class AppTrack { public readonly Queue<double> Window = new Queue<double>(); public DateTime? HighSince; }
        readonly Dictionary<string, AppTrack> _tracks = new Dictionary<string, AppTrack>(StringComparer.OrdinalIgnoreCase);
        AppCpu[] _flagged = new AppCpu[0];
        double _highPct = 10;                       // set from the core count: about one full core
        static readonly TimeSpan FlagAfter = TimeSpan.FromSeconds(60);

        void TrackSustained(Dictionary<string, AppCpu> cpu, DateTime now, int cores)
        {
            _highPct = Math.Max(10, 100.0 / cores * 0.8);
            foreach (var kv in cpu)
            {
                AppTrack t;
                if (!_tracks.TryGetValue(kv.Key, out t)) { t = new AppTrack(); _tracks[kv.Key] = t; }
                double p = kv.Value.Percent;
                t.Window.Enqueue(p);
                while (t.Window.Count > 60) t.Window.Dequeue();                 // 60 samples x 2 s = 2 minutes
                if (p >= _highPct) { if (!t.HighSince.HasValue) t.HighSince = now; }
                else if (p < _highPct / 2) t.HighSince = null;                  // a short dip doesn't reset it, a real drop does
            }
            foreach (string gone in _tracks.Keys.Where(k => !cpu.ContainsKey(k)).ToList()) _tracks.Remove(gone);   // app closed
        }

        bool IsFlagged(AppTrack t, DateTime now)
        {
            if (!t.HighSince.HasValue || now - t.HighSince.Value < FlagAfter) return false;
            int n = Math.Min(t.Window.Count, (int)Math.Ceiling((now - t.HighSince.Value).TotalSeconds / 2) + 1);
            return t.Window.Skip(t.Window.Count - n).Average() >= _highPct;
        }

        AppCpu WithFlags(string name, int count, double pct, DateTime now)
        {
            var a = new AppCpu { Name = name, Count = count, Percent = pct };
            AppTrack t;
            if (_tracks.TryGetValue(name, out t))
            {
                a.AvgPercent = t.Window.Count > 0 ? t.Window.Average() : pct;
                a.HighFor = t.HighSince.HasValue ? now - t.HighSince.Value : TimeSpan.Zero;
                a.Flagged = IsFlagged(t, now);
            }
            return a;
        }

        // ---- svchost: which Windows services are doing the work ----
        // svchost.exe only hosts Windows services; each svchost process runs one (or a few) of them. The service list
        // per process comes from WMI and is refreshed at most every 30 s (or sooner when an unknown process shows up).
        Dictionary<int, string[]> _svcByPid = new Dictionary<int, string[]>();
        DateTime _svcAt = DateTime.MinValue;

        void RefreshServices(bool force)
        {
            if (!force && (DateTime.UtcNow - _svcAt).TotalSeconds < 30) return;
            if ((DateTime.UtcNow - _svcAt).TotalSeconds < 5) return;   // never more often than every 5 s
            _svcAt = DateTime.UtcNow;
            try
            {
                var map = new Dictionary<int, List<string>>();
                using (var q = new ManagementObjectSearcher("SELECT ProcessId, DisplayName FROM Win32_Service WHERE State='Running'"))
                using (var r = q.Get())
                    foreach (ManagementObject o in r)
                    {
                        int pid = Convert.ToInt32(o["ProcessId"]);
                        if (pid <= 0) continue;
                        List<string> l;
                        if (!map.TryGetValue(pid, out l)) { l = new List<string>(); map[pid] = l; }
                        l.Add(Convert.ToString(o["DisplayName"]));
                    }
                _svcByPid = map.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray());
            }
            catch { }
        }

        void DescribeSvchost(AppCpu sv, List<KeyValuePair<int, double>> pids)
        {
            var busy = pids.Where(kv => kv.Value >= 0.5).OrderByDescending(kv => kv.Value).Take(3).ToList();
            if (busy.Count == 0) return;
            RefreshServices(busy.Any(kv => !_svcByPid.ContainsKey(kv.Key)));
            var parts = new List<string>();
            foreach (var kv in busy)
            {
                string[] names;
                string label = _svcByPid.TryGetValue(kv.Key, out names) && names.Length > 0
                    ? (names.Length <= 2 ? string.Join(" + ", names) : names[0] + " + " + (names.Length - 1) + " more")
                    : "process " + kv.Key;
                parts.Add(label + " " + kv.Value.ToString(kv.Value < 10 ? "0.0" : "0", CultureInfo.InvariantCulture) + "%");
                if (sv.MainDetail == null) sv.MainDetail = label;
            }
            sv.Detail = string.Join(", ", parts);
        }

        /// total CPU load from Windows' system-wide counters (includes processes we can't open)
        void ReadCpuLoad()
        {
            long idle, kernel, user;
            if (!Native.GetSystemTimes(out idle, out kernel, out user)) return;
            if (_prevKernel != 0)
            {
                long total = (kernel - _prevKernel) + (user - _prevUser);   // kernel time includes idle time
                if (total > 0) { _load = Math.Max(0, Math.Min(100, 100.0 * (total - (idle - _prevIdle)) / total)); _loadBucket.Add(_load.Value); }
            }
            _prevIdle = idle; _prevKernel = kernel; _prevUser = user;
        }

        void ReadMemoryAndProcesses(Snapshot s)
        {
            var ms = new Native.MEMORYSTATUSEX();
            ms.dwLength = (uint)Marshal.SizeOf(typeof(Native.MEMORYSTATUSEX));
            if (Native.GlobalMemoryStatusEx(ref ms))
            {
                s.RamTotalGB = ms.ullTotalPhys / 1073741824.0;
                s.RamUsedGB = (ms.ullTotalPhys - ms.ullAvailPhys) / 1073741824.0;
            }
            ReadCpuLoad();

            // every 2 s, one pass over all processes: RAM per app and CPU % per app
            // (all processes of one app added together, like Task Manager)
            if (_procTick++ % 2 == 0)
            {
                DateTime now = DateTime.UtcNow;
                double elapsed = _prevProcTime == default(DateTime) ? 0 : (now - _prevProcTime).TotalSeconds;
                var cpuNow = new Dictionary<int, TimeSpan>();
                var mem = new Dictionary<string, AppMem>(StringComparer.OrdinalIgnoreCase);
                var cpu = new Dictionary<string, AppCpu>(StringComparer.OrdinalIgnoreCase);
                int cores = Environment.ProcessorCount;
                var svcPids = new List<KeyValuePair<int, double>>();   // svchost process id -> its CPU %
                foreach (Process p in Process.GetProcesses())
                {
                    try
                    {
                        if (p.Id == 0) continue;   // "Idle"
                        string name = p.ProcessName;
                        AppMem a;
                        if (!mem.TryGetValue(name, out a)) { a = new AppMem { Name = name }; mem[name] = a; }
                        a.Count++; a.Bytes += p.WorkingSet64;

                        TimeSpan t;
                        try { t = p.TotalProcessorTime; } catch { continue; }   // a few protected processes can't be read
                        cpuNow[p.Id] = t;
                        TimeSpan before;
                        if (elapsed > 0 && _prevProcCpu.TryGetValue(p.Id, out before) && t >= before)
                        {
                            double pct = (t - before).TotalSeconds / elapsed / cores * 100;
                            AppCpu c;
                            if (!cpu.TryGetValue(name, out c)) { c = new AppCpu { Name = name }; cpu[name] = c; }
                            c.Count++; c.Percent += pct;
                            if (pct > 0 && string.Equals(name, "svchost", StringComparison.OrdinalIgnoreCase)) svcPids.Add(new KeyValuePair<int, double>(p.Id, pct));
                        }
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
                _prevProcCpu = cpuNow; _prevProcTime = now;
                _topApps = mem.Values.OrderByDescending(x => x.Bytes).Take(3).ToArray();
                if (elapsed > 0)
                {
                    TrackSustained(cpu, now, cores);
                    _topCpu = cpu.Values.Where(x => x.Percent >= 0.1).OrderByDescending(x => x.Percent).Take(5)
                                 .Select(x => WithFlags(x.Name, x.Count, Math.Min(100, x.Percent), now)).ToArray();
                    var sv = _topCpu.FirstOrDefault(x => string.Equals(x.Name, "svchost", StringComparison.OrdinalIgnoreCase));
                    if (sv != null) DescribeSvchost(sv, svcPids);
                    _flagged = _tracks.Where(kv => IsFlagged(kv.Value, now))
                                      .Select(kv => WithFlags(kv.Key, cpu.ContainsKey(kv.Key) ? cpu[kv.Key].Count : 1,
                                                              cpu.ContainsKey(kv.Key) ? Math.Min(100, cpu[kv.Key].Percent) : 0, now))
                                      .OrderByDescending(a => a.AvgPercent).ToArray();
                }
            }
            s.TopApps = _topApps;
            s.TopCpu = _topCpu;
            s.FlaggedApps = _flagged;
            s.CpuLoad = _load;
        }

        // ---- system disk temperature / wear: MSFT_StorageReliabilityCounter (the drive's SMART data), every 5 s ----
        DateTime _diskAt = DateTime.MinValue;
        double? _diskRaw, _diskLimit, _diskWear;
        string _diskModel;
        readonly List<double> _diskBucket = new List<double>();
        double? _lastDisk;
        bool _diskUnavailable;
        public CsvLog _log;   // set by the app: 24-hour raw CSV log

        void ReadDiskSensor(Snapshot s, DateTime now)
        {
            if (_demo)
            {
                _diskRaw = 42 + _rng.NextDouble() * 6; _diskLimit = 84; _diskWear = 0; _diskModel = "demo SSD";
            }
            else if (!_diskUnavailable && (now - _diskAt).TotalSeconds >= 5)
            {
                _diskAt = now;
                try
                {
                    // the physical disk that holds the system drive
                    string sysLetter = Path.GetPathRoot(Environment.SystemDirectory).Substring(0, 1);
                    string diskNumber = null;
                    using (var q = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", "SELECT DiskNumber, DriveLetter FROM MSFT_Partition"))
                    using (var r = q.Get())
                        foreach (ManagementObject p in r)
                            if (Convert.ToString(p["DriveLetter"]) == sysLetter) diskNumber = Convert.ToString(p["DiskNumber"]);
                    using (var q = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", "SELECT * FROM MSFT_PhysicalDisk"   /* all columns: GetRelated needs the key (ObjectId) */))
                    using (var r = q.Get())
                        foreach (ManagementObject d in r)
                        {
                            if (diskNumber != null && Convert.ToString(d["DeviceId"]) != diskNumber) continue;
                            _diskModel = Convert.ToString(d["FriendlyName"]);
                            using (var rel = d.GetRelated("MSFT_StorageReliabilityCounter"))
                                foreach (ManagementObject c in rel)
                                {
                                    double t = Convert.ToDouble(c["Temperature"] ?? 0);
                                    _diskRaw = t > 0 && t < 120 ? t : (double?)null;
                                    double mx = Convert.ToDouble(c["TemperatureMax"] ?? 0);
                                    _diskLimit = mx > 0 ? mx : (double?)null;
                                    _diskWear = c["Wear"] != null ? Convert.ToDouble(c["Wear"]) : (double?)null;
                                }
                            break;
                        }
                    if (_diskRaw == null && !_isAdmin) _diskUnavailable = true;   // the storage service only shows SMART data to admins
                }
                catch { _diskUnavailable = !_isAdmin; }
            }
            if (_diskRaw.HasValue) _diskBucket.Add(_diskRaw.Value);
            s.RawDiskTemp = _diskRaw; s.DiskTempLimit = _diskLimit; s.DiskWear = _diskWear; s.DiskModel = _diskModel;
            s.DiskTemp = _lastDisk ?? (_diskBucket.Count > 0 ? Median(_diskBucket) : (double?)null);
        }

        // ---- system disk read / write speed: Windows' PhysicalDisk performance counters, every second ----
        // (the same numbers Task Manager shows; no admin needed). Speeds are averaged per 5 s step for the chart.
        PerformanceCounter _readCtr, _writeCtr;
        string _ioInstance;
        bool _ioUnavailable;
        readonly List<double> _readBucket = new List<double>(), _writeBucket = new List<double>();
        double? _lastRead, _lastWrite;
        double _demoIo;

        void ReadDiskIo(Snapshot s)
        {
            double? r = null, w = null;
            if (_demo)
            {
                _demoIo = Math.Max(0, Math.Min(400, _demoIo + (_rng.NextDouble() - 0.5) * 40));
                r = _demoIo * (0.5 + _rng.NextDouble()); w = _demoIo * 0.4 * _rng.NextDouble(); _ioInstance = "demo";
            }
            else if (!_ioUnavailable)
            {
                try
                {
                    if (_readCtr == null)
                    {
                        // the instance of the disk that holds Windows, e.g. "0 C:"; all disks if not found
                        string letter = Path.GetPathRoot(Environment.SystemDirectory).Substring(0, 2);
                        _ioInstance = Calc.PickDiskInstance(new PerformanceCounterCategory("PhysicalDisk").GetInstanceNames(), letter);
                        if (_ioInstance == null) throw new InvalidOperationException("no disk counters");
                        _readCtr = new PerformanceCounter("PhysicalDisk", "Disk Read Bytes/sec", _ioInstance, true);
                        _writeCtr = new PerformanceCounter("PhysicalDisk", "Disk Write Bytes/sec", _ioInstance, true);
                        _readCtr.NextValue(); _writeCtr.NextValue();   // the first reading is always 0
                    }
                    else
                    {
                        r = Calc.BytesToMBs(_readCtr.NextValue());
                        w = Calc.BytesToMBs(_writeCtr.NextValue());
                    }
                }
                catch { _ioUnavailable = true; }   // performance counters turned off on this PC
            }
            if (r.HasValue) { _readBucket.Add(r.Value); _writeBucket.Add(w.Value); }
            s.DiskReadMBs = r; s.DiskWriteMBs = w; s.DiskIoName = _ioInstance;
            s.DiskReadAvg = _lastRead ?? (_readBucket.Count > 0 ? _readBucket.Average() : (double?)null);
            s.DiskWriteAvg = _lastWrite ?? (_writeBucket.Count > 0 ? _writeBucket.Average() : (double?)null);
        }

        // ---- Wi-Fi: name, link speed, live download / upload (see Wifi.cs) ----
        readonly WifiReader _wifiReader = new WifiReader();
        double _demoNet = 5;

        void ReadWifi(Snapshot s, DateTime now)
        {
            if (_demo)
            {
                _demoNet = Math.Max(0, Math.Min(80, _demoNet + (_rng.NextDouble() - 0.5) * 8));
                s.Wifi = new WifiInfo { HasAdapter = true, Connected = true, Name = "Demo network", Adapter = "demo Wi-Fi adapter",
                                        LinkMbps = 433, LinkRxMbps = 433, LinkTxMbps = 390, Signal = 72, Generation = "Wi-Fi 5", Channel = 36,
                                        Band = "5 GHz", Rssi = -58, Security = "WPA2-Personal",
                                        Router = new Calc.RouterInfo { Maker = "Demo Networks", Model = "Router AX1800", Generation = "Wi-Fi 6", Streams = 2, MaxWidthMHz = 80, WidthMHz = 80 },
                                        DownMbps = _demoNet * (0.5 + _rng.NextDouble()), UpMbps = _demoNet * 0.15 * _rng.NextDouble() };
                return;
            }
            try { s.Wifi = _wifiReader.Read(now); } catch { s.Wifi = null; }
        }

        static void ReadDisk(Snapshot s)
        {
            try
            {
                var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
                s.DiskName = d.Name.TrimEnd('\\');
                s.DiskTotalGB = d.TotalSize / 1073741824.0;
                s.DiskUsedGB = (d.TotalSize - d.TotalFreeSpace) / 1073741824.0;
            }
            catch { }
        }

        public void Dispose()
        {
            _run = false;
            if (_thread != null) _thread.Join(3000);   // let the loop close the hardware handles
        }
    }
}
