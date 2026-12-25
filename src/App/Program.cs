using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Windows;
using Glide.Core;

[assembly: AssemblyTitle("Glide")]
[assembly: AssemblyVersion("0.3.0.0")]
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace Glide.App
{
    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            // Claude Code starts this to reach the app that is already open. It needs no window.
            if (args.Length == 2 && args[0] == "--bridge") return Relay(args[1]);
            return Array.IndexOf(args, "--quit") < 0 && NewVersion.Begin(args) ? 0 : Open(args);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int Relay(string pipe) { return ToolBridge.Relay(pipe); }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int Open(string[] args)
        {
            // Settings and the log stay in the local profile, never in the project folder, which may be synced.
            string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Glide");
            int own = Array.IndexOf(args, "--data") + 1;
            bool first, quit = Array.IndexOf(args, "--quit") >= 0;
            if (own > 0 && own < args.Length) data = Path.GetFullPath(args[own]); else own = 0;
            string name = "Local\\GlideAssistant" + (own > 0 ? "-" + data.ToUpperInvariant().Replace('\\', '/') : "");
            // Only one at a time for the same data. Starting it again calls the one that is there.
            using (var single = new Mutex(true, name, out first))
            using (var call = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-call"))
            using (var end = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-quit"))
            {
                if (!first) { (quit ? end : call).Set(); return 0; }
                if (quit) return 0;
                var app = CreateApplication();
                var controller = new Controller(data);
                app.DispatcherUnhandledException += (s, e) =>
                {
                    // An unexpected fault must never leave the assistant acting on its own.
                    controller.Stop();
                    var known = e.Exception as AssistantException; // Its message is meant for the user.
                    controller.Log.Event("unexpected_error", "type", e.Exception.GetType().Name, "kind", known == null ? null : known.Kind, "at", e.Exception.TargetSite == null ? "" : e.Exception.TargetSite.Name);
                    e.Handled = true;
                    MessageBox.Show(known != null ? known.Message : "Something went wrong in the app (" + e.Exception.GetType().Name + "). Any running task was stopped.", "Glide");
                };
                controller.Open();
                ThreadPool.RegisterWaitForSingleObject(call, (s, late) => app.Dispatcher.BeginInvoke(new Action(controller.CallAgain)), null, -1, false);
                ThreadPool.RegisterWaitForSingleObject(end, (s, late) => app.Dispatcher.BeginInvoke(new Action(controller.Quit)), null, -1, true);
                return app.Run();
            }
        }

        public static Application CreateApplication()
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources = Ui.Load<ResourceDictionary>("Theme.xaml");
            return app;
        }
    }
}
