using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace PicketFence
{
    /// <summary>Per-user install and uninstall. No administrator rights, nothing outside the user's profile.</summary>
    internal static class Setup
    {
        const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PicketFence";
        static string Target { get { return Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"), "PicketFence"); } }
        static string TargetExe { get { return Path.Combine(Target, "PicketFence.exe"); } }
        static string Shortcut { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "PicketFence.lnk"); } }

        public static int Install(bool quiet)
        {
            bool autostart = true;
            if (!quiet)
                using (SetupDialog d = new SetupDialog(File.Exists(TargetExe), Target))
                {
                    if (d.ShowDialog() != DialogResult.OK) return 1;
                    autostart = d.StartWithWindows;
                }
            else if (File.Exists(TargetExe)) autostart = SettingsForm.AutostartPath != null; // a quiet upgrade keeps the user's choice
            try
            {
                string source = Application.ExecutablePath;
                if (Shell.SamePath(source, TargetExe)) return 0;
                StopRunning();
                Directory.CreateDirectory(Target);
                CopyWhenFree(source, TargetExe);
                CopyWhenFree(source + ".config", TargetExe + ".config");
                MakeShortcut();
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(UninstallKey))
                {
                    k.SetValue("DisplayName", "PicketFence");
                    k.SetValue("DisplayVersion", Updates.Current.ToString(3));
                    k.SetValue("Publisher", "windowsxpchan");
                    k.SetValue("DisplayIcon", TargetExe);
                    k.SetValue("InstallLocation", Target);
                    k.SetValue("URLInfoAbout", Updates.Home);
                    k.SetValue("UninstallString", "\"" + TargetExe + "\" --uninstall");
                    k.SetValue("QuietUninstallString", "\"" + TargetExe + "\" --uninstall --quiet");
                    k.SetValue("EstimatedSize", (int)(new FileInfo(TargetExe).Length / 1024), RegistryValueKind.DWord);
                    k.SetValue("NoModify", 1, RegistryValueKind.DWord); k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                }
                SettingsForm.AutostartPath = autostart ? TargetExe : null;
                ProcessStartInfo si = new ProcessStartInfo(TargetExe, autostart ? "" : "--no-autostart");
                si.WorkingDirectory = Target; si.UseShellExecute = false;
                using (Process.Start(si)) { }
                return 0;
            }
            catch (Exception ex)
            {
                if (!quiet) MessageBox.Show("PicketFence couldn't be installed.\n\n" + ex.Message, "PicketFence setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 2;
            }
        }

        public static int Uninstall(bool quiet)
        {
            string layouts = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PicketFence");
            bool forget = false;
            if (!quiet)
                using (UninstallDialog d = new UninstallDialog())
                {
                    if (d.ShowDialog() != DialogResult.OK) return 1;
                    forget = d.DeleteLayouts;
                }
            StopRunning();
            DesktopHost.ShowIcons(true);
            string auto = SettingsForm.AutostartPath;
            if (auto != null && Shell.SamePath(auto, TargetExe)) SettingsForm.AutostartPath = null;
            if (File.Exists(Shortcut)) File.Delete(Shortcut);
            Registry.CurrentUser.DeleteSubKeyTree(UninstallKey + "\\"); // exists: we were started from it
            if (forget && Directory.Exists(layouts)) Shell.Recycle(IntPtr.Zero, new string[] { layouts });
            if (Shell.SamePath(Application.ExecutablePath, TargetExe))
            {
                // A running exe can't delete itself. Remove only our two files; rd leaves the folder if anything else is in it.
                ProcessStartInfo si = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                    "/c ping -n 4 127.0.0.1 >nul & del /q \"" + TargetExe + "\" \"" + TargetExe + ".config\" & rd \"" + Target + "\"");
                si.CreateNoWindow = true; si.UseShellExecute = false; si.WorkingDirectory = Environment.SystemDirectory;
                using (Process.Start(si)) { }
            }
            if (!quiet) MessageBox.Show("PicketFence has been removed and your normal desktop is back.", "PicketFence", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }

        /// <summary>Asks any running copy to save and close, then waits for it.</summary>
        static void StopRunning()
        {
            IntPtr h = IntPtr.Zero;
            while ((h = Native.FindWindowEx(IntPtr.Zero, h, null, "PicketFenceSink")) != IntPtr.Zero)
                Native.PostMessage(h, 0x16, new IntPtr(1), IntPtr.Zero); // WM_ENDSESSION, understood by every version
            for (int i = 0; i < 50 && Native.FindWindowEx(IntPtr.Zero, IntPtr.Zero, null, "PicketFenceSink") != IntPtr.Zero; i++) Thread.Sleep(100);
        }

        static void CopyWhenFree(string from, string to)
        {
            for (int i = 0; ; i++)
                try { File.Copy(from, to, true); return; }
                catch (IOException) { if (i == 50) throw; Thread.Sleep(100); }
                catch (UnauthorizedAccessException) { if (i == 50) throw; Thread.Sleep(100); }
        }

        static void MakeShortcut()
        {
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(t);
            object link = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { Shortcut });
            Type l = link.GetType();
            l.InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { TargetExe });
            l.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link, new object[] { Target });
            l.InvokeMember("Description", BindingFlags.SetProperty, null, link, new object[] { "Tidy fences for your desktop icons" });
            l.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
        }
    }

    /// <summary>
    /// A tiny second process that waits for the main one. If that is killed or crashes, Explorer's icons come straight back.
    /// </summary>
    internal static class Guard
    {
        public static void Start()
        {
            try
            {
                ProcessStartInfo si = new ProcessStartInfo(Application.ExecutablePath, "--guard " + Process.GetCurrentProcess().Id);
                si.UseShellExecute = false; si.WorkingDirectory = Path.GetDirectoryName(Application.ExecutablePath);
                using (Process.Start(si)) { }
            }
            catch (Exception ex) { Log.Write("Could not start the crash guard", ex); }
        }

        public static int Run(string pid)
        {
            int id;
            if (!int.TryParse(pid, out id)) return 1;
            try { using (Process p = Process.GetProcessById(id)) p.WaitForExit(); }
            catch (ArgumentException) { /* already gone */ }
            Thread.Sleep(300);
            bool alone;
            using (Mutex m = new Mutex(true, Program.RunningName, out alone))
                if (alone) { DesktopHost.ShowIcons(true); m.ReleaseMutex(); }
            return 0;
        }
    }

    /// <summary>Asks GitHub for the newest release. It only ever reports; nothing is downloaded or run.</summary>
    internal static class Updates
    {
        public const string Home = "https://github.com/windowsxpchan/PicketFence";
        public const string Download = Home + "/releases/latest";
        const string Api = "https://api.github.com/repos/windowsxpchan/PicketFence/releases/latest";

        public static Version Current { get { return Assembly.GetExecutingAssembly().GetName().Version; } }

        /// <summary>Calls back on the UI thread with the newest version, or null if GitHub couldn't be reached.</summary>
        public static void Check(Control ui, Action<Version> done)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                Version v = null;
                try
                {
                    ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // TLS 1.2, unnamed before .NET 4.5
                    HttpWebRequest r = (HttpWebRequest)WebRequest.Create(Api);
                    r.UserAgent = "PicketFence"; r.Accept = "application/vnd.github+json"; r.Timeout = 15000;
                    using (WebResponse w = r.GetResponse())
                    using (StreamReader s = new StreamReader(w.GetResponseStream())) v = ReleaseInfo.Parse(s.ReadToEnd());
                }
                catch (Exception ex) { Log.Write("Could not check for updates", ex); }
                try { ui.BeginInvoke(new MethodInvoker(delegate { done(v); })); }
                catch (InvalidOperationException) { /* closing */ }
            });
        }
    }

    internal sealed class SetupDialog : DialogBase
    {
        readonly CheckBox auto;
        public bool StartWithWindows { get { return auto.Checked; } }

        public SetupDialog(bool upgrade, string target) : base("PicketFence setup")
        {
            Heading((upgrade ? "Update to PicketFence " : "Install PicketFence ") + Updates.Current.ToString(3));
            Label l = new Label(); l.AutoSize = true; l.MaximumSize = new Size(380, 0);
            l.Text = "Installs just for you, with no administrator rights needed.\n\n" + target + (upgrade ? "\n\nYour fences and layouts are kept." : "");
            Grid.Controls.Add(l); Grid.SetColumnSpan(l, 2);
            auto = Tick("Start with Windows", !upgrade || SettingsForm.AutostartPath != null);
            Button ok = Btn(upgrade ? "Update" : "Install", null), no = Btn("Cancel", null);
            ok.DialogResult = DialogResult.OK; no.DialogResult = DialogResult.Cancel;
            Buttons(ok, no); AcceptButton = ok; CancelButton = no;
        }
    }

    internal sealed class UninstallDialog : DialogBase
    {
        readonly CheckBox forget;
        public bool DeleteLayouts { get { return forget.Checked; } }

        public UninstallDialog() : base("Remove PicketFence")
        {
            Heading("Remove PicketFence?");
            Label l = new Label(); l.AutoSize = true; l.MaximumSize = new Size(380, 0);
            l.Text = "Your normal desktop icons come back. None of your files are touched.";
            Grid.Controls.Add(l); Grid.SetColumnSpan(l, 2);
            forget = Tick("Also move my saved layouts to the Recycle Bin", false);
            Button ok = Btn("Remove", null), no = Btn("Cancel", null);
            ok.DialogResult = DialogResult.OK; no.DialogResult = DialogResult.Cancel;
            Buttons(ok, no); AcceptButton = ok; CancelButton = no;
        }
    }
}
