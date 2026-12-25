using System;
using System.Collections.Generic;
using System.IO;

namespace Glide.Core
{
    /// <summary>
    /// A game that is open and whose anti-cheat software makes Windows refuse the mouse and keyboard input of every other
    /// program. Glide does not try to get round that, and sends nothing while such a game is open: its makers could take
    /// that for cheating.
    /// </summary>
    public sealed class ProtectedGame
    {
        /// <summary>The program, and what people call the game.</summary>
        private static readonly Dictionary<string, string> Known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "VALORANT-Win64-Shipping", "VALORANT" }
        };

        public readonly string Name;
        /// <summary>The user is in the game right now.</summary>
        public readonly bool IsInFront;

        public ProtectedGame(string name, bool isInFront) { Name = name; IsInFront = isInFront; }

        /// <summary>What to tell the user.</summary>
        public string Problem { get { return Name + " is open. Its anti-cheat blocks the mouse and keyboard for every other program, so Glide can\u2019t do anything until you close the game."; } }

        /// <summary>What people call the game that this program is, or null if it is no such game.</summary>
        public static string NameOf(string program)
        {
            string name;
            return Known.TryGetValue(program ?? "", out name) ? name : null;
        }

        /// <summary>The game that is open now, or null. This only reads Windows' list of programs and leaves the game itself alone.</summary>
        public static ProtectedGame Find()
        {
            ProtectedGame found = null;
            uint front;
            Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out front);
            // Without the list Glide goes on, and notices it all the same if Windows refuses its input.
            foreach (KeyValuePair<int, string> p in Native.Programs())
            {
                string name = NameOf(Path.GetFileNameWithoutExtension(p.Value));
                if (name != null && (found == null || p.Key == front)) found = new ProtectedGame(name, p.Key == front);
            }
            return found;
        }
    }
}
