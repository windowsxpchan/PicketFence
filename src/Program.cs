using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("PicketFence")]
[assembly: AssemblyProduct("PicketFence")]
[assembly: AssemblyDescription("Tidy fences for your desktop icons")]
[assembly: AssemblyCopyright("MIT licence")]
[assembly: AssemblyVersion("1.3.0.0")]
[assembly: AssemblyFileVersion("1.3.0.0")]

namespace PicketFence
{
    internal static class Program
    {
        public const string RunningName = "PicketFence.Running";
        public const string ShowMessage = "PicketFence.ShowSettings";

        [STAThread]
        static int Main(string[] args)
        {
            Dictionary<string, string> opt = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < args.Length; i++)
                if (args[i].StartsWith("--")) opt[args[i]] = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : "";

            if (opt.ContainsKey("--restore")) { DesktopHost.ShowIcons(true); return 0; }

            if (opt.ContainsKey("--guard")) return Guard.Run(opt["--guard"]);
            if (opt.ContainsKey("--install") || opt.ContainsKey("--uninstall"))
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                return opt.ContainsKey("--install") ? Setup.Install(opt.ContainsKey("--quiet")) : Setup.Uninstall(opt.ContainsKey("--quiet"));
            }

            bool demo = opt.ContainsKey("--desktop");
            if (demo) Shell.DesktopOverride = Path.GetFullPath(opt["--desktop"]);
            if (opt.ContainsKey("--wallpaper")) Wallpaper.Override = Path.GetFullPath(opt["--wallpaper"]);

            string home = Path.GetDirectoryName(Application.ExecutablePath), dir;
            if (opt.ContainsKey("--data")) dir = Path.GetFullPath(opt["--data"]);
            else if (File.Exists(Path.Combine(home, "portable.txt"))) dir = Path.Combine(home, "Data");
            else dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PicketFence");

            bool first;
            using (Mutex one = new Mutex(true, demo ? "PicketFence.Demo" : RunningName, out first))
            {
                if (!first)
                {
                    Native.PostMessage(new IntPtr(0xFFFF), Native.RegisterWindowMessage(ShowMessage), IntPtr.Zero, IntPtr.Zero);
                    return 0;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Store store = new Store(dir);
                Log.File_ = Path.Combine(dir, "log.txt");
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { Log.Write("Unexpected error", e.Exception); };
                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
                {
                    Log.Write("Fatal error", e.ExceptionObject as Exception);
                    if (!demo) DesktopHost.ShowIcons(true); // never leave someone with an empty desktop
                };
                try
                {
                    if (!demo) Guard.Start();
                    Manager m = new Manager(store, demo, !demo && !opt.ContainsKey("--data") && !opt.ContainsKey("--no-autostart"), !demo);
                    if (opt.ContainsKey("--shot")) m.Shot(Path.GetFullPath(opt["--shot"]), Wallpaper.Override);
                    Application.Run(m);
                }
                finally { if (!demo) DesktopHost.ShowIcons(true); }
                GC.KeepAlive(one);
                return 0;
            }
        }
    }
}
