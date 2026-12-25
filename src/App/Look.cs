using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Glide.Core;
using Microsoft.Win32;

namespace Glide.App
{
    /// <summary>
    /// The colours of the window: light or dark, as Windows has it or as the user wants it, or the user's own if Windows is
    /// set to high contrast. Whatever is on the screen changes with them at once.
    /// </summary>
    public static class Look
    {
        public const string Windows = "windows", Light = "light", Dark = "dark";

        public static bool Night { get; private set; }
        /// <summary>High contrast: only the colours that the user has chosen in Windows, and no paint.</summary>
        public static bool Plain { get; private set; }
        /// <summary>The paint around the sheets, its light and its dense side, the paper and a thin coat on it.</summary>
        public static int Paint, PaintLight, PaintDense, Paper, Coat;
        public static event Action Changed;

        private static string _wish = Windows;
        private static bool _watching;

        /// <summary>Key, light, dark, and the colour of Windows that takes its place in high contrast.</summary>
        private static readonly object[][] Table =
        {
            new object[] { "Text", 0x16202D, 0xE8EBF1, "WindowText" }, new object[] { "Quiet", 0x4D5969, 0xADB5C0, "WindowText" },
            new object[] { "Paper", 0xFFFFFF, 0x1D2228, "Window" }, new object[] { "Hover", 0xEAF1FB, 0x282F39, "Highlight" }, new object[] { "Chosen", 0xCFE0F5, 0x293B54, "Highlight" },
            new object[] { "Rule", 0xD4DAE0, 0x353B44, "WindowText" }, new object[] { "Edge", 0x758192, 0x7D8795, "WindowText" },
            new object[] { "Trouble", 0x892756, 0xF4ACC7, "WindowText" }, new object[] { "Accent", 0x2F67B8, 0x8DB8F2, "Highlight" },
            // The words of a sentence that can be changed, and the same with Glide's paint behind them.
            new object[] { "WordInk", 0x165394, 0xACDCFC, "HotTrack" }, new object[] { "WordOver", 0x0F284D, 0xF0F6FF, "HighlightText" },
            // On the paint around the sheets.
            new object[] { "PaintInk", 0x0F284D, 0xE4EFFD, "WindowText" }, new object[] { "PaintQuiet", 0x314D72, 0xA9C1DF, "WindowText" },
            // The one main button. It is the same on paper and on paint.
            new object[] { "MainFill", 0x0F284D, 0xA1C8FA, "Highlight" }, new object[] { "MainText", 0xF4F9FF, 0x0F284D, "HighlightText" },
            // A short hint, and something that went wrong: the same body as on the screen.
            new object[] { "Tip", 0x0F284D, 0xE4EFFD, "Window" }, new object[] { "TipText", 0xEAF3FF, 0x0F284D, "WindowText" },
            new object[] { "WrongFill", 0x7D3056, 0x7D3056, "Window" }, new object[] { "WrongText", 0xFEF4F8, 0xFEF4F8, "WindowText" }
        };

        /// <param name="wish">What the user has chosen: as Windows, light or dark.</param>
        public static void Use(string wish) { _wish = wish; Dress(); }

        /// <summary>Goes along when Windows changes.</summary>
        public static void Watch(Dispatcher ui)
        {
            if (_watching) return;
            _watching = true;
            SystemEvents.UserPreferenceChanged += (s, e) =>
            {
                if (e.Category == UserPreferenceCategory.General || e.Category == UserPreferenceCategory.Color || e.Category == UserPreferenceCategory.Accessibility) ui.BeginInvoke(new Action(Dress));
            };
        }

        public static Color Of(int c) { return Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c); }

        private static void Dress()
        {
            bool plain = SystemParameters.HighContrast, night = _wish == Dark || _wish != Light && WindowsIsDark();
            if (Application.Current == null || Paper != 0 && plain == Plain && night == Night && !plain) return;
            Plain = plain;
            Night = night;
            Paint = night ? 0x24374F : Colours.Bluebell;
            PaintLight = night ? 0x2B4360 : 0xACDCFC;
            PaintDense = night ? 0x14243A : Colours.Dense;
            Paper = night ? 0x1D2228 : 0xFFFFFF;
            Coat = night ? 0x26303D : 0xDFEBFB;
            foreach (object[] row in Table)
            {
                var brush = new SolidColorBrush(plain ? (Color)typeof(SystemColors).GetProperty(row[3] + "Color").GetValue(null, null) : Of((int)row[night ? 2 : 1]));
                brush.Freeze();
                Application.Current.Resources[row[0]] = brush;
            }
            var h = Changed;
            if (h != null) h();
        }

        private static bool WindowsIsDark()
        {
            try { return Equals(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1), 0); }
            catch (Exception e) { if (e is System.Security.SecurityException || e is System.IO.IOException) return false; throw; }
        }
    }
}
