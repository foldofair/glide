using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Glide.Core
{
    /// <summary>
    /// Something that reaches beyond the screen, such as sending or deleting. Knows how it is called on buttons, and
    /// with which words people ask for it.
    /// </summary>
    public sealed class Deed
    {
        /// <summary>A short name for the log.</summary>
        public readonly string Name;
        /// <summary>Why Glide asks when the user has not asked for it.</summary>
        public readonly string Unasked;
        /// <summary>The words mean something else in a sentence, as in "runs the search" or "follows the link".</summary>
        private readonly bool _onlyOnLabels;
        private readonly Regex _label, _wish;

        private Deed(string name, string unasked, string label, string wish, bool onlyOnLabels = false)
        {
            Name = name;
            Unasked = unasked;
            _onlyOnLabels = onlyOnLabels;
            _label = Words(label);
            _wish = wish == null ? null : Words(wish);
        }

        private static Regex Words(string pattern) { return new Regex(@"(?<!\w)(?:" + pattern + @")(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant); }

        /// <summary>
        /// An order to spend money, where a request begins: "buy the blue one", but not "a good place to buy shirts".
        /// Wide on purpose: it only decides whether a button that takes money may be pressed at the end.
        /// </summary>
        private const string AsksToPay =
            @"(?<=(?:^|[.!?,;:\n""\u201C\u201D]|\b(?:and|then|please|also|you|now|just|or|but|should|must|quickly|go|ahead|kindly|so|next|later|afterwards|finally|let.s|(?:want|like|love|need|going|ready|have|able|try|you|me|us|remember|forget) to))\s*)" +
            @"(?:buy|purchase|(?:re-?)?order|pay|book|reserve|rent|hire|donate|tip|subscribe|renew|upgrade|sell|top ?up|recharge|check ?out|(?:get|grab|fetch|bring) (?:me|us|him|her|them|one|two|three|some|an?|my|\d+)(?!\s+(?:\w+\s+){0,3}?(?:summary|list|overview|idea|info\w*|details?|links?|answers?|news|weather|forecast|translation|screenshots?|pictures?|photos?|files?|copy|report|page|map|directions?|route|numbers?|address|time|prices?|definition|explanation|reminder|to)\b)|" +
            @"(?:place|complete|finish|confirm|submit|make) (?:(?:the|my|an?|this|that|your) )?(?:\w+ )?(?:order|purchase|payment|checkout|booking|reservation|bid|donation|trade)|" +
            @"(?:press|click|tap|hit|choose|select)\w* (?:on )?(?:the )?(?:buy|pay|order|purchase|checkout|check out|place|donate|book|reserve|subscribe)|(?:start|begin|get|activate) (?:(?:the|my|an?|your) )?(?:\w+ )?trial|" +
            @"(?:send|transfer|give) (?:\w+ ){0,3}?(?:[$\u20AC\u00A3\u20B9\u00A5] ?\d[\d.,]*|\d[\d.,]* ?(?:dollars?|euros?|rupees?|pounds?|bucks|rs|usd|eur|inr|gbp)))";

        public static readonly Deed Pay = new Deed("pay", "This can cost money, so check the price first.",
            @"buy|purchase|pay|place (?:(?:your|my|the|an?) )?(?:order|bid)|order (?:now|and pay)|(?:submit|complete|confirm|finish) (?:(?:your|my|the) )?(?:order|purchase|payment|checkout)|" +
            @"donate|transfer|withdraw|deposit|trade|sell|start (?:(?:your|my|a|the) )?(?:\S+ )?trial|top ?up|recharge|^\W*[$\u20AC\u00A3\u20B9\u00A5] ?\d[\d.,]*\W*$|(?:subscribe|get|start|join|continue|confirm|book|reserve|order|upgrade|renew|rent|check ?out|submit)\b.{0,30}?[$\u20AC\u00A3\u20B9\u00A5] ?\d[\d.,]*", AsksToPay);

        public static readonly Deed Delete = new Deed("delete", "You did not ask for anything to be deleted.",
            @"delete|remove|discard|erase|wipe|unsend|don.t save|(?:move|send|throw)\w* (?:it |this |them )?(?:to|in|into) (?:the )?(?:recycle |recycling )?(?:bin|trash)|empty (?:the )?(?:recycle |recycling )?(?:bin|trash|spam|folder)|" +
            @"clear (?:all|everything|history|data|browsing|chat|cache|cookies)",
            @"delet\w*|remov\w*|eras\w*|trash|(?:in|to) the (?:recycle )?bin|discard\w*|get(?:ting)? rid of|clear\w*|empty\w*|clean\w* (?:it |this |that |them |the \w+ )?(?:up|out)|wip(?:e|ing)|throw\w* (?:\w+ )?(?:away|out)|unsend|" +
            @"without saving|(?:don.t|do not|not) save");

        public static readonly Deed Send = new Deed("send", "You did not ask for anything to be sent.",
            @"send|post|publish|tweet|repost", AsksToSend);

        /// <summary>Usually opens a box to write in, so wanting to write something is enough.</summary>
        public static readonly Deed Reply = new Deed("reply", "You did not ask for anything to be sent.",
            @"reply|reply all|forward|share|comment|invite", AsksToSend + @"|repl(?:y|ies)|answer|respon(?:se|d)|forward|comments?|shar(?:e|ing)|invit\w*|draft\w*|writ(?:e|ing)|message|e-?mail|mail|post");

        public static readonly Deed Submit = new Deed("submit", "You did not ask for this to be submitted.",
            @"submit", AsksToSend + @"|appl(?:y|ying)|regist\w*|enrol\w*|sign (?:me )?up|(?:hand|turn) (?:it |this )?in|complet\w*|finish\w*|book|log my|file (?:a|my|the)|check|look up|search\w*|find");

        public static readonly Deed Replace = new Deed("replace", "This replaces something that is there already.",
            @"overwrite|replace", @"overwrit\w*|replac\w*|sav\w* over|swap|substitut\w*|chang\w*", true);

        public static readonly Deed SignIn = new Deed("sign-in", "You did not ask to sign in or out here.",
            @"sign ?(?:in|out|up|on|off)|log ?(?:in|out|on|off)|register|create (?:(?:an?|your|my|new) )*account|switch account|continue (?:with|as)",
            @"sign(?:ing)? ?(?:me )?(?:in|out|up|on|off)|log(?:ging)? ?(?:me )?(?:in|out|on|off|into)|regist\w*|(?:an?|my|new|the|other) \w* ?account");

        public static readonly Deed Consent = new Deed("consent", "This agrees to something in your name.",
            @"accept|agree|allow|authori[sz]e|grant|consent|approve|permit|trust|connect", @"accept\w*|agree\w*|allow\w*|authori[sz]\w*|grant\w*|consent\w*|approv\w*|permi\w*|trust|connect\w*|confirm\w*|pair\w*|link");

        public static readonly Deed Install = new Deed("install", "You did not ask for anything to be installed.",
            @"install|repair|update (?:now|all|and)|upgrade", @"install\w*|set(?:ting)? ?(?:it |this )?up|download\w*|updat\w*|upgrad\w*|get|repair\w*");

        public static readonly Deed Uninstall = new Deed("uninstall", "You did not ask for anything to be uninstalled.",
            @"uninstall", @"uninstall\w*|remov\w*|delet\w*|get(?:ting)? rid of");

        public static readonly Deed Power = new Deed("power", "You did not ask for this. Unsaved work could be lost.",
            @"restart|reboot|shut ?down|hibernate|sleep", @"restart\w*|reboot\w*|shut\w*|(?:turn|switch|power)\w* (?:(?:it|my|the|this) )?(?:(?:pc|computer|laptop|machine) )?off|sleep|hibernat\w*");

        public static readonly Deed Reset = new Deed("reset", "You did not ask for a reset.",
            @"reset|format|factory settings|restore (?:defaults?|factory)", @"reset\w*|format\w*|restor\w*|defaults?", true);

        /// <summary>Changes of settings, and everything that can be switched in Windows' own settings app.</summary>
        public static readonly Deed Setting = new Deed("setting", "You did not ask for this setting to be changed.",
            @"enable|disable|turn (?:on|off)|end task", @"settings?|turn\w*|switch\w*|enabl\w*|disabl\w*|chang\w*|set|adjust\w*|increas\w*|decreas\w*|rais\w*|lower\w*|reduc\w*|mak\w*|(?:un)?mut\w*|volume|bright\w*|dark\w*|" +
            @"connect\w*|disconnect\w*|pair\w*|install\w*|uninstall\w*|updat\w*|(?:de)?activat\w*|configur\w*|renam\w*|resolution|scal\w*|end|kill|clos\w*|quit|stop|remov\w*|add", true);

        public static readonly Deed Upload = new Deed("upload", "You did not ask for a file to be handed over.",
            @"upload|attach", @"upload\w*|attach\w*|add\w*|includ\w*|insert\w*|import\w*|put|" +
            @"(?:send|share|e-?mail|mail|post|submit|forward)\b.*\b(?:files?|photos?|pictures?|images?|pics?|documents?|docs?|pdfs?|videos?|screenshots?|reports?|slides|presentations?|spreadsheets?|folders?|attachments?|invoices?|cv|resume|\w+\.\w{2,5})");

        public static readonly Deed Print = new Deed("print", "You did not ask for anything to be printed.",
            @"print(?! preview| layout| settings)", @"print\w*");

        public static readonly Deed Call = new Deed("call", "You did not ask for a call or a meeting.",
            @"call|dial|join|go live|video call|voice call|start (?:(?:a|an|the|your) )?(?:meeting|video|call|recording|broadcast|stream)|hang up|(?:leave|end) (?:the )?(?:meeting|call)",
            @"call\w*|ring|phone|dial\w*|join\w*|meeting|video|stream\w*|(?:go|going) live|record\w*|hang\w*|leav\w*|pick up");

        public static readonly Deed Run = new Deed("run", "This starts a program. You did not ask for that.",
            @"run|execute", @"open\w*|run\w*|start\w*|launch\w*|install\w*|play\w*|execut\w*|set(?:ting)? ?(?:it |this )?up|test\w*|try|compil\w*|build\w*|debug\w*", true);

        /// <summary>Windows cannot tell what this does. Only the careful mode asks about it.</summary>
        public static readonly Deed Unclear = new Deed("unclear", "Windows can\u2019t tell what this does, so please have a look.", "(?!)", null);

        /// <summary>Asked for by the same word that is on the button.</summary>
        private static Deed Same(string name, string words, bool onlyOnLabels = false) { return new Deed(name, "You did not ask for this.", words, words, onlyOnLabels); }

        private static readonly Deed[] InOrder =
        {
            Pay, Delete, Uninstall, Send, Submit, Reply, Replace, SignIn, Consent, Install, Power, Reset, Setting, Upload, Print, Call, Run,
            Same("unsubscribe", "unsubscribe|unsubscribing"), Same("subscribe", "subscribe|subscribing|subscription"), Same("book", "book|booking|reserve|reservation|reserving"),
            Same("cancel", "cancel (?:(?:my|your|the|this|that) )?(?:\\w+ )?(?:subscription|order|booking|plan|reservation|appointment|membership|meeting|event|trip|flight|ticket)"),
            Same("archive", "archive|archiving", true), Same("block", "block|blocking", true), Same("report", "report", true), Same("vote", "vote|voting"), Same("merge", "merge|merging", true),
            Same("deploy", "deploy|deploying|release|ship", true), Same("follow", "follow|following", true), Same("unfollow", "unfollow|unfriend")
        };

        /// <summary>Verbs that also exist as nouns, as in "the last post".</summary>
        private const string AsksToSend =
            @"(?<!\b(?:the|an?|this|that|these|those|his|her|their|my|your|our|last|latest|first|next|new|each|every|any|which|blog|job|no|fast)\s)" +
            @"(?:send(?:ing)?(?!\s+me\b)|repl(?:y|ying)|respond(?:ing)?|forward(?:ing)?|post(?:ing)?|publish(?:ing)?|shar(?:e|ing)|re?tweet(?:ing)?|submit(?:ting)?|invit(?:e|ing)|ping|notify|dm|rsvp)|" +
            // Only where a request starts: "email Anna", but not "the email from Anna".
            @"(?<=(?:^|[.!?,;:\n]|\b(?:and|then|please|to|also|you|now|just|or|but|should|must|quickly|go|kindly|so|next|later|afterwards|finally))\s*)" +
            @"(?:tell|ask|message|text|e-?mail|mail|whatsapp|remind|inform|thank|wish|congratulate|answer|say|comment)(?!\s+(?:me|us|myself)\b)\s+\w+|" +
            @"let\s+(?!me\b|us\b)[\w'\u2019 ]{1,40}?\s+know|" +
            @"write\s+(?:back|to)|" +
            @"(?:write|type|leave|drop|put|shoot|give)\s+(?!me\b)(?:[\w'\u2019]+\s+){0,3}(?:message|text|dm|note|comment|reply|review)";

        private static readonly HashSet<string> Mild = new HashSet<string>("reply sign-in setting archive block report vote subscribe follow unfollow".Split(' '));
        /// <summary>Easy to take back, or only the way to something that is checked itself. If nobody is to be asked, it holds up nothing.</summary>
        public bool IsMild { get { return Mild.Contains(Name); } }

        private static readonly Dictionary<string, string> Forms = AllForms();

        private static Dictionary<string, string> AllForms()
        {
            var forms = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { "sent", "send" }, { "paid", "pay" }, { "bought", "buy" }, { "sold", "sell" } };
            foreach (string v in ("send post publish tweet repost submit reply forward share comment invite buy purchase pay place complete confirm finish donate transfer withdraw deposit trade sell delete remove " +
                "discard erase wipe unsend empty clear move throw sign log register create accept agree allow authorise authorize grant approve permit install uninstall repair upgrade update restart reboot shut " +
                "upload attach print call dial join start leave end hang book reserve cancel subscribe unsubscribe vote").Split(' '))
            {
                string e = v.EndsWith("e", StringComparison.Ordinal) ? v.Substring(0, v.Length - 1) : v, y = v.EndsWith("y", StringComparison.Ordinal) ? v.Substring(0, v.Length - 1) + "i" : v;
                foreach (string form in new[] { v + "s", v + "es", y + "es", v + "ing", e + "ing", v + v[v.Length - 1] + "ing", e + "ed", y + "ed", v + v[v.Length - 1] + "ed" }) forms[form] = v;
            }
            return forms;
        }

        /// <summary>"Sends", "sending" and "sent" all become "send".</summary>
        public static string BaseForms(string sentence)
        {
            return Regex.Replace(sentence, @"\w+", m => { string v; return Forms.TryGetValue(m.Value, out v) ? v : m.Value; });
        }

        /// <summary>What a label is about, the most serious first. Null if nothing in it reaches beyond the screen.</summary>
        public static Deed In(string label) { return InOrder.FirstOrDefault(d => d._label.IsMatch(label)); }

        /// <summary>Like <see cref="In"/>, but only if the label begins with it, as in "Delete account".</summary>
        public static Deed AtStart(string label) { return InOrder.FirstOrDefault(d => d.Begins(label)); }

        /// <summary>The same for a sentence.</summary>
        public static Deed InNote(string sentence) { return InOrder.FirstOrDefault(d => !d._onlyOnLabels && d._label.IsMatch(sentence)); }
        public static Deed AtStartOfNote(string sentence) { return InOrder.FirstOrDefault(d => !d._onlyOnLabels && d.Begins(sentence)); }

        private bool Begins(string text)
        {
            Match m = _label.Match(text);
            return m.Success && !text.Take(m.Index).Any(char.IsLetterOrDigit);
        }

        internal static IEnumerable<Deed> All { get { return InOrder; } }
        internal bool IsWishedIn(string text) { return _wish != null && _wish.IsMatch(text); }
        /// <summary>Asked for in so many words. "Add a note at the end" may be about a message as well, but does not say that it should go out.</summary>
        internal bool IsOrderedIn(string text) { return IsWishedIn(text) && (this == Pay || _label.IsMatch(BaseForms(text))); }
        /// <summary>True if one of these forbids it: "don't send", "without posting". The last word counts, as in "don't send it to Bob, send it to Anna".</summary>
        internal bool IsRefusedIn(string text)
        {
            int end = -1;
            foreach (Match m in Refusals.Matches(text))
                if (!(m.Groups["plain"].Success && Wishes.IsTold(text, m.Index)) && Means(m.Groups["what"].Value)) end = m.Index + m.Length;
            if (end < 0 || _wish == null) return end >= 0;
            for (Match m = _wish.Match(text, end); m.Success; m = m.NextMatch())
                if (!NotYet.IsMatch(text.Substring(0, m.Index))) return false;
            return true;
        }

        private bool Means(string what) { return _label.IsMatch(what) || (this == Send || this == Submit) && Sending.IsMatch(what) || this == Delete && Deleting.IsMatch(what); }

        /// <summary>"... before sending": the word that follows is no request.</summary>
        private static readonly Regex NotYet = new Regex(@"\b(?:before|until|till|without|when|if|once|after)\s+(?:(?:you|i|we|it|they)\s+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Refusals = new Regex(@"\b(?:(?<plain>don.?t|do not|never|not)|without|no need to|instead of|rather than|hold off(?: on)?|(?:wait|stop|pause)(?: right)? before|avoid)\s+(?<what>(?!forget|hesitate)(?:(?:you|to|yet|just|ever|actually|even)\s+)*\w+(?:\s+\w+)?)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Sending = new Regex(@"^(?:\w+\s+)?(?:send|reply|respond|post|publish|shar|forward|submit|tweet)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Deleting = new Regex(@"^(?:\w+\s+)?(?:delet|remov|eras|discard|clear)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    /// <summary>
    /// What the user has asked for, taken from their own typed and spoken words and from nothing else. Whoever asks
    /// for something to be sent has thereby allowed it, so nobody asks them a second time.
    /// </summary>
    public sealed class Wishes
    {
        private const string ClearYes = @"yes|yeah|yep|yup|sure|absolutely|definitely|of course|go ahead|please do|go for it|do (?:it|that)|proceed";
        /// <summary>These only agree if nothing else follows. "Okay, open YouTube" and "Go on YouTube" are new requests.</summary>
        private const string WeakYes = @"ok(?:ay)?|alright|all right|right|fine|good|great|perfect|cool|sounds good|looks good|go on|go|continue|carry on|keep going|correct|exactly|confirm(?:ed)?|approved?|that.s (?:right|fine|good|correct|it)";
        private static readonly Regex Yes = new Regex(@"^\W*(?:(?:glide|hey|oh|ah|um|uh|well|so|and|ok(?:ay)?)\W+)*(?:" + ClearYes + @")\b|" +
            @"^(?=.*\b(?:" + WeakYes + @")\b)(?:\W*\b(?:" + ClearYes + "|" + WeakYes + @"|please|now|then|it|that|this|so|and|just|with (?:it|that|this|the (?:order|payment|purchase|booking))|for me|glide|hey)\b)+\W*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex GoesOn = new Regex(@"\b(?:again|same|too|also|as well|likewise|retry|continue|carry on|keep going|finish|instead|another|one more|next one|still|not yet|yet)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        /// <summary>The user wants to have a look before anything happens.</summary>
        private static readonly Regex WantsALook = new Regex(@"\bshow (?:it |that |them |this )?(?:to )?me\b.*\b(?:first|before)\b|\blet me (?:(?:check|review|approve|confirm|decide)(?: (?:it|that|this|them))?|(?:see|read|look at|have a look at) (?:it|that|this|them)|have a look|look)(?= first| before|\s*(?:[.!?,;\n]|$))|" +
            @"\bask me (?:first|before)\b|\b(?:check|confirm) with me\b|\bwait for (?:me|my)\b|\bfor my (?:ok|okay|approval|review)\b|" +
            @"\bi(?:.ll| will) (?:check|review|send|do|post|submit|confirm|finish|press|hit|click)\b[^.!?,;\n]{0,30}?\b(?:myself|on my own|first|before)\b|\bi(?:.ll| will) (?:check|review|send|do|post|submit|confirm) (?:it|that|this|them)(?=\s*(?:[.!?,;\n]|$))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        /// <summary>"Tell Anna I'll send it myself": what follows is what Anna is told, and no instruction.</summary>
        private static readonly Regex Telling = new Regex(@"\b(?:(?:tell|say|inform|remind|ask|let)|(?:reply|respond|answer|write|message|text|e-?mail|mail|whatsapp)\b(?:(?!\b(?:but|and|then)\b)[^.!?,;\n])*\b(?:that|saying))\b(?:(?!\b(?:but|and|then)\b)[^.!?,;\n])*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        internal static bool IsTold(string said, int at) { return Telling.IsMatch(said.Substring(0, at)); }

        private readonly object _gate = new object();
        private readonly HashSet<Deed> _asked = new HashSet<Deed>(), _refused = new HashSet<Deed>();
        /// <summary>Asked for in so many words after the user wanted to have a look. So they have had it.</summary>
        private readonly HashSet<Deed> _ordered = new HashSet<Deed>();
        private readonly List<string> _words = new List<string>();
        private bool _lookFirst;
        /// <summary>The step that was last left for the user to decide.</summary>
        private Deed _left;
        private string _claudeSaid = "";

        /// <summary>What Claude said last. A "yes" from the user refers to that.</summary>
        public string ClaudeSaid
        {
            get { lock (_gate) return _claudeSaid; }
            set { lock (_gate) _claudeSaid = value ?? ""; }
        }

        /// <summary>A new instruction. What was asked for earlier only still counts if this one refers to it.</summary>
        public void Begin(string said)
        {
            lock (_gate)
            {
                if (!Yes.IsMatch(said) && !GoesOn.IsMatch(said) && !_claudeSaid.TrimEnd().EndsWith("?", StringComparison.Ordinal))
                {
                    _asked.Clear();
                    _refused.Clear();
                    _ordered.Clear();
                    _words.Clear();
                    _lookFirst = false;
                    _left = null;
                }
                Take(said);
            }
        }

        /// <summary>Something the user says on top while Claude is at work.</summary>
        public void Add(string said) { lock (_gate) Take(said); }

        private void Take(string said)
        {
            _words.Add(said);
            bool yes = Yes.IsMatch(said) && said.Length <= 80;
            bool look = WantsALook.Matches(said).Cast<Match>().Any(m => !IsTold(said, m.Index));
            if (look || yes) { _lookFirst = look; _ordered.Clear(); }
            foreach (Deed d in Deed.All)
            {
                bool clearly = yes && Claims(d) || d.IsOrderedIn(said);
                if (d.IsRefusedIn(said)) { _asked.Remove(d); _refused.Add(d); _ordered.Remove(d); }
                // What they have forbidden only counts as asked for again if they say so.
                else if (clearly || d.IsWishedIn(said) && !_refused.Contains(d)) { _refused.Remove(d); _asked.Add(d); if (clearly && !look) _ordered.Add(d); }
            }
        }

        private bool Claims(Deed d) { return d == _left || d.IsWishedIn(_claudeSaid) || Deed.InNote(Deed.BaseForms(_claudeSaid)) == d; }

        /// <summary>This step was left ready for the user. If they say yes to that, it is what they mean.</summary>
        public void Leave(Deed d) { lock (_gate) _left = d; }
        public bool Include(Deed d) { lock (_gate) return _asked.Contains(d) && !LookFirst(d); }
        /// <summary>The user does not want this: "write it, but don't send it".</summary>
        public bool Refuse(Deed d) { lock (_gate) return _refused.Contains(d); }
        /// <summary>The user wants to have a look at this, or do it in person.</summary>
        public bool LookFirst(Deed d) { lock (_gate) return _lookFirst && !_ordered.Contains(d); }

        /// <summary>True if the user has named this button, as in "press Share" or "click on Place your order".</summary>
        public bool Name(string label)
        {
            string t = Plain(label);
            if (t.Length < 2 || t.Length > 60) return false;
            var press = new Regex(@"\b(?:press|click|tap|hit|push|choose|select|pick)\w* (?:on )?(?:the )?" + Regex.Escape(t) + @"(?!\w)");
            lock (_gate) return _words.Any(w => press.IsMatch(Plain(w))) || t.IndexOf(' ') > 0 && Quote(label);
        }

        /// <summary>True if the user has said exactly this, as in "run ipconfig".</summary>
        public bool Quote(string text)
        {
            string t = Plain(text);
            lock (_gate) return t.Length > 1 && _words.Any(w => (" " + Plain(w) + " ").Contains(" " + t + " "));
        }

        private static string Plain(string s) { return Regex.Replace(s, @"[\s""\u201C\u201D'`,.!?]+", " ").Trim().ToLowerInvariant(); }

        /// <summary>True if one of these words comes up in what the user has said.</summary>
        public bool Mention(Regex words) { lock (_gate) return _words.Any(words.IsMatch); }
    }
}
