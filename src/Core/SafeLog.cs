using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Glide.Core
{
    /// <summary>Removes anything that looks like a secret. A second line of defence: nothing here should contain one.</summary>
    public static class Redactor
    {
        private static readonly Regex Secrets = new Regex(
            @"\bsk-[A-Za-z0-9_\-]{8,}|\bgh[pousr]_[A-Za-z0-9]{12,}|\bAKIA[0-9A-Z]{12,}|\bxox[abprs]-[A-Za-z0-9\-]{8,}|\beyJ[A-Za-z0-9_\-\.]{16,}|" +
            @"(?<=\bBearer\s)\S+|(?<=\b(x-api-key|password|api[_ ]key|token)\s*[:=]\s*)\S+|[A-Za-z0-9+/_\-]{40,}={0,2}",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Email = new Regex(@"[A-Z0-9._%+\-]+@[A-Z0-9.\-]+\.[A-Z]{2,}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return Email.Replace(Secrets.Replace(s, "[hidden]"), "[email]");
        }
    }

    /// <summary>
    /// A small technical log: what kind of thing happened and how it was judged, never what it was about.
    /// Callers pass event names, rule names and counts. Instructions, typed text, window titles,
    /// screenshots and keys are never passed in.
    /// </summary>
    public sealed class SafeLog
    {
        private const long MaxBytes = 1000000;
        private readonly object _gate = new object();
        private readonly string _path;

        /// <summary>With a null path nothing is written.</summary>
        public SafeLog(string path) { _path = path; }

        public void Event(string name, params object[] pairs)
        {
            if (_path == null) return;
            var entry = new Dictionary<string, object>();
            entry["time"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
            entry["event"] = name;
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                object v = pairs[i + 1];
                if (v == null) continue;
                entry[(string)pairs[i]] = v is bool || v is int || v is long || v is double ? v : TargetInfo.Shorten(Redactor.Clean(v.ToString()), 80);
            }
            string line = Json.Write(entry) + "\r\n";
            lock (_gate)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(_path));
                    var info = new FileInfo(_path);
                    if (info.Exists && info.Length > MaxBytes)
                    {
                        string old = _path + ".old";
                        File.Delete(old);
                        File.Move(_path, old);
                    }
                    File.AppendAllText(_path, line, new UTF8Encoding(false));
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
