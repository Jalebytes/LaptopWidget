// User settings (thresholds and layout), saved to %APPDATA%\LaptopWidget\settings.ini
using System;
using System.Globalization;
using System.IO;

namespace LaptopWidget
{
    public class Settings
    {
        public const double DefCpuElevated = 70, DefCpuCritical = 85, DefBatElevated = 40, DefBatCritical = 45,
                            DefLoadElevated = 70, DefLoadCritical = 90, DefDiskElevated = 55, DefDiskCritical = 70;

        public double CpuElevated = DefCpuElevated;   // CPU temperature: ELEVATED from here (C)
        public double CpuCritical = DefCpuCritical;   // CPU temperature: CRITICAL from here (C)
        public double BatElevated = DefBatElevated;   // battery: lithium-ion is happiest below ~35-40 C
        public double BatCritical = DefBatCritical;
        public double LoadElevated = DefLoadElevated; // CPU load: ELEVATED from here (%)
        public double LoadCritical = DefLoadCritical; // CPU load: CRITICAL from here (%)
        public double DiskElevated = DefDiskElevated; // disk (SSD) temperature: ELEVATED from here (C)
        public double DiskCritical = DefDiskCritical; // disk (SSD) temperature: CRITICAL from here (C)
        public bool Horizontal;                       // layout: cards side by side instead of stacked
        public bool StartHidden;                      // start in the background (only the tray icon)
        public bool LogEnabled = true;                // 24-hour raw CSV log next to the program
        public bool WeatherEnabled = true;            // outdoor weather in the header (the only feature that uses the internet)
        public string ChartHidden = "";               // chart lines the user switched off, e.g. "read,write"
        public string HiddenCards = "";               // cards switched off from the right-click menu: cpu, bat, disk, chart, mem
        public double CardWidth = MinCardWidth;       // resized with the corner grip
        public double PlotHeight = MinPlotHeight;
        public const double MinCardWidth = 240, MaxCardWidth = 560, MinPlotHeight = 100, MaxPlotHeight = 420;
        public const double UnfoldWidth = 320;        // cards this wide (or wider) show their details automatically

        /// size presets (right-click > Size): card width and chart height
        public static readonly double[][] Presets = { new double[] { MinCardWidth, MinPlotHeight }, new double[] { 290, 150 }, new double[] { 400, 220 } };
        public static readonly string[] PresetNames = { "Compact", "Standard", "Expanded" };

        public Settings Copy() { return (Settings)MemberwiseClone(); }

        public bool IsCardHidden(string card) { return ("," + HiddenCards + ",").Contains("," + card + ","); }
        public void SetCardHidden(string card, bool hidden)
        {
            var set = new System.Collections.Generic.List<string>(HiddenCards.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries));
            set.Remove(card); if (hidden) set.Add(card);
            HiddenCards = string.Join(",", set);
        }

        public bool IsHidden(string line) { return ("," + ChartHidden + ",").Contains("," + line + ","); }
        public void SetHidden(string line, bool hidden)
        {
            var set = new System.Collections.Generic.List<string>(ChartHidden.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries));
            set.Remove(line); if (hidden) set.Add(line);
            ChartHidden = string.Join(",", set);
        }

        public static string PathOverride;   // self-tests only
        static string FilePath
        {
            get { return PathOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LaptopWidget", "settings.ini"); }
        }

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                if (!File.Exists(FilePath)) return s;
                foreach (string line in File.ReadAllLines(FilePath))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim(), val = line.Substring(eq + 1).Trim();
                    if (k == "Layout") { s.Horizontal = val.Equals("horizontal", StringComparison.OrdinalIgnoreCase); continue; }
                    if (k == "StartHidden") { s.StartHidden = val == "1" || val.Equals("true", StringComparison.OrdinalIgnoreCase); continue; }
                    if (k == "ChartHidden") { s.ChartHidden = val; continue; }
                    if (k == "HiddenCards") { s.HiddenCards = val; continue; }
                    if (k == "WeatherEnabled") { s.WeatherEnabled = !(val == "0" || val.Equals("false", StringComparison.OrdinalIgnoreCase)); continue; }
                    if (k == "LogEnabled") { s.LogEnabled = !(val == "0" || val.Equals("false", StringComparison.OrdinalIgnoreCase)); continue; }
                    double v;
                    if (!double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) continue;
                    if (k == "CpuElevated") s.CpuElevated = v;
                    else if (k == "CpuCritical") s.CpuCritical = v;
                    else if (k == "BatElevated") s.BatElevated = v;
                    else if (k == "BatCritical") s.BatCritical = v;
                    else if (k == "LoadElevated") s.LoadElevated = v;
                    else if (k == "LoadCritical") s.LoadCritical = v;
                    else if (k == "DiskElevated") s.DiskElevated = v;
                    else if (k == "DiskCritical") s.DiskCritical = v;
                    else if (k == "CardWidth") s.CardWidth = ValidSize(v, MinCardWidth, MaxCardWidth);
                    else if (k == "PlotHeight") s.PlotHeight = ValidSize(v, MinPlotHeight, MaxPlotHeight);
                }
                if (!s.IsValid())
                {
                    // thresholds out of range: back to the default thresholds, keep everything else
                    var d = new Settings();
                    s.CpuElevated = d.CpuElevated; s.CpuCritical = d.CpuCritical; s.BatElevated = d.BatElevated; s.BatCritical = d.BatCritical;
                    s.LoadElevated = d.LoadElevated; s.LoadCritical = d.LoadCritical; s.DiskElevated = d.DiskElevated; s.DiskCritical = d.DiskCritical;
                }
            }
            catch { }
            return s;
        }

        public void Save()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            var inv = CultureInfo.InvariantCulture;
            File.WriteAllLines(FilePath, new[] {
                "# Laptop Widget settings (temperatures in degrees C, load in %)",
                "CpuElevated=" + CpuElevated.ToString(inv), "CpuCritical=" + CpuCritical.ToString(inv),
                "BatElevated=" + BatElevated.ToString(inv), "BatCritical=" + BatCritical.ToString(inv),
                "LoadElevated=" + LoadElevated.ToString(inv), "LoadCritical=" + LoadCritical.ToString(inv),
                "DiskElevated=" + DiskElevated.ToString(inv), "DiskCritical=" + DiskCritical.ToString(inv),
                "Layout=" + (Horizontal ? "horizontal" : "vertical"),
                "StartHidden=" + (StartHidden ? "1" : "0"), "LogEnabled=" + (LogEnabled ? "1" : "0"), "ChartHidden=" + ChartHidden, "HiddenCards=" + HiddenCards, "WeatherEnabled=" + (WeatherEnabled ? "1" : "0"),
                "CardWidth=" + CardWidth.ToString("0", inv), "PlotHeight=" + PlotHeight.ToString("0", inv) });
        }

        /// a saved size outside the allowed range (or not a number) falls back to the minimum
        public static double ValidSize(double v, double min, double max)
        {
            return double.IsNaN(v) || double.IsInfinity(v) || v < min || v > max ? min : v;
        }

        public bool IsValid()
        {
            return CpuElevated >= 20 && CpuCritical <= 110 && CpuElevated < CpuCritical
                && BatElevated >= 10 && BatCritical <= 80 && BatElevated < BatCritical
                && LoadElevated >= 5 && LoadCritical <= 100 && LoadElevated < LoadCritical
                && DiskElevated >= 20 && DiskCritical <= 100 && DiskElevated < DiskCritical;
        }
    }
}
