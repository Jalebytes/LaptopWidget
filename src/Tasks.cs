// Windows scheduled tasks that start the widget with administrator rights without a UAC prompt each time.
// The installer asks for permission once and creates them:
//   "LaptopWidget"          on demand: the shortcuts start the widget through it
//   "LaptopWidget at login" optional: starts the widget when you sign in
// Created from an XML definition because the defaults would stop the widget on battery and after 72 hours.
using System;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace LaptopWidget
{
    public static class Tasks
    {
        public const string MainTask = "LaptopWidget";
        public const string LoginTask = "LaptopWidget at login";

        static int Schtasks(string args, out string output)
        {
            var psi = new ProcessStartInfo("schtasks.exe", args)
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using (var p = Process.Start(psi))
            {
                output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                p.WaitForExit(15000);
                return p.HasExited ? p.ExitCode : -1;
            }
        }

        public static bool Exists(string name)
        {
            string o;
            try { return Schtasks("/query /tn \"" + name + "\"", out o) == 0; } catch { return false; }
        }

        /// start the widget through its task (works from a normal, non-admin process)
        public static bool Run(string name)
        {
            string o;
            try { return Schtasks("/run /tn \"" + name + "\"", out o) == 0; } catch { return false; }
        }

        public static bool Delete(string name)
        {
            string o;
            try { return Schtasks("/delete /tn \"" + name + "\" /f", out o) == 0; } catch { return false; }
        }

        /// create (or replace) a task that runs the widget with highest privileges as the current user; needs admin
        public static bool Create(string name, string exePath, string arguments, bool atLogon, out string error)
        {
            error = null;
            string user = WindowsIdentity.GetCurrent().Name;
            string trigger = atLogon
                ? "<Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + SecurityElement.Escape(user) + "</UserId><Delay>PT10S</Delay></LogonTrigger></Triggers>"
                : "<Triggers/>";
            string xml =
"<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
"<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
"  <RegistrationInfo><Description>Laptop Widget: temperatures, battery, CPU load and memory.</Description></RegistrationInfo>\r\n" +
"  " + trigger + "\r\n" +
"  <Principals><Principal id=\"Author\"><UserId>" + SecurityElement.Escape(user) + "</UserId>" +
"<LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\r\n" +
"  <Settings>\r\n" +
"    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
"    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
"    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
"    <AllowHardTerminate>true</AllowHardTerminate>\r\n" +
"    <StartWhenAvailable>false</StartWhenAvailable>\r\n" +
"    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\r\n" +
"    <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>\r\n" +
"    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n" +
"    <Enabled>true</Enabled>\r\n" +
"    <Hidden>false</Hidden>\r\n" +
"    <RunOnlyIfIdle>false</RunOnlyIfIdle>\r\n" +
"    <WakeToRun>false</WakeToRun>\r\n" +
"    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
"    <Priority>6</Priority>\r\n" +
"  </Settings>\r\n" +
"  <Actions Context=\"Author\"><Exec><Command>" + SecurityElement.Escape(exePath) + "</Command>" +
"<Arguments>" + SecurityElement.Escape(arguments ?? "") + "</Arguments>" +
"<WorkingDirectory>" + SecurityElement.Escape(Path.GetDirectoryName(exePath)) + "</WorkingDirectory></Exec></Actions>\r\n" +
"</Task>\r\n";
            string tmp = Path.Combine(Path.GetTempPath(), "LaptopWidget-task-" + Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                File.WriteAllText(tmp, xml, Encoding.Unicode);
                string o;
                int rc = Schtasks("/create /tn \"" + name + "\" /xml \"" + tmp + "\" /f", out o);
                if (rc != 0) error = o.Trim();
                return rc == 0;
            }
            catch (Exception ex) { error = ex.Message; return false; }
            finally { try { File.Delete(tmp); } catch { } }
        }
    }
}
