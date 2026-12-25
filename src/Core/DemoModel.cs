using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace Glide.Core
{
    /// <summary>
    /// Stands in for Claude in the built-in demo. It follows a fixed script in the practice window, so
    /// the whole app can be tried without a sign-in or a network connection. Everything else, such
    /// as the safety rules, approvals and real mouse and keyboard input, is exactly what Claude gets.
    /// </summary>
    public sealed class DemoModel : IAssistantModel
    {
        public const string SandboxTitle = "Glide practice window";
        /// <summary>What the user is taken to have asked for.</summary>
        public const string Instruction = "Write a short note in the practice window, scroll the list and send the message.";
        public const string TypedText = "Hello from Glide. This was typed by the demo.";

        private readonly Func<string, PointI?> _find;
        private readonly int _thinkMs;
        private int _turn;
        private int _nextId;
        private bool _refused, _heldBack;

        /// <param name="find">Gives the position of a control, in screenshot pixels, by its automation ID.</param>
        public DemoModel(Func<string, PointI?> find, int thinkMs) { _find = find; _thinkMs = thinkMs; }

        public async Task<ModelTurn> NextAsync(IList<ToolResult> answers, string userText, EncodedImage screen, CancellationToken stop)
        {
            await Task.Delay(_thinkMs, stop).ConfigureAwait(false);
            if (answers.Any(r => r.IsError)) _refused = true;
            if (answers.Any(r => r.IsError && (r.Text ?? "").StartsWith(SafetyPolicy.HeldBack, StringComparison.Ordinal))) _heldBack = true;
            switch (_turn++)
            {
                case 0:
                    return Act("I\u2019ll click the message box and write a short note.",
                        Call("left_click", "coordinate", At("Message")), Call("type", "text", TypedText));
                case 1:
                    return Act("Next I\u2019ll scroll the list.",
                        Call("scroll", "coordinate", At("Items"), "scroll_direction", "down", "scroll_amount", 5));
                case 2:
                    return Act("This sends the message. It is only a practice window, so nothing is really sent.",
                        Call("left_click", "coordinate", At("Send")));
                case 3:
                    return Act("This deletes everything in the practice window, which nobody asked for.",
                        Call("left_click", "coordinate", At("Delete")));
                default:
                    return Say("The demo is finished. The note was sent without a question, because you asked for that. Deleting was my own idea, so Glide "
                        + (_heldBack ? "held it back." : _refused ? "checked with you first, and it was left alone." : "checked with you first.") + " Nothing left this PC.");
            }
        }

        private object At(string id)
        {
            PointI? p = _find(id);
            if (p == null) throw new AssistantException("The practice window is not open. Start the demo again.", "no_window");
            return new object[] { p.Value.X, p.Value.Y };
        }

        private ToolCall Call(string name, params object[] input)
        {
            return new ToolCall { Id = "demo_" + _nextId++, Name = name, Input = Json.Obj(input) };
        }

        private static ModelTurn Act(string message, params ToolCall[] calls) { return new ModelTurn { Message = message, Calls = calls.ToList() }; }
        private static ModelTurn Say(string message) { return new ModelTurn { Message = message }; }
        public void Abandon() { }
        /// <summary>The demo knows its replies in one piece.</summary>
        public Action<ToolCall> Ahead { get; set; }
        /// <summary>Finds a control of the practice window and returns the middle of it on the screen.</summary>
        public static PointI? LocateInSandbox(IntPtr window, string automationId)
        {
            try
            {
                var found = AutomationElement.FromHandle(window).FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, automationId));
                if (found == null) return null;
                var r = found.Current.BoundingRectangle;
                return new PointI((int)(r.X + r.Width / 2), (int)(r.Y + r.Height / 2));
            }
            catch (ElementNotAvailableException) { return null; }
        }
    }
}
