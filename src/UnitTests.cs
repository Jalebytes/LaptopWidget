// --unit-tests <dir>: checks the widget's calculations and settings handling without hardware or a window.
// Writes unit-tests.txt into <dir>; exit code 0 = all passed. Run by CI next to --log-selftest.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace LaptopWidget
{
    static class UnitTests
    {
        public static int Run(string dir)
        {
            var report = new StringBuilder();
            int failed = 0;
            Action<bool, string> check = (ok, what) => { report.AppendLine((ok ? "PASS  " : "FAIL  ") + what); if (!ok) failed++; };
            Directory.CreateDirectory(dir);
            try
            {
                // ---- disk read / write speed
                check(Calc.BytesToMBs(1048576) == 1, "1,048,576 bytes/s = 1 MB/s");
                check(Calc.BytesToMBs(0) == 0, "idle disk: 0 bytes/s = 0 MB/s");
                check(Calc.BytesToMBs(-5) == 0 && Calc.BytesToMBs(double.NaN) == 0, "negative or missing counter values read as 0, never negative");
                check(Math.Abs(Calc.BytesToMBs(3.5 * 1048576) - 3.5) < 1e-9, "3.5 MB/s converts exactly");
                check(Calc.MBs(0) == "0", "idle shows \"0\" (not 0.0)");
                check(Calc.MBs(0.04) == "0.0", "negligible activity shows 0.0");
                check(Calc.MBs(5.26) == "5.3", "below 10 MB/s: one decimal (5.3)");
                check(Calc.MBs(123.4) == "123", "10 MB/s and above: whole numbers (123)");
                check(Calc.MBs(double.NaN) == "0", "missing value shows 0");
                check(Calc.NiceMax(0) == 5 && Calc.NiceMax(5) == 5 && Calc.NiceMax(5.1) == 10 && Calc.NiceMax(180) == 200 && Calc.NiceMax(1e9) == 10000,
                      "chart scale rounds up to 5 / 10 / 20 / 50 / 100 / 200 ... MB/s");

                // ---- Wi-Fi speeds
                check(Calc.BytesToMbps(125000, 1) == 1, "125,000 bytes in 1 s = 1 Mbps (bits, like internet speeds)");
                check(Calc.BytesToMbps(2500000, 2) == 10, "2.5 MB in 2 s = 10 Mbps");
                check(Calc.BytesToMbps(0, 1) == 0, "no traffic = 0 Mbps");
                check(Calc.BytesToMbps(-100, 1) == null && Calc.BytesToMbps(100, 0) == null, "counter reset or zero interval: no reading, not a negative speed");
                check(Calc.Mbps(0) == "0" && Calc.Mbps(0.21) == "0.2" && Calc.Mbps(146.4) == "146", "Mbps text: 0 / 0.2 / 146");
                check(Calc.WifiGeneration(10) == "Wi-Fi 6" && Calc.WifiGeneration(8) == "Wi-Fi 5" && Calc.WifiGeneration(7) == "Wi-Fi 4" && Calc.WifiGeneration(11) == "Wi-Fi 7",
                      "Wi-Fi generation names");
                check(Calc.WifiGeneration(0) == null && Calc.WifiGeneration(99) == null, "unknown radio type: no generation shown");
                check(Calc.SignalBars(0) == 0 && Calc.SignalBars(20) == 1 && Calc.SignalBars(50) == 2 && Calc.SignalBars(70) == 3 && Calc.SignalBars(95) == 4,
                      "signal bars 0-4");

                // ---- router beacon (information elements)
                Func<int, byte[], byte[]> el = (id, data) => { var x = new byte[data.Length + 2]; x[0] = (byte)id; x[1] = (byte)data.Length; Array.Copy(data, 0, x, 2, data.Length); return x; };
                Func<int, string, byte[]> wpsAttr = (type, value) => { var t = System.Text.Encoding.ASCII.GetBytes(value); var x = new byte[4 + t.Length];
                    x[0] = (byte)(type >> 8); x[1] = (byte)type; x[2] = (byte)(t.Length >> 8); x[3] = (byte)t.Length; Array.Copy(t, 0, x, 4, t.Length); return x; };
                var wpsBody = new List<byte> { 0x00, 0x50, 0xF2, 0x04 };
                wpsBody.AddRange(wpsAttr(0x1021, "TP-Link")); wpsBody.AddRange(wpsAttr(0x1023, "Archer")); wpsBody.AddRange(wpsAttr(0x1024, "AX20"));
                var ht = new byte[26]; ht[0] = 0x02; ht[3] = 0xFF; ht[4] = 0xFF;                                    // 40 MHz capable, 2 streams
                var vht = new byte[12]; vht[0] = 0x00; vht[4] = 0xFA; vht[5] = 0xFF;                              // 80 MHz, MCS map: 2 streams
                var vhtOp = new byte[] { 1, 42, 0 };                                                               // 80 MHz in use
                var beacon = new List<byte>();
                beacon.AddRange(el(0, System.Text.Encoding.ASCII.GetBytes("HomeNet")));
                beacon.AddRange(el(45, ht)); beacon.AddRange(el(191, vht)); beacon.AddRange(el(192, vhtOp));
                beacon.AddRange(el(255, new byte[] { 35, 0, 0, 0 }));                                               // HE capabilities: Wi-Fi 6
                beacon.AddRange(el(221, wpsBody.ToArray()));
                var ri = Calc.ParseBeacon(beacon.ToArray());
                check(ri.Generation == "Wi-Fi 6", "router generation from HE capabilities: Wi-Fi 6");
                check(ri.Streams == 2, "antenna streams from the MCS maps: 2");
                check(ri.MaxWidthMHz == 80 && ri.WidthMHz == 80, "channel width supported / in use: 80 MHz");
                check(ri.Maker == "TP-Link" && ri.Model == "Archer AX20", "maker and model from the WPS data");
                var plain = Calc.ParseBeacon(el(45, ht));
                check(plain.Generation == "Wi-Fi 4" && plain.Maker == null && plain.Model == null, "no WPS data: generation only, no made-up model");
                var bad = new byte[] { 221, 200, 0x00, 0x50 };
                check(Calc.ParseBeacon(bad).Model == null && Calc.ParseBeacon(null).Generation == null, "truncated or missing beacon: no crash, nothing invented");
                var evil = new List<byte> { 0x00, 0x50, 0xF2, 0x04 }; evil.AddRange(wpsAttr(0x1023, "Model\n<script>" + new string('x', 80)));
                var em = Calc.ParseBeacon(el(221, evil.ToArray())).Model;
                check(em != null && em.Length <= 40 && em.IndexOf('\n') < 0, "router text is cleaned: printable characters only, 40 at most");
                check(Calc.SecurityName(7, true) == "WPA2-Personal" && Calc.SecurityName(9, true) == "WPA3-Personal" && Calc.SecurityName(1, false) == "Open (no password)", "security names");
                check(Calc.Band(2437000) == "2.4 GHz" && Calc.Band(5180000) == "5 GHz" && Calc.Band(5955000) == "6 GHz" && Calc.Band(0) == null, "band from frequency");

                // ---- which disk is measured
                check(Calc.PickDiskInstance(new[] { "0 C:", "1 D: E:", "_Total" }, "C:") == "0 C:", "system disk picked by its drive letter");
                check(Calc.PickDiskInstance(new[] { "0 D:", "1 C: E:", "_Total" }, "c:") == "1 C: E:", "drive letter matched on a disk with several volumes, any case");
                check(Calc.PickDiskInstance(new[] { "0", "_Total" }, "C:") == "_Total", "no letter match: all disks together (_Total)");
                check(Calc.PickDiskInstance(new string[0], "C:") == null && Calc.PickDiskInstance(null, "C:") == null, "no disk counters at all: unavailable (null), no crash");
                check(Calc.PickDiskInstance(new[] { "0 CD:" }, "C:") == null, "a letter inside another name is not a match");

                // ---- sizes, presets, layout
                check(Settings.ValidSize(300, Settings.MinCardWidth, Settings.MaxCardWidth) == 300, "valid card width kept");
                check(Settings.ValidSize(10, Settings.MinCardWidth, Settings.MaxCardWidth) == Settings.MinCardWidth, "too small: back to the minimum");
                check(Settings.ValidSize(99999, Settings.MinCardWidth, Settings.MaxCardWidth) == Settings.MinCardWidth, "too large: back to the default (minimum)");
                check(Settings.ValidSize(double.NaN, Settings.MinPlotHeight, Settings.MaxPlotHeight) == Settings.MinPlotHeight, "not a number: default");
                bool presetsOk = true;
                foreach (double[] p in Settings.Presets)
                    presetsOk &= p[0] >= Settings.MinCardWidth && p[0] <= Settings.MaxCardWidth && p[1] >= Settings.MinPlotHeight && p[1] <= Settings.MaxPlotHeight;
                check(presetsOk && Settings.Presets.Length == 3, "Compact / Standard / Expanded presets are within the limits");
                check(!Calc.ShouldUnfold(Settings.Presets[0][0]) && !Calc.ShouldUnfold(Settings.Presets[1][0]) && Calc.ShouldUnfold(Settings.Presets[2][0]),
                      "Compact and Standard stay folded, Expanded unfolds the cards");
                check(!Calc.ShouldUnfold(Settings.UnfoldWidth - 1) && Calc.ShouldUnfold(Settings.UnfoldWidth), "unfold threshold is exact");
                check(Calc.Columns(240, 248) == 1 && Calc.Columns(488, 248) == 2 && Calc.Columns(1240, 248) == 5, "columns per width (240 px cards)");
                check(Calc.Columns(0, 248) == 1 && Calc.Columns(500, 0) == 1, "columns never below 1");

                // ---- settings saved and restored (a temporary file, not the user's)
                string ini = Path.Combine(dir, "settings-test.ini");
                Settings.PathOverride = ini;
                var s = new Settings { CardWidth = 333, PlotHeight = 177, HiddenCards = "mem,disk", ChartHidden = "read", WeatherEnabled = false, Horizontal = true, CpuCritical = 90 };
                s.Save();
                var r = Settings.Load();
                check(r.CardWidth == 333 && r.PlotHeight == 177, "widget size saved and restored");
                check(r.IsCardHidden("mem") && r.IsCardHidden("disk") && !r.IsCardHidden("cpu"), "hidden cards restored");
                check(r.IsHidden("read") && !r.IsHidden("write"), "hidden chart lines restored");
                check(!r.WeatherEnabled && r.Horizontal && r.CpuCritical == 90, "weather switch, layout and thresholds restored");

                File.WriteAllLines(ini, new[] { "CardWidth=abc", "PlotHeight=5000", "CpuElevated=95", "CpuCritical=60", "HiddenCards=chart", "WeatherEnabled=0" });
                r = Settings.Load();
                check(r.CardWidth == Settings.MinCardWidth && r.PlotHeight == Settings.MinPlotHeight, "invalid saved size: default size");
                check(r.CpuElevated == Settings.DefCpuElevated && r.CpuCritical == Settings.DefCpuCritical, "invalid thresholds: default thresholds");
                check(r.IsCardHidden("chart") && !r.WeatherEnabled, "...while the other saved choices are kept");

                File.WriteAllText(ini, "");
                r = Settings.Load();
                check(r.CardWidth == Settings.MinCardWidth && r.WeatherEnabled && r.HiddenCards == "", "empty settings file: defaults");
                File.Delete(ini);
                r = Settings.Load();
                check(r.CardWidth == Settings.MinCardWidth, "no settings file: defaults");
                string text = string.Join("\n", new Settings().Copy().HiddenCards);
                check(text == "", "Copy() gives an independent settings object");
                var a = new Settings(); var b = a.Copy(); b.SetCardHidden("cpu", true);
                check(!a.IsCardHidden("cpu") && b.IsCardHidden("cpu"), "changing a copy doesn't change the original");
                Settings.PathOverride = null;

                // ---- critical alerts: once per episode, re-armed after the reading drops back
                var alerts = new CriticalAlerts();
                var th = new Settings();
                Func<double, Snapshot> snap = c => new Snapshot { CpuTemp = c, CpuLoad = 10, History = new[] { new HistPoint { T = DateTime.Now, Cpu = c, Load = 10 } } };
                bool fire;
                var items = alerts.Check(snap(70), th, null, out fire); check(!fire && items.Count == 0, "below critical: no alert");
                items = alerts.Check(snap(90), th, null, out fire); check(fire && items.Count == 1 && items[0].Key == "cpu", "crossing critical: one alert, for the CPU");
                alerts.Check(snap(91), th, null, out fire); check(!fire, "still critical: no repeat");
                alerts.Check(snap(84), th, null, out fire); check(!fire, "1 degree below the limit: not re-armed yet (hysteresis)");
                var none = new CriticalAlerts().Check(new Snapshot { CpuTemp = 99 }, th, null, out fire);
                check(!fire && none.Count == 0, "no alerts before the first 5-second step");
            }
            catch (Exception ex) { report.AppendLine("FAIL  exception: " + ex); failed++; }
            report.AppendLine(failed == 0 ? "ALL PASSED" : failed + " FAILED");
            File.WriteAllText(Path.Combine(dir, "unit-tests.txt"), report.ToString());
            return failed == 0 ? 0 : 1;
        }
    }
}
