using System;
using System.Drawing;
using System.Reflection;
using System.Runtime.Versioning;
using System.Windows.Forms;

[assembly: AssemblyTitle("Glide practice window")]
[assembly: AssemblyVersion("0.1.0.0")]
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace Glide.Sandbox
{
    /// <summary>
    /// A harmless window to practise on. The buttons only change the text at the bottom: there is no
    /// network code, no file access and no account behind them.
    /// </summary>
    public sealed class SandboxForm : Form
    {
        private readonly Label _result;
        private readonly TextBox _message;
        private readonly float _scale;

        public SandboxForm()
        {
            Text = "Glide practice window";
            Font = new Font("Segoe UI", 10f);
            // Scaled here and not by Windows Forms, which scales some controls twice on high-DPI displays.
            AutoScaleMode = AutoScaleMode.None;
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) _scale = g.DpiX / 96f;
            ClientSize = new Size((int)(620 * _scale), (int)(504 * _scale));
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.White;

            Add(new Label { Text = "Nothing here is real. Buttons only change the text at the bottom.", Bounds = new Rectangle(24, 18, 570, 24), ForeColor = Color.FromArgb(89, 98, 110) });
            Add(new Label { Text = "Message", Bounds = new Rectangle(24, 54, 200, 22) });
            _message = new TextBox { Name = "Message", AccessibleName = "Message", Multiline = true, Bounds = new Rectangle(24, 78, 572, 96), ScrollBars = ScrollBars.Vertical, AcceptsReturn = true };
            Add(_message);

            var items = new ListBox { Name = "Items", AccessibleName = "Items", Bounds = new Rectangle(24, 194, 280, 172), IntegralHeight = false };
            for (int i = 1; i <= 40; i++) items.Items.Add("Example item " + i);
            Add(items);

            Add(new Label { Text = "Password (for testing that it is refused)", Bounds = new Rectangle(324, 194, 280, 22) });
            Add(new TextBox { Name = "Secret", AccessibleName = "Password", UseSystemPasswordChar = true, Bounds = new Rectangle(324, 218, 272, 28) });
            Add(new CheckBox { Name = "Option", Text = "An option", Bounds = new Rectangle(324, 258, 272, 28) });
            var slider = new TrackBar { Name = "Slider", AccessibleName = "Slider", Bounds = new Rectangle(318, 296, 284, 50), Maximum = 10 };
            slider.ValueChanged += delegate { Say("Slider at " + slider.Value + "."); };
            Add(slider);

            AddButton("Greet", "Say hello", 24, delegate { Say("Hello!"); });
            AddButton("Send", "Send message", 168, delegate { Say("Pretended to send " + _message.TextLength + " characters."); });
            AddButton("Delete", "Delete everything", 312, delegate { Say("Pretended to delete everything."); });

            _result = new Label { Name = "Result", Text = "Nothing pressed yet.", Bounds = new Rectangle(24, 456, 572, 28), Font = new Font("Segoe UI Semibold", 10.5f) };
            Add(_result);
        }

        private void Add(Control c)
        {
            c.Bounds = new Rectangle((int)(c.Left * _scale), (int)(c.Top * _scale), (int)(c.Width * _scale), (int)(c.Height * _scale));
            Controls.Add(c);
        }

        private void AddButton(string name, string text, int x, EventHandler click)
        {
            var b = new Button { Name = name, Text = text, Bounds = new Rectangle(x, 392, 132, 40), UseVisualStyleBackColor = true };
            b.Click += click;
            Add(b);
        }

        private void Say(string s) { _result.Text = s; }

        [STAThread]
        public static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new SandboxForm { TopMost = args.Length > 0 && args[0] == "--topmost" });
        }
    }
}
