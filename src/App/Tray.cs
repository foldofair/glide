using System;
using System.IO;
using System.Reflection;
using Forms = System.Windows.Forms;

namespace Glide.App
{
    /// <summary>The icon next to the clock. Glide has no window most of the time, so this is where it can be called and ended.</summary>
    public sealed class Tray : IDisposable
    {
        private readonly Forms.NotifyIcon _icon;

        public Tray(Action call, Action open, Action notes, Action quit)
        {
            var speak = new Forms.MenuItem("Speak", delegate { call(); }) { DefaultItem = true };
            var menu = new Forms.ContextMenu(new[] { speak, new Forms.MenuItem("Open the window", delegate { open(); }), new Forms.MenuItem("My notes", delegate { notes(); }), new Forms.MenuItem("-"), new Forms.MenuItem("Quit Glide", delegate { quit(); }) });
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Glide.ico"))
                _icon = new Forms.NotifyIcon { Icon = new System.Drawing.Icon(s, Forms.SystemInformation.SmallIconSize), Text = "Glide", ContextMenu = menu, Visible = true };
            _icon.MouseClick += (s, e) => { if (e.Button == Forms.MouseButtons.Left) call(); };
        }

        public void Dispose()
        {
            _icon.Visible = false; // Otherwise Windows leaves it there until the pointer comes near.
            _icon.Icon.Dispose();
            _icon.Dispose();
        }
    }
}