using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Glide.Core
{
    /// <summary>
    /// What the user has asked Glide to keep: lists with a name and an entry on each line, in a plain text file on this PC
    /// that they can read and change themselves. Whatever else is written there stays as it is.
    /// </summary>
    public sealed class Notebook
    {
        /// <summary>In characters. Claude gets all of it with the first message of a conversation.</summary>
        public const int MaxLength = 16000;
        private const string Usual = "Notes", Bullet = "- ";

        public readonly string File;
        private readonly object _gate = new object();

        public Notebook(string file) { File = file; }

        /// <summary>Everything that is kept, or nothing.</summary>
        public string Read() { lock (_gate) return string.Join("\n", Lines()).Trim(); }

        /// <summary>Adds entries, one for each line, to the list of this name.</summary>
        /// <returns>The list as it is now.</returns>
        public string Keep(string list, string text)
        {
            lock (_gate)
            {
                List<string> all = Lines(), entries = text.Split('\n').Select(Entry).Where(e => e.Length > 0).ToList();
                if (entries.Count == 0) throw new ProtocolException("remember needs text.");
                list = (list ?? "").Trim('-', ' ');
                if (list.Length == 0) list = Usual;
                int name = all.FindIndex(l => IsName(l) && Same(l, list));
                if (name < 0)
                {
                    if (all.Count > 0 && all[all.Count - 1].Trim().Length > 0) all.Add("");
                    name = all.Count;
                    all.Add(list);
                }
                int end = End(all, name);
                all.InsertRange(end, entries.Where(e => !all.Skip(name + 1).Take(end - name - 1).Any(l => Same(Entry(l), e))).Select(e => Bullet + e));
                if (all.Sum(l => l.Length + 1) > MaxLength) throw new ProtocolException("The notes are full, so nothing was added. The user can have something taken out first.");
                Write(all);
                return Show(all, name);
            }
        }

        /// <summary>Takes one entry out, or a whole list if there is no entry.</summary>
        public string Forget(string list, string entry)
        {
            lock (_gate)
            {
                List<string> all = Lines();
                list = (list ?? "").Trim('-', ' ');
                entry = Entry(entry ?? "");
                if (list.Length + entry.Length == 0) throw new ProtocolException("forget needs the name of a list as id, or an entry as text.");
                for (int name = 0; name < all.Count; name++)
                {
                    if (!IsName(all[name]) || list.Length > 0 && !Same(all[name], list)) continue;
                    int end = End(all, name), at = entry.Length == 0 ? name : all.FindIndex(name + 1, end - name - 1, l => Same(Entry(l), entry));
                    if (at < 0) continue;
                    bool whole = at == name || end - name == 2;
                    if (whole) all.RemoveRange(name, end - name); else all.RemoveAt(at);
                    if (whole && name < all.Count && all[name].Trim().Length == 0) all.RemoveAt(name);
                    Write(all);
                    return whole ? "The list is gone." : Show(all, name);
                }
                string kept = string.Join("\n", all).Trim();
                throw new ProtocolException("Nothing like that is kept. " + (kept.Length == 0 ? "There are no notes." : "The notes are:\n" + kept));
            }
        }

        // ----- lines: the name of a list, its entries right below, then an empty line -----

        private static string Entry(string line) { line = line.Trim(); return line == "-" ? "" : line.StartsWith(Bullet, StringComparison.Ordinal) ? line.Substring(Bullet.Length).Trim() : line; }
        private static bool IsName(string line) { return line.Trim().Length > 0 && !line.TrimStart().StartsWith("-", StringComparison.Ordinal); }
        private static bool Same(string a, string b) { return a.Trim().Equals(b, StringComparison.CurrentCultureIgnoreCase); }
        private static int End(List<string> all, int name) { int i = name + 1; while (i < all.Count && all[i].Trim().Length > 0 && !IsName(all[i])) i++; return i; }
        private static string Show(List<string> all, int name) { return "OK, now:\n" + string.Join("\n", all.Skip(name).Take(End(all, name) - name)); }

        private List<string> Lines()
        {
            try { return System.IO.File.ReadAllLines(File, Encoding.UTF8).ToList(); }
            catch (FileNotFoundException) { return new List<string>(); }
            catch (DirectoryNotFoundException) { return new List<string>(); }
            catch (Exception e) { if (!(e is IOException || e is UnauthorizedAccessException)) throw; throw new ProtocolException("The file with the notes cannot be read just now. Another program may be using it."); }
        }

        /// <summary>The old file is only replaced once the new one is complete.</summary>
        private void Write(List<string> all)
        {
            string next = File + ".new";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(File));
                System.IO.File.WriteAllLines(next, all, new UTF8Encoding(true));
                if (System.IO.File.Exists(File)) System.IO.File.Replace(next, File, null); else System.IO.File.Move(next, File);
            }
            catch (Exception e) { if (!(e is IOException || e is UnauthorizedAccessException)) throw; throw new ProtocolException("The notes could not be saved, so nothing has changed."); }
        }
    }
}
