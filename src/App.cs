// Laptop Widget - entry point.
// Command line:
//   --background        start with only the tray icon (the widget is hidden until you click the icon)
//   --no-elevate        don't ask for admin (CPU / battery / disk temperatures will be unavailable)
//   --demo              simulated temperatures (for trying the look without hardware access)
//   --test <dir> <sec>  run <sec> seconds, then write state.txt and pictures into <dir> and exit
//   --force-critical    (with --test) very low temperature limits, to check the critical pop-up
//
// Starting: if the widget is already running, it is just shown. Otherwise, when installed, it starts through the
// "LaptopWidget" scheduled task (admin rights granted once at install, so no prompt); when not installed it asks for
// admin itself (and still runs without it if you say no).
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Windows;

namespace LaptopWidget
{
    static class Program
    {
        const string ShowEventName = "Global\\LaptopWidget.Show";
        static EventWaitHandle _showEvent;

        [STAThread]
        static int Main(string[] args)
        {
            // dependencies live next to the exe; ignore version mismatches between them
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
            {
                string dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                string path = Path.Combine(dir, new AssemblyName(e.Name).Name + ".dll");
                return File.Exists(path) ? Assembly.LoadFrom(path) : null;
            };

            int ut = Array.IndexOf(args, "--unit-tests");
            if (ut >= 0 && ut + 1 < args.Length) return UnitTests.Run(args[ut + 1]);
            int lt = Array.IndexOf(args, "--log-selftest");
            if (lt >= 0 && lt + 1 < args.Length) return LogSelfTest.Run(args[lt + 1]);

            bool noElevate = args.Contains("--no-elevate");
            bool demo = args.Contains("--demo");
            bool background = args.Contains("--background");
            string testDir = null; int testSec = 0;
            int ti = Array.IndexOf(args, "--test");
            if (ti >= 0 && ti + 2 < args.Length) { testDir = args[ti + 1]; int.TryParse(args[ti + 2], out testSec); noElevate = true; }

            if (testDir == null && !demo)
            {
                // already running? then just bring it up
                EventWaitHandle existing;
                if (EventWaitHandle.TryOpenExisting(ShowEventName, EventWaitHandleRights.Modify, out existing))
                {
                    if (!background) existing.Set();
                    existing.Dispose();
                    return 0;
                }
                if (!Native.IsAdmin() && !noElevate)
                {
                    // installed: start through the task (admin rights granted at install, no prompt)
                    if (Tasks.Exists(Tasks.MainTask) && Tasks.Run(Tasks.MainTask)) return 0;
                    // not installed: ask for admin; if declined, run without
                    try
                    {
                        Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, "--no-elevate" + (background ? " --background" : ""))
                        { UseShellExecute = true, Verb = "runas" });
                        return 0;
                    }
                    catch (Win32Exception) { }
                }
                CloseOldVersions();
                _showEvent = CreateShowEvent();
            }

            var settings = Settings.Load();
            if (testDir != null && args.Contains("--force-critical"))
            {
                // self-test of the critical pop-up: low limits in memory only (never saved)
                settings.CpuElevated = 25; settings.CpuCritical = 30; settings.BatElevated = 20; settings.BatCritical = 25;
                settings.DiskElevated = 25; settings.DiskCritical = 30;
            }
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var sampler = new Sampler(demo);   // battery temperature source is auto-detected
            CsvLog log = null;
            if (settings.LogEnabled && !demo)
            {
                try { log = new CsvLog(); sampler._log = log; } catch { log = null; }
            }
            sampler.Start();
            var win = new WidgetWindow(sampler, settings, testDir, testSec, log, background || (settings.StartHidden && testDir == null));

            // another launch asked us to show the widget
            if (_showEvent != null)
            {
                var t = new Thread(() =>
                {
                    while (_showEvent.WaitOne())
                        app.Dispatcher.BeginInvoke(new Action(win.ShowWidget));
                }) { IsBackground = true, Name = "show-signal" };
                t.Start();
            }
            app.Run();
            sampler.Dispose();
            if (log != null) log.Dispose();
            return 0;
        }

        /// a named signal that any process (also a non-admin one, like a shortcut) may set to show the widget
        static EventWaitHandle CreateShowEvent()
        {
            try
            {
                var sec = new EventWaitHandleSecurity();
                sec.AddAccessRule(new EventWaitHandleAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
                    EventWaitHandleRights.Synchronize | EventWaitHandleRights.Modify, AccessControlType.Allow));
                sec.AddAccessRule(new EventWaitHandleAccessRule(WindowsIdentity.GetCurrent().User, EventWaitHandleRights.FullControl, AccessControlType.Allow));
                bool created;
                return new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName, out created, sec);
            }
            catch { return null; }
        }

        // older copies that don't have the show-signal yet (earlier builds) and the old PowerShell version
        static void CloseOldVersions()
        {
            int me = Process.GetCurrentProcess().Id;
            foreach (Process p in Process.GetProcessesByName(Process.GetCurrentProcess().ProcessName))
            {
                try { if (p.Id != me) p.Kill(); } catch { }
                finally { p.Dispose(); }
            }
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name='powershell.exe'"))
                using (var results = searcher.Get())
                    foreach (ManagementObject mo in results)
                    {
                        string cmd = mo["CommandLine"] as string;
                        if (cmd != null && cmd.IndexOf("BatteryWidget.ps1", StringComparison.OrdinalIgnoreCase) >= 0)
                            try { using (var p = Process.GetProcessById(Convert.ToInt32(mo["ProcessId"]))) p.Kill(); } catch { }
                    }
            }
            catch { }
        }
    }
}
