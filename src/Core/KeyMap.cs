using System;
using System.Collections.Generic;

namespace Glide.Core
{
    /// <summary>Key names used by Claude, mapped to Windows virtual-key codes.</summary>
    public static class KeyMap
    {
        private static readonly Dictionary<string, string> Aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            {"CONTROL","CTRL"},{"LCTRL","CTRL"},{"RCTRL","CTRL"},{"CONTROLORMETA","CTRL"},
            {"OPTION","ALT"},{"LALT","ALT"},{"LSHIFT","SHIFT"},{"RSHIFT","SHIFT"},
            {"META","WIN"},{"SUPER","WIN"},{"CMD","WIN"},{"COMMAND","WIN"},{"WINDOWS","WIN"},{"LWIN","WIN"},
            {"RETURN","ENTER"},{"NUMPADENTER","ENTER"},{"ESCAPE","ESC"},{"DEL","DELETE"},{"INS","INSERT"},
            {"PGUP","PAGEUP"},{"PAGE_UP","PAGEUP"},{"PGDN","PAGEDOWN"},{"PAGE_DOWN","PAGEDOWN"},
            {"ARROWUP","UP"},{"ARROWDOWN","DOWN"},{"ARROWLEFT","LEFT"},{"ARROWRIGHT","RIGHT"},
            {"SPACEBAR","SPACE"},{" ","SPACE"},{"BACK","BACKSPACE"},{"PLUS","+"},{"MINUS","-"},{"CONTEXTMENU","MENU"},
            {"XF86AUDIOPLAY","PLAYPAUSE"},{"XF86AUDIOPAUSE","PLAYPAUSE"},{"MEDIAPLAYPAUSE","PLAYPAUSE"},{"MEDIA_PLAY_PAUSE","PLAYPAUSE"},{"PLAY_PAUSE","PLAYPAUSE"},{"MEDIAPLAY","PLAYPAUSE"},{"MEDIAPAUSE","PLAYPAUSE"},
            {"XF86AUDIONEXT","NEXTTRACK"},{"MEDIANEXTTRACK","NEXTTRACK"},{"MEDIA_NEXT","NEXTTRACK"},{"XF86AUDIOPREV","PREVTRACK"},{"MEDIAPREVIOUSTRACK","PREVTRACK"},{"MEDIA_PREVIOUS","PREVTRACK"},
            {"XF86AUDIOMUTE","MUTE"},{"VOLUMEMUTE","MUTE"},{"VOLUME_MUTE","MUTE"},{"XF86AUDIORAISEVOLUME","VOLUMEUP"},{"VOLUME_UP","VOLUMEUP"},{"XF86AUDIOLOWERVOLUME","VOLUMEDOWN"},{"VOLUME_DOWN","VOLUMEDOWN"},
            {"CAPS_LOCK","CAPSLOCK"},{"PRTSC","PRINTSCREEN"},{"PRINT","PRINTSCREEN"},
            // X11 names, which Claude often uses for the same keys
            {"KP_ENTER","ENTER"},{"PRIOR","PAGEUP"},{"NEXT","PAGEDOWN"},{"SUPER_L","WIN"},{"SUPER_R","WIN"},{"META_L","WIN"},
            {"CONTROL_L","CTRL"},{"CONTROL_R","CTRL"},{"ALT_L","ALT"},{"ALT_R","ALT"},{"SHIFT_L","SHIFT"},{"SHIFT_R","SHIFT"},
            {"PERIOD","."},{"COMMA",","},{"SLASH","/"},{"BACKSLASH","\\"},{"SEMICOLON",";"},{"COLON",":"},{"APOSTROPHE","'"},{"QUOTEDBL","\""},
            {"EQUAL","="},{"UNDERSCORE","_"},{"GRAVE","`"},{"BRACKETLEFT","["},{"BRACKETRIGHT","]"},{"QUESTION","?"},{"EXCLAM","!"},
            {"AT","@"},{"NUMBERSIGN","#"},{"DOLLAR","$"},{"PERCENT","%"},{"AMPERSAND","&"},{"ASTERISK","*"},{"PARENLEFT","("},{"PARENRIGHT",")"}
        };

