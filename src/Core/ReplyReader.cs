using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Glide.Core
{
    /// <summary>How much of the plan's limits is used, as far as Claude Code says. Shares go from 0 to 1.</summary>
    public sealed class PlanUse
    {
        public double? FiveHours, Week;

        /// <summary>One sentence for the user, or "" if nothing is known.</summary>
        public string Describe()
        {
            var parts = new List<string>();
            if (FiveHours.HasValue) parts.Add(Percent(FiveHours.Value) + " of your 5-hour limit");
            if (Week.HasValue) parts.Add(Percent(Week.Value) + " of your weekly limit");
            return parts.Count == 0 ? "" : string.Join(" and ", parts) + " used";
        }

        /// <summary>The same for a place with little room.</summary>
        public string Short()
        {
            // The one that runs out first is the one that matters.
            double most = Math.Max(FiveHours ?? -1, Week ?? -1);
            return most < 0 ? "" : (most == FiveHours ? "5-hour limit: " : "Weekly limit: ") + Percent(most) + " used";
        }

        private static string Percent(double share) { return Math.Round(share * 100).ToString(CultureInfo.InvariantCulture) + "%"; }
    }

    /// <summary>
    /// Follows what Claude Code prints, one line at a time, and gives out a reply once it may be acted on: the
    /// whole reply is here, it ended normally, and it is certain that the plan covers it at no extra cost.
    /// </summary>
    public sealed class ReplyReader
    {
        public const string Tool = "mcp__glide__" + ComputerTool.Name;
        private const int MaxBroken = 3;

        private sealed class Reply
        {
            public string End;
            public long Output;
            public readonly List<string> Words = new List<string>();
            /// <summary>Progress notes Claude writes between its actions.</summary>
            public readonly List<string> Notes = new List<string>();
            public readonly List<KeyValuePair<string, IDictionary<string, object>>> Calls = new List<KeyValuePair<string, IDictionary<string, object>>>();
        }

        private readonly string _model;
        private readonly List<string> _words = new List<string>();
        private Usage _usage = new Usage();
        private Reply _reply;
        private ModelTurn _ready;
        private bool _planConfirmed;
        private int _sent, _taken, _broken;
        private string _error, _errorName, _errorText;
        private IDictionary<string, object> _errorLimit;

        /// <summary>A line for the list of steps.</summary>
        public Action<string> Notice = delegate { };
        /// <summary>A message that is only true for a moment, such as a second try.</summary>
        public Action<string> Progress = delegate { };
        public Action<PlanUse> Plan = delegate { };
        /// <summary>The ID of a call that is not carried out, because its reply does not count.</summary>
        public Action<string> Discarded = delegate { };
        /// <summary>
        /// Called with each action as soon as it is known, before the reply is complete. It may yet turn out that the reply
        /// does not count. Then this is called with null, and nothing of the replies after it is given out early, because
        /// Claude writes those without knowing what has been done. Returns false if nobody wants to know so early.
        /// </summary>
        public Func<ToolCall, bool> Ahead = delegate { return false; };
        private readonly HashSet<string> _begun = new HashSet<string>();
        private PartialCall _partial;
        private bool _gaveAhead, _brokeOff;

        /// <summary>Returns true if steps of this reply were given out already.</summary>
        private bool Withdraw()
        {
            if (!_gaveAhead || _brokeOff) return false;
            _brokeOff = true;
            Ahead(null);
            return true;
        }

        /// <summary>True if steps of this call were given out before its reply was complete.</summary>
        public bool MayHaveBegun(string call) { return _begun.Contains(call); }

        public ReplyReader(string model) { _model = model; }

        /// <summary>True once Claude Code has moved this conversation to another model.</summary>
        public bool ModelChanged { get; private set; }

        /// <summary>True while a complete reply waits only for word that the plan covers it.</summary>
        public bool WaitsForPlan { get { return _ready != null; } }

        /// <summary>To be called before each message to Claude Code.</summary>
        public void Sent() { _sent++; }

        /// <summary>Returns the next reply when this line completes it, otherwise null.</summary>
        public ModelTurn Read(IDictionary<string, object> line)
        {
            if (Json.Get(line, "parent_tool_use_id") != null) return null; // From a helper of Claude Code. Glide allows none.
            switch (Json.Str(line, "type"))
            {
                case "stream_event": ReadStream(Json.Child(line, "event")); break;
                case "assistant": ReadBlocks(line); break;
                case "user": if (Json.BoolOr(line, "isReplay", false)) _taken++; break;
                case "rate_limit_event": ReadPlan(Json.Child(line, "rate_limit_info")); break;
                case "system": ReadSystem(line); break;
                case "result": ReadResult(line); break;
            }
            if (_ready == null || !_planConfirmed) return null;
            ModelTurn turn = _ready;
            _ready = null;
            _gaveAhead = _brokeOff = false;
            turn.Usage = _usage;
            _usage = new Usage();
            return turn;
        }

        // ----- a reply as it arrives -----

        private void ReadStream(IDictionary<string, object> e)
        {
            switch (Json.Str(e, "type"))
            {
                case "message_start":
                    Discard(_reply); // One that never ended does not count.
                    Withdraw();
                    _reply = new Reply();
                    _partial = null;
                    _error = null;
                    var message = Json.Child(e, "message");
                    CheckModel(Json.Str(message, "model"));
                    var used = Json.Child(message, "usage");
                    _usage.Input += Json.IntOr(used, "input_tokens", 0);
                    _usage.CacheWrite += Json.IntOr(used, "cache_creation_input_tokens", 0);
                    _usage.CacheRead += Json.IntOr(used, "cache_read_input_tokens", 0);
                    break;
                case "content_block_start":
                    var block = Json.Child(e, "content_block");
                    _partial = _reply != null && Json.Str(block, "type") == "tool_use" && Json.Str(block, "name") == Tool ? new PartialCall(Json.Str(block, "id")) : null;
                    break;
                case "content_block_delta":
                    string piece = _partial == null ? null : Json.Str(Json.Child(e, "delta"), "partial_json");
                    if (piece == null || _brokeOff) break;
                    foreach (ToolCall c in _partial.Add(piece)) if (Ahead(c)) { _begun.Add(_partial.Id); _gaveAhead = true; }
                    break;
                case "content_block_stop":
                    _partial = null;
                    break;
                case "message_delta":
                    if (_reply == null) break;
                    _reply.End = Json.Str(Json.Child(e, "delta"), "stop_reason");
                    _reply.Output = Json.IntOr(Json.Child(e, "usage"), "output_tokens", 0);
                    break;
                case "message_stop":
                    Reply whole = _reply;
                    _reply = null;
                    if (whole != null) Finish(whole);
                    break;
            }
        }

        private void ReadBlocks(IDictionary<string, object> line)
        {
            var message = Json.Child(line, "message");
            var blocks = Json.Objects(message, "content").ToList();
            if (Json.BoolOr(line, "is_api_error_message", false) || Json.Str(message, "model") == "<synthetic>")
            {
                _error = Json.Str(line, "error") ?? "unknown";
                _errorName = Json.Str(line, "api_error");
                _errorText = string.Join(" ", blocks.Select(b => Json.Str(b, "text")).Where(t => t != null));
                _errorLimit = Json.Child(Json.Child(line, "api_error_params"), "rate_limit_info");
                return;
            }
            // Blocks outside a reply that is being followed cannot be known to be complete.
            Reply to = _reply ?? new Reply();
            foreach (var b in blocks)
            {
                switch (Json.Str(b, "type"))
                {
                    case "text": AddText(to.Words, Json.Str(b, "text")); break;
                    case "thinking": AddText(to.Notes, Json.Str(b, "thinking")); break;
                    case "tool_use":
                        // Claude Code itself answers calls of tools that do not exist.
                        if (Json.Str(b, "name") == Tool) to.Calls.Add(new KeyValuePair<string, IDictionary<string, object>>(Json.Str(b, "id"), Json.Child(b, "input")));
                        break;
                }
            }
            if (to != _reply) Discard(to);
        }

        private static void AddText(List<string> to, string s) { if (!string.IsNullOrWhiteSpace(s)) to.Add(s.Trim()); }

        private void Finish(Reply r)
        {
            _usage.Output += r.Output;
            if (r.End == "tool_use" && r.Calls.Count > 0)
            {
                _broken = 0;
                var turn = new ModelTurn { Message = string.Join("\n", _words.Concat(r.Words)) };
                _words.Clear();
                foreach (var c in r.Calls) turn.Calls.AddRange(ComputerTool.Read(c.Key, c.Value));
                foreach (var c in turn.Calls.Where(c => c.Note.Length == 0)) c.Note = string.Join(" ", r.Notes);
                turn.Last = Json.BoolOr(r.Calls[r.Calls.Count - 1].Value, "last", false);
                _ready = turn;
                return;
            }
            bool begun = Withdraw();
            Discard(r);
            if (r.End == "end_turn" && r.Calls.Count == 0) { _broken = 0; _words.AddRange(r.Words); return; }
            // Claude Code goes on by itself after what follows. The app only has to make sure that nothing is carried out.
            if (r.End == "refusal") { Notice("A safety check stopped Claude\u2019s reply. Nothing " + (begun ? "more " : "") + "from it was carried out."); return; }
            if (++_broken > MaxBroken) throw new AssistantException("Claude\u2019s replies kept breaking off, so the task was stopped. Try again, or try a smaller task.", "broken_replies");
        }

        private void Discard(Reply r)
        {
            if (r == null) return;
            foreach (var c in r.Calls) Discarded(c.Key);
        }

        // ----- everything around it -----

        private void ReadSystem(IDictionary<string, object> line)
        {
            switch (Json.Str(line, "subtype"))
            {
                case "init":
                    // Second line of defence. Glide has already hidden every key it knows of.
                    if (Json.Str(line, "apiKeySource") != "none") throw new AssistantException("Claude Code did not confirm that it uses your plan and not an API key, so the task was stopped before anything was done.", "api_key");
                    var tools = ((Json.Get(line, "tools") as IEnumerable) ?? new object[0]).Cast<object>().ToList();
                    if (!tools.Contains(Tool)) throw new AssistantException("Claude Code could not connect to Glide, so the task was stopped. Try again.", "no_tool");
                    // With any other tool, Claude could act without the checks and approvals in this app.
                    if (tools.Count > 1) throw new AssistantException("This version of Claude Code offers Claude tools that Glide cannot check (" + TargetInfo.Shorten(string.Join(", ", tools.Where(t => !Tool.Equals(t))), 100) + "). The task was stopped before anything was done.", "other_tools");
                    break;
                case "api_retry":
                    Progress((Json.Get(line, "error_status") == null ? "Can\u2019t reach Anthropic" : "Claude is busy") + ". Trying again (" + Json.IntOr(line, "attempt", 1) + " of " + Json.IntOr(line, "max_retries", 1) + ")");
                    break;
                case "status":
                    if (Json.Str(line, "status") == "compacting") Progress("This conversation is long, so Claude sums it up before going on");
                    break;
                case "model_refusal_fallback":
                    string next = Json.Str(line, "fallback_model");
                    ModelChanged = true;
                    _changedTo = next;
                    Notice("A safety check stopped " + ModelName(_model) + " again, so Claude Code goes on with " + ModelName(next) + ".");
                    break;
            }
        }

        private string _changedTo;

        private void CheckModel(string actual)
        {
            if (string.IsNullOrEmpty(actual) || actual.StartsWith(_model, StringComparison.Ordinal) || (_changedTo != null && actual.StartsWith(_changedTo, StringComparison.Ordinal))) return;
            ModelChanged = true;
            _changedTo = actual;
            Notice("Claude Code is using " + ModelName(actual) + " for now, not " + ModelName(_model) + ".");
        }

        /// <summary>claude-opus-5-6 becomes Claude Opus 5.6.</summary>
        public static string ModelName(string id)
        {
            var parts = (id ?? "").Split('-').Where(p => p.Length > 0 && p.Length < 8).ToList(); // Leaves out a date at the end.
            string name = string.Join(" ", parts.Where(p => !char.IsDigit(p[0])).Select(p => char.ToUpperInvariant(p[0]) + p.Substring(1)));
            return (name + " " + string.Join(".", parts.Where(p => char.IsDigit(p[0])))).Trim();
        }

        /// <summary>
        /// Paid extra usage is off unless the user bought it. When it is on, Claude Code goes on past the plan's limit
        /// without saying so, and that costs money. So Glide does not work at all while it is on.
        /// </summary>
        private void ReadPlan(IDictionary<string, object> info)
        {
            string extra = Json.Str(info, "overageStatus");
            if (extra == "allowed" || extra == "allowed_warning" || Json.BoolOr(info, "isUsingOverage", false) || Json.BoolOr(info, "overageInUse", false) || Json.BoolOr(info, "overageEnabled", false))
                throw new AssistantException("Paid extra usage is switched on for your Claude account, so this could cost money beyond your plan. Glide stopped and carried out nothing more. Switch \u201CUsage credits\u201D off at claude.ai/settings/usage, then try again.", "paid_usage");
            string status = Json.Str(info, "status");
            if (status == null) return;
            _planConfirmed = status == "allowed" || status == "allowed_warning";
            string kind = Json.Str(info, "rateLimitType");
            var windows = Json.Child(info, "unifiedWindows");
            double? used = Json.Number(info, "utilization");
            var plan = new PlanUse
            {
                FiveHours = Json.Number(Json.Child(windows, "five_hour"), "utilization") ?? (kind == "five_hour" ? used : null),
                Week = Json.Number(Json.Child(windows, "seven_day"), "utilization") ?? (kind == "seven_day" ? used : null)
            };
            if (plan.FiveHours.HasValue || plan.Week.HasValue) Plan(plan);
        }

        public static AssistantException PlanUnclear()
        {
            return new AssistantException("Claude Code did not confirm that your plan covers this without extra cost, so nothing was carried out. Try again later.", "plan_unclear");
        }

        private void ReadResult(IDictionary<string, object> line)
        {
            Discard(_reply);
            _reply = null;
            if (Json.BoolOr(line, "is_error", false) || Json.Str(line, "subtype") != "success") throw Explain(line);
            if (_taken > 0 && _taken < _sent) return; // Claude has yet to read something the user added, and goes on with it.
            if (!_planConfirmed) throw PlanUnclear();
            string words = string.Join("\n", _words);
            _words.Clear();
            _ready = new ModelTurn { Message = words.Length > 0 ? words : (Json.Str(line, "result") ?? "").Trim() };
        }

        private AssistantException Explain(IDictionary<string, object> result)
        {
            if (Json.Str(result, "stop_reason") == "refusal") return new AssistantException("Claude declined this request. Nothing from that reply was carried out.", "refusal");
            switch (_error)
            {
                case "rate_limit":
                    if (_errorLimit == null && _errorName != "usage_limit_reached") return new AssistantException("Anthropic is limiting requests from this account right now. Try again in a minute.", "rate_limit");
                    string kind = Json.Str(_errorLimit, "rateLimitType") ?? "";
                    DateTime? reset = Json.Time(_errorLimit, "resetsAt");
                    return new AssistantException("You\u2019ve reached the " + (kind == "five_hour" ? "5-hour limit" : kind.StartsWith("seven_day", StringComparison.Ordinal) ? "weekly limit" : "limit") + " of your Claude plan, so the task was stopped. "
                        + (reset.HasValue ? "It resets " + When(reset.Value, DateTime.Now) + ". " : "") + "Nothing extra was charged.", "plan_limit");
                case "authentication_failed":
                case "oauth_org_not_allowed":
                    return new AssistantException("Claude Code\u2019s sign-in no longer works. Open Settings and sign in again.", "signed_out");
                case "billing_error":
                    return new AssistantException("Your Claude plan does not cover this request without paid extra usage, so the task was stopped. Nothing extra was charged.", "billing");
                case "overloaded":
                    return new AssistantException("Claude is very busy right now. Try again in a few minutes.", "overloaded");
                case "model_not_found":
                    return new AssistantException(ModelName(_model) + " is not available with your plan. Pick the other model in Settings.", "no_model");
                case "server_error":
                    if (_errorName != "connection_failed") return new AssistantException("Anthropic is having trouble right now. Try again in a few minutes.", "server_error");
                    return new AssistantException("Couldn\u2019t reach Anthropic. Check your internet connection and try again.", "offline");
            }
            string detail = TargetInfo.Shorten(Redactor.Clean(_errorText ?? Json.Str(result, "result") ?? ""), 300);
            // Claude Code normally sums up a long conversation by itself. This is for when it could not.
            if (detail.Contains("too large") || detail.Contains("too long")) return new AssistantException("This conversation became too long for Claude, so the task was stopped. Send a follow-up to carry on.", "too_long");
            return new AssistantException("Claude Code reported a problem, so the task was stopped." + (detail.Length == 0 ? "" : " Details: " + detail), "claude_code");
        }

        public static string When(DateTime moment, DateTime now)
        {
            string time = moment.ToString("t", CultureInfo.CurrentCulture);
            return moment.Date == now.Date ? "at " + time : "on " + moment.ToString("dddd", CultureInfo.CurrentCulture) + " at " + time;
        }
    }

    /// <summary>
    /// A call of Glide's tool that is still being written. It gives out each action once its last bracket is there. The
    /// note has to come first, because the safety rules look at it. Without one, everything waits for the whole reply.
    /// </summary>
    public sealed class PartialCall
    {
        public readonly string Id;
        private readonly StringBuilder _text = new StringBuilder();
        private int _at, _depth, _string, _action = -1, _next;
        private bool _quoted, _escaped, _actions, _given_up;
        private string _key, _note = "";

        public PartialCall(string id) { Id = id; }

        /// <summary>Takes the next piece of the text and returns the actions that are complete with it.</summary>
        public List<ToolCall> Add(string piece)
        {
            var ready = new List<ToolCall>();
            _text.Append(piece);
            for (; _at < _text.Length && !_given_up; _at++)
            {
                char c = _text[_at];
                if (_quoted)
                {
                    if (_escaped) _escaped = false;
                    else if (c == '\\') _escaped = true;
                    else if (c == '"') { _quoted = false; if (_depth == 1) Word(_text.ToString(_string, _at - _string + 1)); }
                    continue;
                }
                switch (c)
                {
                    case '"': _quoted = true; _string = _at; break;
                    case ',': if (_depth == 1) _key = null; break;
                    case '[': if (++_depth == 2) _actions = _key == "actions"; break;
                    case '{': if (++_depth == 3 && _actions) _action = _at; break;
                    case ']': if (--_depth == 1) _actions = false; break;
                    case '}':
                        if (--_depth != 2 || _action < 0) break;
                        IDictionary<string, object> action = Read(_text.ToString(_action, _at - _action + 1));
                        _action = -1;
                        if (action == null || _note.Length == 0 || _next >= ComputerTool.MaxActions) _given_up = true;
                        else ready.Add(ComputerTool.One(Id, _next++, action, _note));
                        break;
                }
            }
            return ready;
        }

        /// <summary>A name or a text at the top level.</summary>
        private void Word(string quoted)
        {
            IDictionary<string, object> d = Read("{\"it\":" + quoted + "}");
            string word = d == null ? "" : Json.Str(d, "it") ?? "";
            if (_key == null) _key = word;
            else if (_key == "note") _note = ComputerTool.Note(word);
        }

        private static IDictionary<string, object> Read(string json)
        {
            try { return Json.ReadObject(json); }
            catch (ProtocolException) { return null; }
        }
    }
}
