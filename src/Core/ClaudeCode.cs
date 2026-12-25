using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Glide.Core
{
    public enum ClaudeState { Ready, Missing, TooOld, SignedOut, NotThePlan, Unclear }

    /// <summary>Whether Claude Code can be used, and what to tell the user about it.</summary>
    public sealed class ClaudeStatus
    {
        public readonly ClaudeState State;
        public readonly string Message;
        public ClaudeStatus(ClaudeState state, string message) { State = state; Message = message; }
        public bool IsReady { get { return State == ClaudeState.Ready; } }
    }

    /// <summary>
    /// Anthropic's own Claude Code program on this PC. Glide runs it unchanged. The user signs in to it in
    /// Anthropic's own flow, and Glide never reads, copies or stores that sign-in.
    /// </summary>
    public sealed class ClaudeCode
    {
        /// <summary>The first version with Claude Opus 5.6.</summary>
        public static readonly Version Oldest = new Version(2, 1, 354);

        /// <summary>
        /// Variables that steer Claude Code. Some hold API keys or point to other paid services, so none of
        /// those set on this PC is passed on. What Glide wants is set afresh.
        /// </summary>
        private static readonly Regex Steering = new Regex("^(CLAUDE|ANTHROPIC|MCP_|DISABLE_|ENABLE_|AWS_|GOOGLE_|MAX_)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public readonly string FileName;
        public readonly Version Version;
        /// <summary>Lets tests use a stand-in for Anthropic's servers. The app never sets it.</summary>
        public Action<StringDictionary> ForTests;

        private ClaudeCode(string fileName, Version version) { FileName = fileName; Version = version; }

        // ----- finding it -----

        /// <summary>The first copy that is new enough, else any copy, else null.</summary>
        public static ClaudeCode Find() { return Choose(Places()); }

        public static ClaudeCode Choose(IEnumerable<string> files)
        {
            ClaudeCode old = null;
            foreach (string f in files)
            {
                ClaudeCode c = Look(f);
                if (c == null) continue;
                if (c.Version >= Oldest) return c;
                old = old ?? c;
            }
            return old;
        }

        private static ClaudeCode Look(string file)
        {
            try
            {
                if (!File.Exists(file)) return null;
                FileVersionInfo v = FileVersionInfo.GetVersionInfo(file);
                return v.ProductName == "Claude Code" ? new ClaudeCode(file, new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart)) : null;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        private static IEnumerable<string> Places()
        {
            foreach (string folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Select(f => f.Trim(' ', '"')))
                if (folder.Length > 2 && folder.IndexOfAny(Path.GetInvalidPathChars()) < 0 && folder[1] == ':') yield return Path.Combine(folder, "claude.exe");
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            yield return Path.Combine(home, ".local", "bin", "claude.exe");
            yield return Path.Combine(local, "Microsoft", "WinGet", "Links", "claude.exe");
            // The Claude app brings its own copy, in a folder named after the version.
            var copies = Below(Path.Combine(local, "Claude-Data"), "*", "claude-code", "*", "*").Concat(Below(Path.Combine(roaming, "Claude", "claude-code"), "*"));
            foreach (string f in copies.Select(f => Path.Combine(f, "claude.exe")).Select(Look).Where(c => c != null).OrderByDescending(c => c.Version).Select(c => c.FileName)) yield return f;
        }

        /// <summary>Folders below another one, level by level. "*" stands for any name.</summary>
        private static IEnumerable<string> Below(string folder, params string[] levels)
        {
            IEnumerable<string> now = new[] { folder };
            foreach (string level in levels)
            {
                string name = level;
                now = now.SelectMany(f =>
                {
                    try { return Directory.Exists(f) ? Directory.GetDirectories(f, name) : new string[0]; }
                    catch (IOException) { return new string[0]; }
                    catch (UnauthorizedAccessException) { return new string[0]; }
                });
            }
            return now;
        }

        // ----- running it -----

        /// <summary>A start of Claude Code that knows nothing of keys, other providers or settings on this PC.</summary>
        /// <param name="folder">A folder of the app's own, for Claude Code to work in.</param>
        public ProcessStartInfo Prepare(string arguments, string folder)
        {
            string work = Path.Combine(folder, "work"), none = Path.Combine(folder, "empty");
            Directory.CreateDirectory(work);
            Directory.CreateDirectory(none);
            var start = new ProcessStartInfo(FileName, arguments) { UseShellExecute = false, WorkingDirectory = work };
            StringDictionary e = start.EnvironmentVariables;
            foreach (string name in e.Keys.Cast<string>().Where(n => Steering.IsMatch(n)).ToList()) e.Remove(name);
            e["ANTHROPIC_CONFIG_DIR"] = none; // Hides a sign-in to the Claude Console, which is billed separately.
            e["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] = "1";
            e["CLAUDE_CODE_DISABLE_CLAUDE_MDS"] = "1";
            e["CLAUDE_CODE_DISABLE_AUTO_MEMORY"] = "1";
            e["CLAUDE_CODE_DISABLE_BACKGROUND_TASKS"] = "1";
            e["CLAUDE_CODE_DISABLE_NONSTREAMING_FALLBACK"] = "1"; // Every reply arrives in the form ReplyReader follows.
            e["CLAUDE_CODE_ENABLE_FINE_GRAINED_TOOL_STREAMING"] = "1"; // Each action arrives as soon as Claude has written it.
            e["CLAUDE_CODE_MAX_RETRIES"] = "6";
            // Claude keeps what it has read for five minutes instead of an hour, which costs 1.25 instead of 2 times the reading.
            // Within a task the next step follows in seconds, and after a longer rest a new conversation begins anyway.
            e["FORCE_PROMPT_CACHING_5M"] = "1";
            e["CLAUDE_CODE_MCP_AUTO_BACKGROUND_MS"] = "0"; // A step may wait for the user's approval for as long as it takes.
            e["CLAUDE_CODE_MCP_TOOL_IDLE_TIMEOUT"] = "0";
            e["MAX_MCP_OUTPUT_TOKENS"] = "200000"; // Room for the pictures.
            if (ForTests != null) ForTests(e);
            return start;
        }

        /// <summary>Joins arguments so that a Windows program gets each of them back unchanged.</summary>
        public static string CommandLine(params string[] arguments)
        {
            return string.Join(" ", arguments.Select(a => a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '\n', '"' }) < 0 ? a
                : "\"" + Regex.Replace(Regex.Replace(a, "(\\\\*)\"", "$1$1\\\""), "(\\\\+)$", "$1$1") + "\""));
        }

        // ----- the sign-in -----

        /// <summary>Asks Claude Code how it is signed in. Takes about a tenth of a second and needs no internet.</summary>
        public static ClaudeStatus Check(ClaudeCode program, string folder)
        {
            if (program == null) return new ClaudeStatus(ClaudeState.Missing, "Claude Code was not found on this PC. It comes with the Claude desktop app, or you can install it on its own.");
            if (program.Version < Oldest) return new ClaudeStatus(ClaudeState.TooOld, "Glide needs Claude Code " + Oldest + " or later. This PC has " + program.Version + ". Update the Claude desktop app, then try again.");
            return Judge(program.Ask("auth status", folder));
        }

        /// <summary>Only a sign-in with the plan counts. Anything that is billed on its own is refused.</summary>
        public static ClaudeStatus Judge(string answer)
        {
            IDictionary<string, object> d = null;
            try { d = Json.ReadObject(answer ?? ""); } catch (ProtocolException) { }
            object signedIn = Json.Get(d, "loggedIn");
            if (!(signedIn is bool)) return new ClaudeStatus(ClaudeState.Unclear, "Claude Code did not answer when asked how it is signed in. Try again.");
            if (!(bool)signedIn) return new ClaudeStatus(ClaudeState.SignedOut, "Claude Code is not signed in yet. Press \u201CSign in\u201D, then sign in to Claude in your browser with the account that has your plan.");
            string method = Json.Str(d, "authMethod");
            if ((method == "claude.ai" || method == "oauth_token") && Json.Str(d, "apiProvider") == "firstParty" && Json.Get(d, "apiKeySource") == null)
            {
                // Names the plan, so that the user can see whether this is the right account.
                string plan = Json.Str(d, "subscriptionType") ?? "";
                return new ClaudeStatus(ClaudeState.Ready, "Ready. Claude Code is signed in with your Claude " + (Regex.IsMatch(plan, "^[a-z]{2,12}$") ? char.ToUpperInvariant(plan[0]) + plan.Substring(1) + " " : "") + "plan.");
            }
            return new ClaudeStatus(ClaudeState.NotThePlan, "Claude Code is set up with an API key or another provider, which is billed separately. Press \u201CSign in\u201D to use your Claude plan instead. If this message stays, remove the key from Claude Code\u2019s own settings.");
        }

        private string Ask(string arguments, string folder)
        {
            try
            {
                ProcessStartInfo p = Prepare(arguments, folder);
                p.CreateNoWindow = p.RedirectStandardInput = p.RedirectStandardOutput = p.RedirectStandardError = true;
                p.StandardOutputEncoding = p.StandardErrorEncoding = new UTF8Encoding(false);
                using (Process c = Process.Start(p))
                {
                    c.StandardInput.Close();
                    Task<string> output = c.StandardOutput.ReadToEndAsync();
                    c.StandardError.ReadToEndAsync();
                    if (c.WaitForExit(20000)) return output.Result;
                    c.Kill();
                    return null;
                }
            }
            catch (Win32Exception) { return null; }
            catch (InvalidOperationException) { return null; }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        /// <summary>Opens a window in which Claude Code signs the user in with their plan, through their browser.</summary>
        public Process StartSignIn(string folder) { return Process.Start(InWindow("auth login --claudeai", folder)); }

        /// <summary>Makes Claude Code forget the sign-in on this PC.</summary>
        public void SignOut(string folder) { Ask("auth logout", folder); }

        /// <summary>The window closes when all went well, and otherwise stays open so that the reason can be read.</summary>
        public ProcessStartInfo InWindow(string arguments, string folder)
        {
            ProcessStartInfo p = Prepare("/d /s /c \"\"" + FileName + "\" " + arguments + " || pause\"", folder);
            p.FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            return p;
        }
    }

    /// <summary>Processes that end together: at once when disposed, and also if Glide itself crashes.</summary>
    public sealed class ProcessGroup : IDisposable
    {
        private readonly object _gate = new object();
        private IntPtr _job;

        public ProcessGroup()
        {
            _job = Native.CreateJobObject(IntPtr.Zero, null);
            var limits = new Native.JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            limits.Basic.LimitFlags = Native.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            if (_job == IntPtr.Zero || !Native.SetInformationJobObject(_job, Native.JobObjectExtendedLimitInformation, ref limits, Marshal.SizeOf(limits))) throw new Win32Exception();
        }

        /// <summary>Adds a process. Whatever it starts from then on belongs to the group as well.</summary>
        public void Add(Process p) { if (!Native.AssignProcessToJobObject(_job, p.Handle)) throw new Win32Exception(); }

        public bool Contains(uint processId)
        {
            IntPtr p = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
            if (p == IntPtr.Zero) return false;
            try
            {
                bool inside;
                lock (_gate) return _job != IntPtr.Zero && Native.IsProcessInJob(p, _job, out inside) && inside;
            }
            finally { Native.CloseHandle(p); }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_job == IntPtr.Zero) return;
                Native.TerminateJobObject(_job, 1);
                Native.CloseHandle(_job);
                _job = IntPtr.Zero;
            }
        }
    }
}
