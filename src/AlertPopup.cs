// Critical alerts: when a reading enters its CRITICAL range, a small pop-up appears in the bottom-left corner of the
// screen, above other apps, saying which reading is critical and what is most likely causing it. It stays for at
// least 15 seconds (longer while the mouse is over it). Clicking it opens the widget and keeps it on top.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace LaptopWidget
{
    public class AlertItem
    {
        public string Key;             // cpu / bat / disk / load
        public string Name;            // "CPU temperature"
        public string Value;           // "92.1 °C"
        public string Limit;           // "critical from 85 °C"
        public List<string> Causes = new List<string>();
    }

    /// Decides when to alert: once when a reading enters CRITICAL, then not again until it has dropped back below
    /// the limit (with a small margin, so a reading hovering at the limit doesn't pop up again and again), and never
    /// more than once per 3 minutes for the same reading.
    public class CriticalAlerts
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        const string Deg = "°C";
        readonly Dictionary<string, bool> _armed = new Dictionary<string, bool>();
        readonly Dictionary<string, DateTime> _last = new Dictionary<string, DateTime>();
        static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(3);

        /// all readings that are critical now; 'fire' is true when at least one of them just became critical
        public List<AlertItem> Check(Snapshot d, Settings s, WeatherInfo w, out bool fire)
        {
            fire = false;
            var items = new List<AlertItem>();
            if (d.History.Length == 0) return items;   // wait for the first 5 s step: load and top apps are known by then
            DateTime now = DateTime.Now;
            double? load = d.History.Length > 0 && d.History[d.History.Length - 1].Load.HasValue ? d.History[d.History.Length - 1].Load : d.CpuLoad;

            Eval("cpu", d.CpuTemp, s.CpuCritical, 2, now, items, ref fire, v => CpuItem(d, s, w, v));
            Eval("bat", d.BatTemp, s.BatCritical, 1, now, items, ref fire, v => BatItem(d, s, w, v));
            Eval("disk", d.DiskTemp, s.DiskCritical, 2, now, items, ref fire, v => DiskItem(d, s, w, v));
            Eval("load", load, s.LoadCritical, 5, now, items, ref fire, v => LoadItem(d, s, v));
            return items;
        }

        void Eval(string key, double? value, double critical, double margin, DateTime now, List<AlertItem> items, ref bool fire, Func<double, AlertItem> make)
        {
            bool armed;
            if (!_armed.TryGetValue(key, out armed)) armed = true;
            if (!value.HasValue) return;
            double v = value.Value;
            if (v >= critical)
            {
                items.Add(make(v));
                DateTime last;
                bool cooled = !_last.TryGetValue(key, out last) || now - last >= Cooldown;
                if (armed && cooled) { fire = true; _last[key] = now; }
                _armed[key] = false;
            }
            else if (v < critical - margin) _armed[key] = true;
        }

        static string F(double v, string fmt) { return v.ToString(fmt, Inv); }

        static string AppText(AppCpu a)
        {
            if (a.Detail != null)   // svchost: say which Windows services
                return "Windows services (svchost) are using " + F(a.Percent, a.Percent < 10 ? "0.0" : "0") + "% of the CPU: " + a.Detail +
                       (a.Flagged ? ", high for " + Minutes(a.HighFor) : "");
            return a.Name + (a.Count > 1 ? " (x" + a.Count + ")" : "") + " is using " + F(a.Percent, a.Percent < 10 ? "0.0" : "0") + "% of the CPU" +
                   (a.Flagged ? ", high for " + Minutes(a.HighFor) : "");
        }
        static string Minutes(TimeSpan t) { return t.TotalMinutes >= 1 ? ((int)t.TotalMinutes) + " min" : ((int)t.TotalSeconds) + " s"; }

        /// the apps keeping the CPU busy: anything over 5%, plus apps flagged for sustained high CPU
        static void AddBusyApps(Snapshot d, List<string> causes, int max)
        {
            var apps = d.TopCpu.Where(a => a.Percent >= 5).Take(max).ToList();
            foreach (var f in d.FlaggedApps) if (apps.Count < max + 1 && !apps.Any(a => a.Name == f.Name)) apps.Add(f);
            foreach (var a in apps) causes.Add(AppText(a));
        }

        static void AddWeather(WeatherInfo w, List<string> causes)
        {
            if (w != null && w.TempC >= 32) causes.Add("It is " + F(w.TempC, "0") + " " + Deg + " outside, so the air around the laptop is warm");
        }

        AlertItem CpuItem(Snapshot d, Settings s, WeatherInfo w, double v)
        {
            var a = new AlertItem { Key = "cpu", Name = "CPU temperature", Value = F(v, "0.0") + " " + Deg, Limit = "critical from " + F(s.CpuCritical, "0") + " " + Deg };
            AddBusyApps(d, a.Causes, 2);
            double load = d.CpuLoad ?? 0;
            if (a.Causes.Count == 0 && d.CpuLoad.HasValue)
                a.Causes.Add(load < 30 ? "CPU load is only " + F(load, "0") + "%, so it isn't an app: check the air vents aren't blocked, the laptop is on a hard surface and the fan is running"
                                       : "CPU load is " + F(load, "0") + "%, spread over many small processes");
            if (d.ThrottleThermalPct > 0) a.Causes.Add("The CPU is slowing itself down to cool off (" + F(d.ThrottleThermalPct, "0") + "% of the last 30 s)");
            if (d.PackageWatts.HasValue && d.PackageWatts.Value >= 25) a.Causes.Add("The CPU is drawing " + F(d.PackageWatts.Value, "0") + " W");
            AddWeather(w, a.Causes);
            return a;
        }

        AlertItem LoadItem(Snapshot d, Settings s, double v)
        {
            var a = new AlertItem { Key = "load", Name = "CPU load", Value = F(v, "0") + "%", Limit = "critical from " + F(s.LoadCritical, "0") + "%" };
            AddBusyApps(d, a.Causes, 3);
            if (a.Causes.Count == 0) a.Causes.Add("Many processes together, none above 5% on its own");
            return a;
        }

        AlertItem BatItem(Snapshot d, Settings s, WeatherInfo w, double v)
        {
            var a = new AlertItem { Key = "bat", Name = "Battery temperature", Value = F(v, "0.0") + " " + Deg, Limit = "critical from " + F(s.BatCritical, "0") + " " + Deg };
            if (d.Charging && d.ChargeW > 0)
                a.Causes.Add("Charging at " + F(d.ChargeW, "0.0") + " W: charging warms the battery. Unplugging for a while lets it cool");
            else if (d.Discharging && d.DischargeW >= 20)
                a.Causes.Add("Heavy use: " + F(d.DischargeW, "0.0") + " W drawn from the battery");
            if (d.CpuTemp.HasValue && d.CpuTemp.Value >= s.CpuElevated)
                a.Causes.Add("Heat from the CPU nearby (" + F(d.CpuTemp.Value, "0") + " " + Deg + ")");
            if ((d.CpuLoad ?? 0) >= 40) AddBusyApps(d, a.Causes, 1);
            AddWeather(w, a.Causes);
            if (a.Causes.Count == 0) a.Causes.Add("No heavy load right now: a soft surface (bed, lap) blocking the vents is the usual cause");
            return a;
        }

        AlertItem DiskItem(Snapshot d, Settings s, WeatherInfo w, double v)
        {
            var a = new AlertItem { Key = "disk", Name = "Disk (SSD) temperature", Value = F(v, "0") + " " + Deg, Limit = "critical from " + F(s.DiskCritical, "0") + " " + Deg };
            if ((d.CpuLoad ?? 0) >= 30) AddBusyApps(d, a.Causes, 1);
            if (d.CpuTemp.HasValue && d.CpuTemp.Value >= s.CpuElevated)
                a.Causes.Add("Heat from the CPU nearby (" + F(d.CpuTemp.Value, "0") + " " + Deg + ")");
            if (a.Causes.Count == 0) a.Causes.Add("Long or heavy disk activity (copying, installing, updates, indexing, antivirus scans)");
            if (d.DiskTempLimit.HasValue) a.Causes.Add("The drive slows itself down above " + F(d.DiskTempLimit.Value, "0") + " " + Deg);
            AddWeather(w, a.Causes);
            return a;
        }
    }

    /// the pop-up itself: bottom-left of the screen, above other windows, doesn't take the keyboard focus
    public class AlertPopup : Window
    {
        public const int MinSeconds = 15;
        readonly DispatcherTimer _timer;
        int _remaining = MinSeconds;
        bool _hovering;
        readonly StackPanel _body;
        readonly TextBlock _footer;
        readonly bool _light;
        public event Action Clicked;
        public string Text { get; private set; }   // plain-text copy of what is shown (for the self-test)

        public AlertPopup(bool light)
        {
            _light = light;
            Title = "Laptop Widget alert";
            WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; Topmost = true; ShowActivated = false;
            SizeToContent = SizeToContent.Height; Width = 340;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");

            Color bg = light ? Color.FromArgb(0xF7, 0xFB, 0xFB, 0xFB) : Color.FromArgb(0xF5, 0x24, 0x24, 0x27);
            Color fg = light ? Color.FromRgb(0x1A, 0x1A, 0x1A) : Color.FromRgb(0xF2, 0xF2, 0xF2);
            Color red = Color.FromRgb(0xE7, 0x4C, 0x3C);
            Foreground = new SolidColorBrush(fg);

            var outer = new Border
            {
                CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(bg), Margin = new Thickness(10),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0xC0, red.R, red.G, red.B)), BorderThickness = new Thickness(1),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Opacity = 0.45 },
                Cursor = Cursors.Hand
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var stripe = new Border { Background = new SolidColorBrush(red), CornerRadius = new CornerRadius(10, 0, 0, 10) };
            grid.Children.Add(stripe);
            var content = new StackPanel { Margin = new Thickness(12, 9, 10, 9) };
            Grid.SetColumn(content, 1);
            grid.Children.Add(content);
            outer.Child = grid;

            // header: warning + app name + close button
            var head = new DockPanel { LastChildFill = true };
            var close = new TextBlock { Text = "✕", FontSize = 12, Opacity = 0.6, Padding = new Thickness(6, 0, 0, 0), Cursor = Cursors.Arrow, ToolTip = "Dismiss" };
            close.MouseLeftButtonUp += (s, e) => { e.Handled = true; FadeClose(); };
            close.MouseLeftButtonDown += (s, e) => e.Handled = true;
            DockPanel.SetDock(close, Dock.Right);
            head.Children.Add(close);
            var title = new TextBlock { FontSize = 12, FontWeight = FontWeights.Bold };
            title.Inlines.Add(new System.Windows.Documents.Run("⚠ CRITICAL") { Foreground = new SolidColorBrush(red) });
            title.Inlines.Add(new System.Windows.Documents.Run("   Laptop Widget") { FontWeight = FontWeights.Normal, Foreground = new SolidColorBrush(Color.FromArgb(0xA0, fg.R, fg.G, fg.B)) });
            head.Children.Add(title);
            content.Children.Add(head);

            _body = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
            content.Children.Add(_body);
            _footer = new TextBlock { FontSize = 10.5, Opacity = 0.6, Margin = new Thickness(0, 7, 0, 0) };
            content.Children.Add(_footer);
            Content = outer;

            outer.MouseLeftButtonUp += (s, e) => { var h = Clicked; if (h != null) h(); FadeClose(); };
            MouseEnter += (s, e) => { _hovering = true; UpdateFooter(); };
            MouseLeave += (s, e) => { _hovering = false; if (_remaining < 5) _remaining = 5; UpdateFooter(); };

            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (s, e) =>
            {
                if (_hovering) return;   // stays while the mouse is over it
                if (--_remaining <= 0) { _timer.Stop(); FadeClose(); } else UpdateFooter();
            };

            SourceInitialized += (s, e) =>
            {
                // a tool window that never takes focus: it shows over other apps without interrupting typing
                var hwnd = new WindowInteropHelper(this).Handle;
                int ex = GetWindowLong(hwnd, -20);
                SetWindowLong(hwnd, -20, ex | 0x08000000 /*WS_EX_NOACTIVATE*/ | 0x00000080 /*WS_EX_TOOLWINDOW*/);
            };
            SizeChanged += (s, e) => PlaceBottomLeft();
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);

        void PlaceBottomLeft()
        {
            Rect wa = SystemParameters.WorkArea;   // the main screen, above the taskbar
            Left = wa.Left + 2;
            Top = wa.Bottom - ActualHeight - 2;
        }

        void UpdateFooter()
        {
            _footer.Text = "Click to open the widget" + (_hovering ? "" : "  ·  closes in " + _remaining + " s");
        }

        /// show (or refresh) the pop-up with these readings; the 15-second clock restarts
        public void ShowItems(IList<AlertItem> items)
        {
            Color red = Color.FromRgb(0xE7, 0x4C, 0x3C);
            Color redText = _light ? Color.FromRgb(0xC0, 0x2B, 0x1C) : Color.FromRgb(0xFF, 0x6B, 0x5B);
            _body.Children.Clear();
            var sb = new System.Text.StringBuilder();
            bool first = true;
            foreach (var it in items)
            {
                var row = new DockPanel { Margin = new Thickness(0, first ? 2 : 9, 0, 0) };
                var val = new TextBlock { Text = it.Value, FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(redText), VerticalAlignment = VerticalAlignment.Bottom };
                DockPanel.SetDock(val, Dock.Right);
                row.Children.Add(val);
                var name = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
                name.Children.Add(new TextBlock { Text = it.Name, FontSize = 13.5, FontWeight = FontWeights.SemiBold });
                name.Children.Add(new TextBlock { Text = it.Limit, FontSize = 10.5, Opacity = 0.6 });
                row.Children.Add(name);
                _body.Children.Add(row);
                if (it.Causes.Count > 0)
                    _body.Children.Add(new TextBlock { Text = "Likely cause", FontSize = 10, FontWeight = FontWeights.SemiBold, Opacity = 0.7, Margin = new Thickness(0, 5, 0, 1) });
                foreach (string c in it.Causes)
                {
                    var line = new DockPanel { Margin = new Thickness(0, 1, 0, 0) };
                    var dot = new TextBlock { Text = "•", FontSize = 11.5, Width = 11, Foreground = new SolidColorBrush(red) };
                    DockPanel.SetDock(dot, Dock.Left);
                    line.Children.Add(dot);
                    line.Children.Add(new TextBlock { Text = c, FontSize = 11.5, TextWrapping = TextWrapping.Wrap });
                    _body.Children.Add(line);
                }
                sb.Append(it.Name).Append(' ').Append(it.Value).Append(" (").Append(it.Limit).Append(")");
                foreach (string c in it.Causes) sb.Append(" | ").Append(c);
                sb.Append("\n");
                first = false;
            }
            Text = sb.ToString().TrimEnd();
            _remaining = MinSeconds;
            _shownAt = DateTime.Now;
            UpdateFooter();
            if (!IsVisible)
            {
                Opacity = 0;
                Show();
                BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
            }
            PlaceBottomLeft();
            _timer.Stop(); _timer.Start();
        }

        bool _closing;
        void FadeClose()
        {
            if (_closing) return;
            _closing = true;
            _timer.Stop();
            var a = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(250));
            a.Completed += (s, e) => Close();
            BeginAnimation(OpacityProperty, a);
        }
        public bool IsClosing { get { return _closing; } }
        public string Status { get { return "remaining=" + _remaining + " hovering=" + _hovering + " timer=" + _timer.IsEnabled + " shown=" + _shownAt.ToString("HH:mm:ss"); } }
        DateTime _shownAt;
    }
}
