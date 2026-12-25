using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Versioning;
using System.Threading;

[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace Glide.Tests
{
    /// <summary>Marks a class whose public methods are tests.</summary>
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class SuiteAttribute : Attribute
    {
        /// <summary>Moves the real mouse and keyboard, inside the practice window only.</summary>
        public bool Live;
        /// <summary>Measures how much Glide takes of the PC. Nothing else may run at the same time.</summary>
        public bool Speed;
        /// <summary>How many of its tests may run at the same time. Only for tests that share nothing.</summary>
        public int Parts = 1;
    }

    public sealed class SkipException : Exception { public SkipException(string m) : base(m) { } }

    public static class Check
    {
        public static void That(bool ok, string what) { if (!ok) throw new Exception(what); }
        public static void Equal(object expected, object actual, string what)
        {
            if (!Equals(expected, actual)) throw new Exception(what + ": expected <" + expected + "> but got <" + actual + ">");
        }
        public static void Contains(string part, string all, string what) { if (all == null || all.IndexOf(part, StringComparison.Ordinal) < 0) throw new Exception(what + ": <" + Short(part) + "> not found in <" + Short(all) + ">"); }
        private static string Short(string s) { return s == null || s.Length <= 1500 ? s : s.Substring(0, 700) + " [...] " + s.Substring(s.Length - 700); }
        public static void Lacks(string part, string all, string what) { if (all != null && all.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0) throw new Exception(what + ": found <" + part + ">"); }
        public static T Throws<T>(Action a, string what) where T : Exception
        {
            try { a(); }
            catch (T e) { return e; }
            catch (AggregateException e) { var inner = e.GetBaseException() as T; if (inner != null) return inner; throw; }
            throw new Exception(what + ": expected " + typeof(T).Name);
        }
    }

    /// <summary>Folders for one test run, deleted at the end of it.</summary>
    public static class Temp
    {
        private static readonly ConcurrentBag<string> Used = new ConcurrentBag<string>();

        public static string Folder()
        {
            string f = Path.Combine(Path.GetTempPath(), "glide-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(f);
            Used.Add(f);
            return f;
        }

        public static void DeleteAll()
        {
            foreach (string f in Used) try { Directory.Delete(f, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    public static class Runner
    {
        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Contains("--clipboard")) { Console.WriteLine(LongTextTests.OnAClipboardOfItsOwn()); return 0; }
            bool live = args.Contains("--live"), speed = args.Contains("--speed");
            string only = args.FirstOrDefault(a => !a.StartsWith("--"));
            var suites = Assembly.GetExecutingAssembly().GetTypes().OrderBy(t => t.Name).Where(t =>
            {
                var suite = (SuiteAttribute)Attribute.GetCustomAttribute(t, typeof(SuiteAttribute));
                return suite != null && suite.Live == live && suite.Speed == speed;
            }).ToList();
            var clock = Stopwatch.StartNew();
            // The safe suites do not depend on each other, so they run side by side. The live ones share one mouse.
            var threads = suites.SelectMany(t =>
            {
                int parts = ((SuiteAttribute)Attribute.GetCustomAttribute(t, typeof(SuiteAttribute))).Parts, left = parts;
                var next = new ConcurrentQueue<MethodInfo>(t.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly));
                return Enumerable.Range(0, parts).Select(part =>
                {
                    var th = new Thread(() =>
                    {
                        RunSuite(t, only, next);
                        // Runs whatever was filtered or failed, so that no test leaves a window behind.
                        MethodInfo finish = t.GetMethod("Finish", BindingFlags.NonPublic | BindingFlags.Static);
                        if (Interlocked.Decrement(ref left) == 0 && finish != null) finish.Invoke(null, null);
                    });
                    th.SetApartmentState(ApartmentState.STA);
                    return th;
                }).ToList();
            }).ToList();
            foreach (Thread th in threads) { th.Start(); if (live) Finish(th); }
            foreach (Thread th in threads) Finish(th);
            Temp.DeleteAll();
            Console.WriteLine();
            Console.WriteLine(_passed + " passed, " + _failed + " failed, " + _skipped + " skipped, in " + (clock.ElapsedMilliseconds / 1000.0).ToString("0.0") + " s");
            return _failed == 0 && _passed > 0 ? 0 : 1;
        }

        private static int _passed, _failed, _skipped;
        private static readonly ConcurrentDictionary<Thread, string> Running = new ConcurrentDictionary<Thread, string>();

        /// <summary>A test that hangs is named and ends the run.</summary>
        private static void Finish(Thread suite)
        {
            if (suite.Join(TimeSpan.FromMinutes(3))) return;
            Console.WriteLine("FAIL  no end after three minutes: " + string.Join(", ", Running.Values));
            Temp.DeleteAll();
            Environment.Exit(1);
        }

        /// <summary>Whichever thread is free takes the next test.</summary>
        private static void RunSuite(Type t, string only, ConcurrentQueue<MethodInfo> next)
        {
            MethodInfo m;
            while (next.TryDequeue(out m))
            {
                string name = t.Name + "." + m.Name;
                if (only != null && name.IndexOf(only, StringComparison.OrdinalIgnoreCase) < 0) continue;
                var clock = Stopwatch.StartNew();
                Running[Thread.CurrentThread] = name;
                try
                {
                    m.Invoke(null, null);
                    Interlocked.Increment(ref _passed);
                    Console.WriteLine("ok    " + name + "  (" + clock.ElapsedMilliseconds + " ms)");
                }
                catch (TargetInvocationException e)
                {
                    Exception real = e.InnerException is AggregateException ? e.InnerException.GetBaseException() : e.InnerException;
                    if (real is SkipException) { Interlocked.Increment(ref _skipped); Console.WriteLine("skip  " + name + ": " + real.Message); continue; }
                    Interlocked.Increment(ref _failed);
                    Console.WriteLine("FAIL  " + name + "\n      " + real.GetType().Name + ": " + real.Message + "\n" + real.StackTrace);
                }
            }
            string last;
            Running.TryRemove(Thread.CurrentThread, out last);
        }
    }
}