using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace Glide.Core
{
    /// <summary>What an action would touch: the window, the app and, where Windows can tell, the exact control.</summary>
    public sealed class TargetInfo
    {
        public IntPtr Window;
        public uint ProcessId;
        public string ProcessName = "";
        public string WindowTitle = "";
        public string WindowClass = "";
        public string ElementName = "";
        public string ControlType = "";
        public string AutomationId = "";
        public string ElementClass = "";
        public bool IsPassword;
        public bool IsEditable;
        public bool IsElevated;
        public bool IsOwnWindow;
        /// <summary>Where the control is on the screen, if Windows can tell.</summary>
        public RectI? Box;
        /// <summary>False when Windows accessibility gave no usable answer about the control.</summary>
        public bool Resolved;

        /// <summary>Programs whose file is not called what people call them.</summary>
        private static readonly Dictionary<string, string> Known = new Dictionary<string, string>
        {
            { "msedge", "Edge" }, { "winword", "Word" }, { "powerpnt", "PowerPoint" }, { "olk", "Outlook" }, { "onenote", "OneNote" }, { "ms-teams", "Teams" }, { "whatsapp.root", "WhatsApp" },
            { "windowsterminal", "Terminal" }, { "systemsettings", "Settings" }, { "code", "VS Code" }, { "mspaint", "Paint" }, { "taskmgr", "Task Manager" }, { "searchhost", "Windows search" }, { "searchapp", "Windows search" }, { "startmenuexperiencehost", "the Start menu" }, { "shellexperiencehost", "Windows" }
        };

        public string AppLabel
        {
            get
            {
                if (ProcessName.Length == 0) return "the desktop";
                // Calculator and other apps from the Store live in a frame that belongs to Windows. Their name is its title.
                if (ProcessName == "applicationframehost") return WindowTitle.Length > 0 && WindowTitle.Length <= 40 ? WindowTitle : "an app";
                if (ProcessName == "explorer") return WindowClass == "Shell_TrayWnd" || WindowClass == "Shell_SecondaryTrayWnd" ? "the taskbar" : WindowClass == "Progman" || WindowClass == "WorkerW" ? "the desktop" : "File Explorer";
                string known;
                return Known.TryGetValue(ProcessName, out known) ? known : char.ToUpperInvariant(ProcessName[0]) + ProcessName.Substring(1);
            }
        }

        /// <summary>What people call the app that this window belongs to, or "" for a window of Glide's own.</summary>
        public static string AppOf(IntPtr window)
        {
            uint pid;
            Native.GetWindowThreadProcessId(window, out pid);
            var t = new TargetInfo { WindowTitle = Native.WindowText(window), WindowClass = Native.WindowClass(window) };
            try { using (var p = Process.GetProcessById((int)pid)) { if (p.Id == Process.GetCurrentProcess().Id) return ""; t.ProcessName = p.ProcessName.ToLowerInvariant(); } }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            return t.AppLabel;
        }

        public string Describe()
        {
            string name = Shorten(ElementName, 60);
            string type = FriendlyType(ControlType);
            if (Resolved && name.Length > 0) return "\u201C" + name + "\u201D" + (type.Length == 0 ? "" : " (" + type + ")") + " in " + AppLabel;
            if (Resolved && type.Length > 0) return "an unnamed " + type + " in " + AppLabel;
            return "a spot in " + AppLabel;
        }

        /// <summary>Same place, same control? Used to notice that the screen changed while the user was deciding.</summary>
        public bool SameTargetAs(TargetInfo o)
        {
            return o != null && Window == o.Window && ProcessId == o.ProcessId && Resolved == o.Resolved && ControlType == o.ControlType
                && AutomationId == o.AutomationId && ElementName == o.ElementName && IsPassword == o.IsPassword;
        }

        public static string Shorten(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace("\r", " ").Replace("\n", " ").Trim();
            return s.Length <= max ? s : s.Substring(0, max - 1) + "\u2026";
        }

        private static string FriendlyType(string t)
        {
            switch (t)
            {
                case "Edit": return "text box";
                case "Document": return "document";
                case "Hyperlink": return "link";
                case "ListItem": case "DataItem": case "TreeItem": return "item";
                case "MenuItem": return "menu item";
                case "TabItem": return "tab";
                case "CheckBox": return "checkbox";
                case "RadioButton": return "option";
                case "ComboBox": return "drop-down";
                case "Pane": case "Group": case "Custom": case "Window": return "area";
                default: return (t ?? "").ToLowerInvariant();
            }
        }
    }

    public interface ITargetInspector
    {
        TargetInfo AtPoint(PointI screenPoint);
        TargetInfo Focused();
    }

    /// <summary>Asks Windows UI Automation what is at a point or has keyboard focus, with a hard time limit.</summary>
    public sealed class TargetInspector : ITargetInspector
    {
        private const int TimeoutMs = 1200;

        public TargetInfo AtPoint(PointI p)
        {
            IntPtr hit = Native.WindowFromPoint(new Native.POINT { X = p.X, Y = p.Y });
            var info = ForWindow(hit == IntPtr.Zero ? hit : Native.GetAncestor(hit, Native.GA_ROOT));
            if (hit != IntPtr.Zero && !info.IsOwnWindow && !info.IsElevated)
                FillElement(info, delegate { return AutomationElement.FromPoint(new System.Windows.Point(p.X, p.Y)); });
            return info;
        }

        public TargetInfo Focused()
        {
            var info = ForWindow(Native.GetForegroundWindow());
            if (info.Window != IntPtr.Zero && !info.IsOwnWindow && !info.IsElevated)
                FillElement(info, delegate { return AutomationElement.FocusedElement; });
            return info;
        }

        public static TargetInfo ForWindow(IntPtr root)
        {
            var info = new TargetInfo { Window = root };
            if (root == IntPtr.Zero) return info;
            uint pid;
            Native.GetWindowThreadProcessId(root, out pid);
            info.ProcessId = pid;
            info.WindowTitle = Native.WindowText(root);
            info.WindowClass = Native.WindowClass(root);
            info.IsOwnWindow = pid == (uint)Process.GetCurrentProcess().Id;
            info.IsElevated = !info.IsOwnWindow && Native.IsProcessElevated(pid);
            try { using (var p = Process.GetProcessById((int)pid)) info.ProcessName = p.ProcessName.ToLowerInvariant(); }
            catch (Exception) { info.ProcessName = ""; }
            return info;
        }

        private static void FillElement(TargetInfo info, Func<AutomationElement> find)
        {
            // A hung app can block accessibility calls for a long time, so this runs on a worker
            // and gives up. Giving up leaves Resolved=false, which the safety rules treat as unknown.
            var work = Task.Run(delegate { return Read(find); });
            try
            {
                if (!work.Wait(TimeoutMs) || work.Result == null) return;
            }
            catch (AggregateException) { return; }
            var e = work.Result;
            info.ElementName = e.ElementName; info.ControlType = e.ControlType; info.AutomationId = e.AutomationId;
            info.ElementClass = e.ElementClass; info.IsPassword = e.IsPassword; info.IsEditable = e.IsEditable; info.Box = e.Box;
            info.Resolved = true;
        }

        private static TargetInfo Read(Func<AutomationElement> find)
        {
            var el = find();
            if (el == null) return null;
            var c = el.Current;
            var r = new TargetInfo
            {
                ElementName = c.Name ?? "",
                ControlType = c.ControlType == null ? "" : c.ControlType.ProgrammaticName.Replace("ControlType.", ""),
                AutomationId = c.AutomationId ?? "",
                ElementClass = c.ClassName ?? "",
                IsPassword = c.IsPassword
            };
            // An icon or label inside a button reports itself; the button around it says what a click does.
            if ((r.ControlType == "Text" || r.ControlType == "Image") && !r.IsPassword)
            {
                var parent = TreeWalker.ControlViewWalker.GetParent(el);
                if (parent != null)
                {
                    string pt = parent.Current.ControlType.ProgrammaticName.Replace("ControlType.", "");
                    if (pt == "Button" || pt == "Hyperlink" || pt == "MenuItem" || pt == "SplitButton" || pt == "CheckBox" || pt == "RadioButton")
                    {
                        r.ControlType = pt;
                        if (!string.IsNullOrEmpty(parent.Current.Name)) r.ElementName = parent.Current.Name;
                        r.AutomationId = parent.Current.AutomationId ?? "";
                        el = parent;
                    }
                }
            }
            if (r.ControlType == "Edit" || r.ControlType == "Document" || r.ControlType == "ComboBox")
            {
                object pattern;
                if (el.TryGetCurrentPattern(ValuePattern.Pattern, out pattern)) r.IsEditable = !((ValuePattern)pattern).Current.IsReadOnly;
                else r.IsEditable = r.ControlType == "Edit" || (r.ControlType == "Document" && el.Current.IsKeyboardFocusable && el.TryGetCurrentPattern(TextPattern.Pattern, out pattern));
            }
            System.Windows.Rect b = el.Current.BoundingRectangle;
            if (!b.IsEmpty && b.Width >= 1 && b.Height >= 1) r.Box = new RectI((int)Math.Round(b.X), (int)Math.Round(b.Y), (int)Math.Round(b.Width), (int)Math.Round(b.Height));
            return r;
        }
    }
}
