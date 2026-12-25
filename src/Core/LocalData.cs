using System;
using System.IO;
using System.Text;

namespace Glide.Core
{
    /// <summary>Preferences. The sign-in is not one of them: Claude Code keeps that itself.</summary>
    public sealed class Settings
    {
        public string Model = ClaudeOptions.Usual;
        public string Effort = "medium";
        public ApprovalMode Ask = ApprovalMode.Never;
        public bool AllowMouse = true;
        public bool AllowKeyboard = true;
        public bool AllowScroll = true;
        public bool PreviewOnly = false;
        public int LongEdge = 1920;
        public int MaxSteps = 40;
        public int MaxMinutes = 15;
        /// <summary>Starts right after the user has finished speaking. If not, the words are shown first.</summary>
        public bool RunAfterSpeech = true;
        public bool ListenForStop = false;
        /// <summary>After an instruction the microphone stays open for the next one, and after the last one for Glide's name.</summary>
        public bool KeepListening = true;
        /// <summary>The key to speak is Ctrl+Space, as in Skydive on a Mac, instead of Ctrl+Alt+Space.</summary>
        public bool TalkWithCtrlSpace = false;
        /// <summary>Glide begins with its window. If not, it begins by listening, and the window only comes when it is asked for.</summary>
        public bool StartWithWindow = false;
        public const string Bottom = "bottom", Right = "right", Top = "top";
        /// <summary>Where Glide is on the screen: in the middle of the lower edge, in the lower right corner, or in the middle of the upper edge.</summary>
        public string Place = Bottom;
        /// <summary>The window looks as Windows does, or always light or dark.</summary>
        public string Look = "windows";

        /// <summary>In the order of <see cref="ApprovalMode"/>.</summary>
        private static readonly string[] AskNames = { "never", "not-asked-for", "consequential", "everything" };

        public static Settings Load(string path)
        {
            var s = new Settings();
            try
            {
                var d = Json.ReadObject(File.ReadAllText(path, Encoding.UTF8));
                string model = Json.Str(d, "model");
                if (model == ClaudeOptions.Opus || model == ClaudeOptions.Sonnet) s.Model = model;
                string effort = Json.Str(d, "effort");
                if (effort == "low" || effort == "high") s.Effort = effort;
                // Before version 0.2 there was only "approveEverything". Later "unasked" was what everybody had who had
                // chosen nothing, so it is no choice either.
                string ask = Json.Str(d, "ask") ?? (Json.BoolOr(d, "approveEverything", false) ? "everything" : "");
                for (int i = 0; i < AskNames.Length; i++) if (ask == AskNames[i]) s.Ask = (ApprovalMode)i;
                s.AllowMouse = Json.BoolOr(d, "allowMouse", true);
                s.AllowKeyboard = Json.BoolOr(d, "allowKeyboard", true);
                s.AllowScroll = Json.BoolOr(d, "allowScroll", true);
                s.PreviewOnly = Json.BoolOr(d, "previewOnly", false);
                s.LongEdge = Json.IntOr(d, "longEdge", 1920) == 1280 ? 1280 : 1920;
                s.MaxSteps = Math.Max(1, Math.Min(200, Json.IntOr(d, "maxSteps", 40)));
                s.MaxMinutes = Math.Max(1, Math.Min(120, Json.IntOr(d, "maxMinutes", 15)));
                s.RunAfterSpeech = Json.BoolOr(d, "runAfterSpeech", true);
                s.ListenForStop = Json.BoolOr(d, "listenForStop", false);
                s.KeepListening = Json.BoolOr(d, "keepListening", true);
                s.TalkWithCtrlSpace = Json.BoolOr(d, "talkWithCtrlSpace", false);
                s.StartWithWindow = Json.BoolOr(d, "startWithWindow", false);
                string place = Json.Str(d, "place");
                if (place == Right || place == Top) s.Place = place;
                string look = Json.Str(d, "look");
                if (look == "light" || look == "dark") s.Look = look;
            }
            // A missing or damaged file means the defaults.
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ProtocolException) { }
            return s;
        }

        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, Json.Write(Json.Obj(
                "model", Model, "effort", Effort, "ask", AskNames[(int)Ask],
                "allowMouse", AllowMouse, "allowKeyboard", AllowKeyboard, "allowScroll", AllowScroll,
                "previewOnly", PreviewOnly, "longEdge", LongEdge, "maxSteps", MaxSteps, "maxMinutes", MaxMinutes,
                "runAfterSpeech", RunAfterSpeech, "listenForStop", ListenForStop, "keepListening", KeepListening, "talkWithCtrlSpace", TalkWithCtrlSpace, "startWithWindow", StartWithWindow, "place", Place, "look", Look)), new UTF8Encoding(false));
        }
    }
}
