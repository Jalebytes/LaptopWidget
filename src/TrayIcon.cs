// The single icon in the taskbar's notification area (tray). Left-click shows / hides the widget; right-click menu:
// thresholds, layout, open at login, start in background, open the logs folder, quit.
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

namespace LaptopWidget
{
    public sealed class TrayIcon : IDisposable
    {
        readonly NotifyIcon _icon;
        readonly WidgetWindow _win;
        ToolStripMenuItem _miLogin, _miBackground, _miVertical, _miHorizontal, _miWeather;

        public TrayIcon(WidgetWindow win)
        {
            _win = win;
            Icon ico;
            try { ico = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location); } catch { ico = SystemIcons.Application; }
            _icon = new NotifyIcon { Icon = ico, Text = "Laptop Widget " + AppInfo.Version, Visible = true };
            _icon.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) _win.ToggleWidget(); };

            var menu = new ContextMenuStrip();
            menu.Items.Add("Show / hide widget", null, (s, e) => _win.ToggleWidget());
            menu.Items.Add("Thresholds (temperature, CPU load, disk)...", null, (s, e) => _win.OpenThresholds());
            _miVertical = new ToolStripMenuItem("Vertical layout", null, (s, e) => { _win.SetLayoutFromTray(false); Sync(); });
            _miHorizontal = new ToolStripMenuItem("Horizontal layout", null, (s, e) => { _win.SetLayoutFromTray(true); Sync(); });
            menu.Items.Add(_miVertical); menu.Items.Add(_miHorizontal);
            menu.Items.Add(new ToolStripSeparator());
            _miLogin = new ToolStripMenuItem("Open at login", null, (s, e) => ToggleLogin());
            _miBackground = new ToolStripMenuItem("Start in background (tray only)", null, (s, e) =>
            {
                _win.CurrentSettings.StartHidden = !_win.CurrentSettings.StartHidden; _win.SaveSettings(); Sync();
            });
            menu.Items.Add(_miLogin); menu.Items.Add(_miBackground);
            _miWeather = new ToolStripMenuItem("Outdoor weather (uses the internet)", null, (s, e) => { _win.SetWeather(!_win.WeatherOn); Sync(); });
            menu.Items.Add(_miWeather);
            menu.Items.Add("Open logs folder (24-hour CSV)", null, (s, e) => OpenLogs());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Quit", null, (s, e) => _win.Quit());
            menu.Opening += (s, e) => Sync();
            _icon.ContextMenuStrip = menu;
        }

        void Sync()
        {
            _miLogin.Checked = Tasks.Exists(Tasks.LoginTask);
            _miLogin.Enabled = Native.IsAdmin();
            _miLogin.ToolTipText = Native.IsAdmin() ? "" : "Needs the widget to run with admin rights";
            _miBackground.Checked = _win.CurrentSettings.StartHidden;
            _miWeather.Checked = _win.WeatherOn;
            _miVertical.Checked = !_win.CurrentSettings.Horizontal;
            _miHorizontal.Checked = _win.CurrentSettings.Horizontal;
        }

        /// create / remove the task that starts the widget (with admin rights, no prompt) when you sign in
        void ToggleLogin()
        {
            if (Tasks.Exists(Tasks.LoginTask)) Tasks.Delete(Tasks.LoginTask);
            else
            {
                string err;
                if (!Tasks.Create(Tasks.LoginTask, Assembly.GetExecutingAssembly().Location, "--no-elevate", true, out err))
                    MessageBox.Show("Could not set up 'Open at login':\n" + err, "Laptop Widget", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            Sync();
        }

        void OpenLogs()
        {
            string folder = _win.LogFolder;
            if (folder == null || !Directory.Exists(folder)) { MessageBox.Show("The CSV log is turned off.", "Laptop Widget"); return; }
            _win.RefreshLog();   // last-24h.csv up to the last second
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true });
        }

        public void Dispose() { _icon.Visible = false; _icon.Dispose(); }
    }
}
