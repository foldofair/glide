using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace Glide.App
{
    /// <summary>
    /// A new version that build.cmd has put next to this one because Glide was open. Windows does not let anybody overwrite
    /// a program that runs, but it lets it be renamed, so Glide changes over by itself the next time it starts.
    /// This uses nothing of Glide.Core.dll, which is about to change as well.
    /// </summary>
    internal static class NewVersion
    {
        /// <summary>In this order build.cmd makes them. The last one is there only if everything has been built.</summary>
        private static readonly string[] Files = { "Glide.Core.dll", "Glide.exe", "GlideSandbox.exe", "Glide.exe.config", "GlideSandbox.exe.config" };
        private const string Again = "--again";

        private static string Bin { get { return AppDomain.CurrentDomain.BaseDirectory; } }
        private static string Fresh { get { return Path.Combine(Bin, "new"); } }

        public static bool IsWaiting { get { return Files.All(f => File.Exists(Path.Combine(Fresh, f))); } }

        /// <summary>Starts Glide once more. That one waits until this one has gone, and then changes over.</summary>
        public static void StartAgain() { Start(Environment.GetCommandLineArgs().Skip(1).Where(a => a != Again).Concat(new[] { Again })); }

        /// <summary>Changes over and starts the new version. False if there is none, or if this one is still in use.</summary>
        public static bool Begin(string[] args)
        {
            bool again = args.Contains(Again);
            string old = Path.Combine(Bin, "old");
            try
            {
                for (int i = 0; again && i < 100 && IsOpenElsewhere(); i++) Thread.Sleep(100);
                if (!IsWaiting)
                {
                    if (Directory.Exists(old)) Directory.Delete(old, true);
                    return false;
                }
                if (IsOpenElsewhere()) return false;
                if (Directory.Exists(old)) Directory.Delete(old, true);
                Directory.CreateDirectory(old);
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            int done = 0;
            try
            {
                for (; done < Files.Length; done++)
                {
                    string here = Path.Combine(Bin, Files[done]);
                    if (File.Exists(here)) File.Move(here, Path.Combine(old, Files[done]));
                    File.Move(Path.Combine(Fresh, Files[done]), here);
                }
                Directory.Delete(Fresh, true);
            }
            catch (Exception e)
            {
                if (!(e is IOException || e is UnauthorizedAccessException)) throw;
                if (done < Files.Length) { Undo(done, old); return false; }
            }
            Start(args.Where(a => a != Again));
            return true;
        }

        /// <summary>Two halves of different versions must never run together, so either all files change or none.</summary>
        private static void Undo(int from, string old)
        {
            for (int i = from; i >= 0; i--)
            {
                string here = Path.Combine(Bin, Files[i]), fresh = Path.Combine(Fresh, Files[i]), before = Path.Combine(old, Files[i]);
                try
                {
                    if (!File.Exists(before)) continue;
                    if (File.Exists(here)) File.Move(here, fresh);
                    File.Move(before, here);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static bool IsOpenElsewhere()
        {
            Process own = Process.GetCurrentProcess();
            string file = own.MainModule.FileName;
            return Process.GetProcessesByName(own.ProcessName).Any(p =>
            {
                using (p)
                {
                    try { return p.Id != own.Id && string.Equals(p.MainModule.FileName, file, StringComparison.OrdinalIgnoreCase); }
                    catch (Exception) { return !HasEnded(p); } // It has just ended, or it cannot be looked at.
                }
            });
        }

        private static bool HasEnded(Process p)
        {
            try { return p.HasExited; }
            catch (Exception) { return false; }
        }

        private static void Start(System.Collections.Generic.IEnumerable<string> args)
        {
            string line = string.Join(" ", args.Select(a => a.Length > 0 && a.IndexOf(' ') < 0 ? a : "\"" + a.TrimEnd('\\') + "\""));
            Process.Start(new ProcessStartInfo(Path.Combine(Bin, "Glide.exe"), line) { UseShellExecute = false });
        }
    }
}