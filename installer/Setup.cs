// Laptop Widget installer / uninstaller. Asks for administrator permission once (its manifest), then:
//   - copies the app to C:\Program Files\Laptop Widget
//   - installs the PawnIO driver unless it's already there: downloads PawnIO's official, signed installer from its
//     GitHub release (not bundled: Laptop Widget doesn't redistribute PawnIO), checks it, and runs it silently
//   - creates the scheduled task(s) that start the widget with admin rights without a prompt each time
//   - creates Start menu / desktop shortcuts and an entry in Windows' installed apps (with this file as uninstaller)
// Run with /uninstall to remove it.
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using System.ServiceProcess;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;

namespace LaptopWidget.Setup
{
    static class Program
    {
        public const string AppName = "Laptop Widget";
        public const string Version = LaptopWidget.AppInfo.Version;
        public static string InstallDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), AppName); } }
        public static string ExePath { get { return Path.Combine(InstallDir, "LaptopWidget.exe"); } }
        const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\LaptopWidget";

        [STAThread]
        static int Main(string[] args)
        {
            var app = new Application();
            if (args.Any(a => a.Equals("/uninstall", StringComparison.OrdinalIgnoreCase))) return Uninstall();
            int v = Array.FindIndex(args, a => a.Equals("/verify-pawnio-download", StringComparison.OrdinalIgnoreCase));
            if (v >= 0 && v + 1 < args.Length) return VerifyPawnIoDownload(args[v + 1], v + 2 < args.Length ? args[v + 2] : BuildInfo.PawnIoUrl);
            app.Run(new SetupWindow());
            return 0;
        }

        // ---------------- install steps ----------------
        public static void StopRunningWidget()
        {
            foreach (Process p in Process.GetProcessesByName("LaptopWidget"))
            {
                try { p.Kill(); p.WaitForExit(3000); } catch { }
                finally { p.Dispose(); }
            }
        }

        public static void CopyFiles()
        {
            Directory.CreateDirectory(InstallDir);
            using (Stream zs = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"))
            using (var zip = new ZipArchive(zs, ZipArchiveMode.Read))
                foreach (ZipArchiveEntry e in zip.Entries)
                {
                    if (string.IsNullOrEmpty(e.Name)) continue;
                    // never write outside the install folder, whatever the archive contains ("zip slip")
                    string root = Path.GetFullPath(InstallDir).TrimEnd('\\') + "\\";
                    string dest = Path.GetFullPath(Path.Combine(root, e.FullName));
                    if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("unexpected path in the installer payload: " + e.FullName);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    e.ExtractToFile(dest, true);
                }
            // this setup program doubles as the uninstaller
            string self = Assembly.GetExecutingAssembly().Location;
            string uninst = Path.Combine(InstallDir, "Uninstall.exe");
            if (!string.Equals(self, uninst, StringComparison.OrdinalIgnoreCase)) File.Copy(self, uninst, true);
        }

        public static bool PawnIoInstalled()
        {
            try { using (var sc = new ServiceController("PawnIO")) { var _ = sc.Status; return true; } } catch { return false; }
        }

        /// downloads PawnIO's official installer and runs it silently; returns null on success, else a message
        public static string InstallPawnIo()
        {
            // Saved into the install folder (under Program Files: only administrators can write there), not the user's
            // temp folder, so no other program running as the user can swap the file before it runs with admin rights.
            // While it's checked and run, the file stays open with writes and deletes denied. It must match the SHA-256
            // of the official release that this installer was built for, and carry PawnIO's author's signature.
            string dir = Path.Combine(InstallDir, "setup-temp");
            Directory.CreateDirectory(dir);
            string tmp = Path.Combine(dir, "PawnIO_setup.exe");
            FileStream hold = null;
            try
            {
                string err = Download(BuildInfo.PawnIoUrl, tmp, 30 * 1024 * 1024);
                if (err != null)
                    return "the PawnIO driver couldn't be downloaded (" + err + "). Temperatures need it: install it later from " +
                           "https://pawnio.eu (or run this installer again when you're online), then restart the widget";
                hold = new FileStream(tmp, FileMode.Open, FileAccess.Read, FileShare.Read);
                string hash;
                using (var sha = System.Security.Cryptography.SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(hold)).Replace("-", "");
                if (!string.Equals(hash, BuildInfo.PawnIoSha256, StringComparison.OrdinalIgnoreCase))
                    return "the downloaded PawnIO installer doesn't match the official release this installer expects, so it was not run";
                string subject;
                try { subject = X509Certificate.CreateFromSignedFile(tmp).Subject; } catch { subject = ""; }
                if (subject.IndexOf("namazso", StringComparison.OrdinalIgnoreCase) < 0) return "the PawnIO installer's signature could not be checked, so it was not run";
                using (var p = Process.Start(new ProcessStartInfo(tmp, "-install -silent") { UseShellExecute = false, CreateNoWindow = true }))
                {
                    p.WaitForExit(180000);
                    if (!p.HasExited) return "the PawnIO installer did not finish";
                    if (p.ExitCode == 3010 || p.ExitCode == 1641) return "PawnIO installed; Windows needs a restart before temperatures appear";
                    if (p.ExitCode != 0) return "the PawnIO installer failed (code " + p.ExitCode + ")";
                }
                return null;
            }
            finally
            {
                if (hold != null) hold.Dispose();
                try { File.Delete(tmp); } catch { }
                try { Directory.Delete(dir); } catch { }
            }
        }

        /// self-test (used by CI): download PawnIO's installer and check its SHA-256 and signature, without running it.
        /// Writes pawnio-check.txt into <dir>; exit code 0 = downloaded and verified.
        static int VerifyPawnIoDownload(string dir, string url)
        {
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "PawnIO_setup.exe"), report;
            int code = 1;
            string err = Download(url, file, 30 * 1024 * 1024);
            if (err != null) report = "download failed: " + err;
            else
            {
                string hash;
                using (var f = File.OpenRead(file)) using (var sha = System.Security.Cryptography.SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "");
                string subject; try { subject = X509Certificate.CreateFromSignedFile(file).Subject; } catch { subject = "(none)"; }
                bool ok = string.Equals(hash, BuildInfo.PawnIoSha256, StringComparison.OrdinalIgnoreCase) && subject.IndexOf("namazso", StringComparison.OrdinalIgnoreCase) >= 0;
                report = (ok ? "verified" : "MISMATCH") + ": " + new FileInfo(file).Length + " bytes, SHA-256 " + hash + " (expected " + BuildInfo.PawnIoSha256 + "), signer " + subject;
                code = ok ? 0 : 2;
            }
            try { File.Delete(file); } catch { }
            File.WriteAllText(Path.Combine(dir, "pawnio-check.txt"), url + "\r\n" + report + "\r\n");
            return code;
        }

        /// HTTPS download with a timeout and a size limit; returns null on success, else a short reason
        public static string Download(string url, string dest, long maxBytes)
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.UserAgent = "LaptopWidget-Setup/" + Version;
                req.Timeout = 60000; req.ReadWriteTimeout = 60000;
                req.AllowAutoRedirect = true; req.MaximumAutomaticRedirections = 5;   // GitHub redirects release downloads to its file host
                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    if (resp.ResponseUri.Scheme != Uri.UriSchemeHttps) return "the download left HTTPS";
                    if (resp.StatusCode != HttpStatusCode.OK) return "server answered " + (int)resp.StatusCode;
                    if (resp.ContentLength > maxBytes) return "the file is unexpectedly large";
                    using (Stream src = resp.GetResponseStream())
                    using (var f = File.Create(dest))
                    {
                        var buf = new byte[81920]; long total = 0; int n;
                        while ((n = src.Read(buf, 0, buf.Length)) > 0)
                        {
                            total += n;
                            if (total > maxBytes) return "the file is unexpectedly large";
                            f.Write(buf, 0, n);
                        }
                    }
                }
                return null;
            }
            catch (WebException ex) { return ex.Status == WebExceptionStatus.NameResolutionFailure ? "no internet connection" : ex.Message; }
            catch (Exception ex) { return ex.Message; }
        }

        static void Shortcut(string lnk, string target, string args, string description)
        {
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(t);
            object sc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
            Type st = sc.GetType();
            st.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { target });
            st.InvokeMember("Arguments", BindingFlags.SetProperty, null, sc, new object[] { args ?? "" });
            st.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { Path.GetDirectoryName(target) });
            st.InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { target + ",0" });
            st.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { description });
            st.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
        }

        static string StartMenuLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName + ".lnk"); } }
        static string DesktopLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk"); } }

        public static void CreateShortcuts(bool desktop)
        {
            Shortcut(StartMenuLink, ExePath, "", "Temperatures, battery, CPU load and memory");
            if (desktop) Shortcut(DesktopLink, ExePath, "", "Temperatures, battery, CPU load and memory");
            else if (File.Exists(DesktopLink)) File.Delete(DesktopLink);
        }

        public static void Register()
        {
            using (RegistryKey k = Registry.LocalMachine.CreateSubKey(UninstallKey))
            {
                k.SetValue("DisplayName", AppName);
                k.SetValue("DisplayVersion", Version);
                k.SetValue("Publisher", AppName);
                k.SetValue("DisplayIcon", ExePath + ",0");
                k.SetValue("InstallLocation", InstallDir);
                k.SetValue("UninstallString", "\"" + Path.Combine(InstallDir, "Uninstall.exe") + "\" /uninstall");
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                long kb = new DirectoryInfo(InstallDir).GetFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) / 1024;
                k.SetValue("EstimatedSize", (int)kb, RegistryValueKind.DWord);
            }
        }

        // ---------------- uninstall ----------------
        static int Uninstall()
        {
            if (MessageBox.Show("Remove " + AppName + "?\n\nThis also deletes its 24-hour CSV logs in " + InstallDir + "\\logs.",
                                AppName, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return 1;
            bool removeDriver = PawnIoInstalled() &&
                MessageBox.Show("Also remove the PawnIO driver?\n\nChoose No if other hardware tools (LibreHardwareMonitor, FanControl...) use it.",
                                AppName, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
            StopRunningWidget();
            LaptopWidget.Tasks.Delete(LaptopWidget.Tasks.MainTask);
            LaptopWidget.Tasks.Delete(LaptopWidget.Tasks.LoginTask);
            foreach (string l in new[] { StartMenuLink, DesktopLink }) try { if (File.Exists(l)) File.Delete(l); } catch { }
            try { Registry.LocalMachine.DeleteSubKeyTree(UninstallKey, false); } catch { }
            if (removeDriver)
            {
                string pawnUninst = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PawnIO", "uninstall.exe");
                try { if (File.Exists(pawnUninst)) using (var p = Process.Start(new ProcessStartInfo(pawnUninst, "-uninstall -silent") { UseShellExecute = false, CreateNoWindow = true })) p.WaitForExit(120000); } catch { }
            }
            // this program runs from the install folder: remove the folder after it exits
            Process.Start(new ProcessStartInfo("cmd.exe", "/c timeout /t 2 /nobreak >nul & rmdir /s /q \"" + InstallDir + "\"")
            { UseShellExecute = false, CreateNoWindow = true });
            MessageBox.Show(AppName + " was removed." + (removeDriver ? "" : "\nThe PawnIO driver was kept."), AppName, MessageBoxButton.OK, MessageBoxImage.Information);
            return 0;
        }
    }

    class SetupWindow : Window
    {
        const string Xaml = @"
<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' Padding='22,18'>
  <StackPanel>
    <TextBlock Text='Laptop Widget' FontSize='20' FontWeight='SemiBold'/>
    <TextBlock Text='CPU, battery and disk temperatures, power, CPU load and memory at a glance.' Opacity='0.7' Margin='0,2,0,14' TextWrapping='Wrap'/>
    <TextBlock TextWrapping='Wrap' Margin='0,0,0,12'>
      Installs to <Run x:Name='Dir' FontWeight='SemiBold'/>. Windows asks for permission once, now; after that the widget starts
      with the rights it needs to read the sensors without asking again.
    </TextBlock>
    <CheckBox x:Name='Pawn' IsChecked='True' Margin='0,3'>
      <TextBlock TextWrapping='Wrap'><Run x:Name='PawnText' Text='Install the PawnIO driver (needed for CPU, battery and disk temperatures). Downloads its official, signed installer (3.4 MB) from PawnIO&#8217;s GitHub page, checks it and runs it.'/></TextBlock>
    </CheckBox>
    <CheckBox x:Name='Login' IsChecked='True' Content='Open at login' Margin='0,3'/>
    <CheckBox x:Name='Background' Content='Start in the background (only the tray icon; click it to show the widget)' Margin='0,3'/>
    <CheckBox x:Name='Desktop' IsChecked='True' Content='Desktop shortcut' Margin='0,3'/>
    <CheckBox x:Name='Weather' IsChecked='True' Margin='0,3'>
      <TextBlock TextWrapping='Wrap'>Show the local outdoor weather. This is the only feature that uses the internet: it looks up your approximate location from your IP address (ipwho.is) and the weather for it (Open-Meteo). You can switch it off later from the widget's menu.</TextBlock>
    </CheckBox>
    <TextBlock x:Name='Status' Margin='0,14,0,0' TextWrapping='Wrap' Opacity='0.8'/>
    <DockPanel Margin='0,16,0,0' LastChildFill='False'>
      <Button x:Name='Install' Content='Install' Padding='22,5' IsDefault='True' DockPanel.Dock='Right' Margin='8,0,0,0'/>
      <Button x:Name='Cancel' Content='Cancel' Padding='14,5' IsCancel='True' DockPanel.Dock='Right'/>
    </DockPanel>
  </StackPanel>
</Border>";

        readonly CheckBox _pawn, _login, _background, _desktop, _weather;
        readonly TextBlock _status;
        readonly Button _install, _cancel;
        bool _done;

        public SetupWindow()
        {
            Title = "Laptop Widget Setup";
            Width = 500; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"); FontSize = 13;
            var root = (Border)XamlReader.Parse(Xaml);
            Content = root;
            ((System.Windows.Documents.Run)root.FindName("Dir")).Text = Program.InstallDir;
            _pawn = (CheckBox)root.FindName("Pawn"); _login = (CheckBox)root.FindName("Login");
            _background = (CheckBox)root.FindName("Background"); _desktop = (CheckBox)root.FindName("Desktop");
            _weather = (CheckBox)root.FindName("Weather");
            _status = (TextBlock)root.FindName("Status");
            _install = (Button)root.FindName("Install"); _cancel = (Button)root.FindName("Cancel");
            if (Program.PawnIoInstalled())
            {
                _pawn.IsChecked = true; _pawn.IsEnabled = false;
                ((System.Windows.Documents.Run)root.FindName("PawnText")).Text = "PawnIO driver: already installed";
            }
            _install.Click += (s, e) => { if (_done) Launch(); else Install(); };
            _cancel.Click += (s, e) => Close();
        }

        void Say(string text) { Dispatcher.Invoke(new Action(() => _status.Text = text)); }

        void Install()
        {
            bool pawn = _pawn.IsEnabled && _pawn.IsChecked == true, login = _login.IsChecked == true,
                 background = _background.IsChecked == true, desktop = _desktop.IsChecked == true, weather = _weather.IsChecked == true;
            _install.IsEnabled = false; _cancel.IsEnabled = false;
            foreach (var c in new[] { _pawn, _login, _background, _desktop, _weather }) c.IsEnabled = false;
            new Thread(() =>
            {
                string warning = null;
                try
                {
                    Say("Closing a running widget..."); Program.StopRunningWidget();
                    Say("Copying files..."); Program.CopyFiles();
                    if (pawn) { Say("Downloading and installing the PawnIO driver..."); warning = Program.InstallPawnIo(); }
                    Say("Setting up start-up without prompts...");
                    string err;
                    string args = "--no-elevate";
                    if (!LaptopWidget.Tasks.Create(LaptopWidget.Tasks.MainTask, Program.ExePath, args, false, out err)) throw new Exception("Could not create the start-up task: " + err);
                    if (login) { if (!LaptopWidget.Tasks.Create(LaptopWidget.Tasks.LoginTask, Program.ExePath, args, true, out err)) throw new Exception("Could not set up 'open at login': " + err); }
                    else LaptopWidget.Tasks.Delete(LaptopWidget.Tasks.LoginTask);
                    var st = LaptopWidget.Settings.Load(); st.StartHidden = background; st.WeatherEnabled = weather; st.Save();
                    Say("Creating shortcuts..."); Program.CreateShortcuts(desktop);
                    Program.Register();
                    Dispatcher.Invoke(new Action(() =>
                    {
                        _done = true;
                        _status.Text = "Installed." + (warning != null ? "\nNote: " + warning + "." : "") +
                                       "\nLogs (24-hour CSV): " + Path.Combine(Program.InstallDir, "logs") +
                                       "\nRemove it any time from Settings > Apps > Installed apps.";
                        _install.Content = "Launch"; _install.IsEnabled = true;
                        _cancel.Content = "Close"; _cancel.IsEnabled = true;
                    }));
                }
                catch (Exception ex)
                {
                    Dispatcher.Invoke(new Action(() =>
                    {
                        _status.Text = "Install failed: " + ex.Message;
                        _cancel.Content = "Close"; _cancel.IsEnabled = true;
                    }));
                }
            }) { IsBackground = true }.Start();
        }

        void Launch()
        {
            LaptopWidget.Tasks.Run(LaptopWidget.Tasks.MainTask);
            Close();
        }
    }
}