        private static readonly Dictionary<string, ushort> Codes = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase)
        {
            {"CTRL",0x11},{"ALT",0x12},{"SHIFT",0x10},{"WIN",0x5B},
            {"ENTER",0x0D},{"ESC",0x1B},{"TAB",0x09},{"SPACE",0x20},{"BACKSPACE",0x08},{"DELETE",0x2E},{"INSERT",0x2D},
            {"HOME",0x24},{"END",0x23},{"PAGEUP",0x21},{"PAGEDOWN",0x22},
            {"UP",0x26},{"DOWN",0x28},{"LEFT",0x25},{"RIGHT",0x27},
            {"CAPSLOCK",0x14},{"PRINTSCREEN",0x2C},{"MENU",0x5D},
            {"PLAYPAUSE",0xB3},{"NEXTTRACK",0xB0},{"PREVTRACK",0xB1},{"MUTE",0xAD},{"VOLUMEDOWN",0xAE},{"VOLUMEUP",0xAF}
        };

        private static readonly HashSet<string> Modifiers = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "CTRL", "ALT", "SHIFT", "WIN" };
        private static readonly HashSet<ushort> Extended = new HashSet<ushort> { 0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E, 0x5B, 0x5D, 0x2C, 0xAD, 0xAE, 0xAF, 0xB0, 0xB1, 0xB3 };

        /// <summary>Splits "ctrl+shift+a" into its keys. A lone or final "+" stays a plus sign.</summary>
        public static IEnumerable<string> SplitChord(string s)
        {
            if (s.Length <= 1 || s.IndexOf('+') < 0) { yield return s; yield break; }
            bool plusKey = s.EndsWith("++", StringComparison.Ordinal);
            string body = plusKey ? s.Substring(0, s.Length - 2) : s;
            foreach (string part in body.Split(new[] { '+' }, StringSplitOptions.RemoveEmptyEntries)) yield return part.Length > 1 ? part.Trim() : part;
            if (plusKey) yield return "+";
        }

        public static string Normalize(string key)
        {
            string alias;
            if (Aliases.TryGetValue(key, out alias)) return alias;
            return key.ToUpperInvariant();
        }

        public static bool IsModifier(string key) { return Modifiers.Contains(Normalize(key)); }

        public static bool IsKnown(string key)
        {
            string n = Normalize(key);
            int f;
            return Codes.ContainsKey(n) || IsFunctionKey(n, out f) || (n.Length == 1 && !char.IsControl(n[0]) && !char.IsSurrogate(n[0]));
        }

        private static bool IsFunctionKey(string n, out int number)
        {
            number = 0;
            return n.Length >= 2 && n.Length <= 3 && n[0] == 'F' && int.TryParse(n.Substring(1), out number) && number >= 1 && number <= 24;
        }

        /// <summary>
        /// Virtual key for a named key or single character. For characters the active keyboard layout
        /// decides, and <paramref name="needsShift"/> reports whether that layout needs Shift.
        /// Returns 0 if the layout has no such key.
        /// </summary>
        public static ushort ToVirtualKey(string key, out bool needsShift)
        {
            needsShift = false;
            string n = Normalize(key);
            ushort code;
            if (Codes.TryGetValue(n, out code)) return code;
            int f;
            if (IsFunctionKey(n, out f)) return (ushort)(0x70 + f - 1);
            char c = n[0];
            if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) return c;
            uint pid;
            uint thread = Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out pid);
            short scan = Native.VkKeyScanEx(c, Native.GetKeyboardLayout(thread));
            if (scan == -1) return 0;
            needsShift = (scan & 0x100) != 0;
            return (ushort)(scan & 0xFF);
        }

        public static bool IsExtended(ushort vk) { return Extended.Contains(vk); }
    }
}
