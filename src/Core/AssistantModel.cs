using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Glide.Core
{
    /// <summary>One action Claude asked for, still unparsed.</summary>
    public sealed class ToolCall
    {
        public string Id;
        public string Name;
        public IDictionary<string, object> Input;
        /// <summary>What Claude says this step is for.</summary>
        public string Note = "";
    }

    /// <summary>The app's answer to one action. Every action must get exactly one.</summary>
    public sealed class ToolResult
    {
        public string Id;
        public string Text;
        public bool IsError;
        public EncodedImage Image;
        /// <summary>What came up on the screen before this picture and was gone again. See <see cref="LiveView"/>.</summary>
        public List<EncodedImage> Passed = new List<EncodedImage>();
        /// <summary>The name of the action, for steps that began before the whole reply was here.</summary>
        public string Did;

        public static ToolResult Ok(string id, string text) { return new ToolResult { Id = id, Text = text }; }
        public static ToolResult Error(string id, string text) { return new ToolResult { Id = id, Text = text, IsError = true }; }
        public static ToolResult Picture(string id, EncodedImage image) { return new ToolResult { Id = id, Image = image }; }
    }

    public sealed class EncodedImage
    {
        public byte[] Bytes;
        public string MediaType;
        public int Width, Height;
        /// <summary>A line that explains the picture to Claude, if it is not simply the screen as it is.</summary>
        public string Caption = "";
        /// <summary>The number of this look at the live screen, and that of the look before. 0 for any other picture.</summary>
        public long Look, Before;
        /// <summary>
        /// Only what is new since the look before, each with its place. Null if there is no use in that, empty if nothing
        /// is new. Claude pays for a picture by its size, and most steps change little.
        /// </summary>
        public List<EncodedImage> Parts;
        /// <summary>Where a part begins on the screen, in pixels of the whole picture.</summary>
        public int X, Y;
        /// <summary>Makes the whole picture after all. Only if there are parts.</summary>
        public Func<EncodedImage> TakeWhole;

        public EncodedImage Whole() { return Parts == null ? this : TakeWhole(); }
    }

    /// <summary>One complete reply: actions to carry out, or a closing message.</summary>
    public sealed class ModelTurn
    {
        /// <summary>What Claude wrote for the user.</summary>
        public string Message = "";
        public List<ToolCall> Calls = new List<ToolCall>();
        public Usage Usage = new Usage();
        /// <summary>Claude expects nothing to be left to do after these actions.</summary>
        public bool Last;
    }

    /// <summary>Token counts, for the log.</summary>
    public sealed class Usage
    {
        public long Input, CacheWrite, CacheRead, Output;
        public void Add(Usage o) { Input += o.Input; CacheWrite += o.CacheWrite; CacheRead += o.CacheRead; Output += o.Output; }
    }

    public interface IAssistantModel
    {
        /// <summary>Hands over what happened and waits for the next complete reply.</summary>
        /// <param name="answers">One for each action of the last reply, in the same order.</param>
        /// <param name="userText">The instruction, or what the user added since. Null if there is nothing new.</param>
        /// <param name="screen">What the screen shows, if there are no answers that would bring a picture. Otherwise null.</param>
        Task<ModelTurn> NextAsync(IList<ToolResult> answers, string userText, EncodedImage screen, CancellationToken stop);

        /// <summary>
        /// Called with each action of a reply as soon as it is known, while Claude still writes the rest. The reply may
        /// yet break off, so only steps that do no harm may begin on this. If it does, this is called with null, and no
        /// further step may begin before the next reply is complete. Called on a background thread. Can be null.
        /// </summary>
        Action<ToolCall> Ahead { get; set; }

        /// <summary>The task ended early, so the last reply gets no more answers. Takes effect at once.</summary>
        void Abandon();
    }

    /// <summary>A problem worth showing to the user as is.</summary>
    public sealed class AssistantException : Exception
    {
        /// <summary>A short name for the log, which never gets the message itself.</summary>
        public readonly string Kind;
        public AssistantException(string message, string kind = "other") : base(message) { Kind = kind; }
    }

    public sealed class ClaudeOptions
    {
        public const string Opus = "claude-opus-5-6";
        public const string Sonnet = "claude-sonnet-5-6";
        /// <summary>What Glide uses unless the user picks another one.</summary>
        public const string Usual = Sonnet;
        public string Model = Usual;
        /// <summary>low, medium or high: how much Claude thinks before acting.</summary>
        public string Effort = "medium";
    }
}
