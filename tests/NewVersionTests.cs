using System;
using System.CodeDom.Compiler;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;

namespace Glide.Tests
{
    /// <summary>
    /// A new version takes over the next time Glide starts. Tried with two little programs in a folder of their own, made
    /// of the same source as Glide's. They only say who they are, and open nothing.
    /// </summary>
    [Suite]
    public static class NewVersionTests
    {
        private static readonly string[] Files = { "Glide.Core.dll", "Glide.exe", "GlideSandbox.exe", "Glide.exe.config", "GlideSandbox.exe.config" };

        private static string Folder()
        {
            string bin = Temp.Folder();
            foreach (string part in new[] { "", "new" })
            {
                string to = Directory.CreateDirectory(Path.Combine(bin, part)).FullName, who = part.Length == 0 ? "old" : "new";
                foreach (string f in Files) File.WriteAllText(Path.Combine(to, f), f.EndsWith(".config") ? "<configuration/>" : who);
                Make(Path.Combine(to, "Glide.exe"), who);
            }
            return bin;
        }

        private static void Make(string file, string who)
        {
            string project = Path.GetDirectoryName(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location));
            string main = "static class P { static void Main(string[] a) { if (a.Length > 0 && a[0] == \"--stay\") { System.Console.In.ReadLine(); return; }" +
                "bool gone = Glide.App.NewVersion.Begin(a); if (!gone) System.IO.File.AppendAllText(System.IO.Path.Combine(System.AppDomain.CurrentDomain.BaseDirectory, \"said.txt\"), \"" + who + "(\" + string.Join(\"|\", a) + \")\"); } }";
            using (var compiler = CodeDomProvider.CreateProvider("CSharp"))
            {
                var made = compiler.CompileAssemblyFromSource(new CompilerParameters(new[] { "System.dll", "System.Core.dll" }, file) { GenerateExecutable = true },
                    File.ReadAllText(Path.Combine(project, "src", "App", "NewVersion.cs")), main);
                Check.That(!made.Errors.HasErrors, "compiles: " + string.Join(" ", made.Errors.Cast<CompilerError>()));
            }
        }

        private static Process Start(string bin, string args)
        {
            return Process.Start(new ProcessStartInfo(Path.Combine(bin, "Glide.exe"), args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true });
        }

        /// <summary>Starts it and returns what the one that is Glide in the end has said.</summary>
        private static string Said(string bin, string args = "")
        {
            string file = Path.Combine(bin, "said.txt");
            File.Delete(file);
            using (Process p = Start(bin, args)) p.WaitForExit(15000);
            for (int i = 0; i < 500; i++)
            {
                try { if (File.Exists(file)) return File.ReadAllText(file); } catch (IOException) { }
                System.Threading.Thread.Sleep(10);
            }
            return "nothing";
        }

        private static string State(string bin) { return File.ReadAllText(Path.Combine(bin, "Glide.Core.dll")) + (Directory.Exists(Path.Combine(bin, "new")) ? ", one waits" : ""); }

        public static void TakesOverByItself()
        {
            string bin = Folder();
            Check.Equal("new(--data|C:\\two words)", Said(bin, "--data \"C:\\two words\""), "the new one, with the same arguments");
            Check.Equal("new", State(bin), "every file is new");
            System.Threading.Thread.Sleep(300);
            Check.Equal("new()", Said(bin), "and so is the next start");
            Check.That(!Directory.Exists(Path.Combine(bin, "old")), "nothing is left behind");
        }

        public static void ChangesAllOrNothing()
        {
            string bin = Folder();
            File.Delete(Path.Combine(bin, "new", "GlideSandbox.exe.config"));
            Check.Equal("old()", Said(bin), "a version that is still being built");
            File.WriteAllText(Path.Combine(bin, "new", "GlideSandbox.exe.config"), "<configuration/>");
            using (File.Open(Path.Combine(bin, "new", "GlideSandbox.exe"), FileMode.Open, FileAccess.Read, FileShare.Read))
                Check.Equal("old()", Said(bin), "one file cannot be moved");
            Check.Equal("old, one waits", State(bin), "everything is back in its place");
            Check.Equal("new()", Said(bin), "the next time it works");
        }

        public static void WaitsForTheOneThatIsOpen()
        {
            string bin = Folder();
            using (Process open = Start(bin, "--stay"))
            {
                Check.Equal("old()", Said(bin), "two versions never run side by side");
                using (Process again = Start(bin, "--again"))
                {
                    System.Threading.Thread.Sleep(500);
                    Check.Equal("old, one waits", State(bin), "waits");
                    File.Delete(Path.Combine(bin, "said.txt"));
                    open.StandardInput.WriteLine();
                    open.WaitForExit(5000);
                    again.WaitForExit(15000);
                }
            }
            for (int i = 0; i < 500 && !File.Exists(Path.Combine(bin, "said.txt")); i++) System.Threading.Thread.Sleep(10);
            Check.Equal("new", State(bin), "and changes over as soon as it has ended");
        }
    }
}
