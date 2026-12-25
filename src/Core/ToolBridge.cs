using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Glide.Core
{
    /// <summary>
    /// Offers Glide's tool to Claude Code. Claude Code starts "Glide.exe --bridge name", which only passes lines
    /// between Claude Code and this class. Nothing that arrives here makes the app act: actions are taken from
    /// Claude's complete replies (see <see cref="ReplyReader"/>), and a call here just waits for its answer.
    /// </summary>
    public sealed class ToolBridge : IDisposable
    {
        private readonly object _gate = new object();
        private readonly NamedPipeServerStream _pipe;
        private readonly LineWriter _out;
        private readonly Func<uint, bool> _mayConnect;
        /// <summary>Calls without an answer yet: the call's ID and the request it came with.</summary>
        private readonly Dictionary<string, object> _waiting = new Dictionary<string, object>();
        /// <summary>Answers whose call has not arrived yet. Claude Code sends the calls of one reply one by one.</summary>
        private readonly Dictionary<string, object> _answers = new Dictionary<string, object>();
        private volatile bool _closed;

        public readonly string Name;
        /// <summary>The connection could not be made or broke. Called on a background thread.</summary>
        public Action Failed = delegate { };

        /// <param name="mayConnect">Says whether a process may use the tool, by its ID.</param>
        public ToolBridge(Func<uint, bool> mayConnect)
        {
            _mayConnect = mayConnect;
            var random = new byte[16];
            using (var r = RandomNumberGenerator.Create()) r.GetBytes(random);
            Name = "glide-" + BitConverter.ToString(random).Replace("-", "").ToLowerInvariant();
            var rights = new PipeSecurity();
            rights.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
            rights.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User, PipeAccessRights.FullControl, AccessControlType.Allow));
            _pipe = new NamedPipeServerStream(Name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 65536, 65536, rights);
            _out = new LineWriter(_pipe);
        }

        public void Start() { new Thread(Serve) { IsBackground = true, Name = "tool bridge" }.Start(); }

        private void Serve()
        {
            try
            {
                _pipe.WaitForConnection();
                uint client;
                if (Native.GetNamedPipeClientProcessId(_pipe.SafePipeHandle, out client) && _mayConnect(client))
                {
                    var lines = new StreamReader(_pipe, new UTF8Encoding(false));
                    for (string line = lines.ReadLine(); line != null; line = lines.ReadLine()) Handle(line);
                }
            }
            catch (Exception) { } // The pipe broke or was closed. Either way it is over.
            if (_closed) return;
            Dispose();
            Failed();
        }

        private void Handle(string line)
        {
            var message = Json.ReadObject(line);
            object id = Json.Get(message, "id");
            if (id == null) return; // Only for information.
            var given = Json.Child(message, "params");
            switch (Json.Str(message, "method"))
            {
                case "initialize":
                    Reply(id, Json.Obj("protocolVersion", Json.Str(given, "protocolVersion"), "capabilities", Json.Obj("tools", Json.Obj()), "serverInfo", Json.Obj("name", "glide", "version", "1")));
                    break;
                case "ping":
                    Reply(id, Json.Obj());
                    break;
                case "tools/list":
                    Reply(id, Json.Obj("tools", new[] { ComputerTool.Definition() }));
                    break;
                case "tools/call":
                    string call = Json.Str(Json.Child(given, "_meta"), "claudecode/toolUseId");
                    if (call == null) throw new ProtocolException("A call without its ID cannot be matched to a reply.");
                    object answer;
                    lock (_gate)
                    {
                        if (_answers.TryGetValue(call, out answer)) _answers.Remove(call);
                        else _waiting[call] = id;
                    }
                    if (answer != null) Reply(id, answer);
                    break;
                default:
                    _out.Send(Json.Obj("jsonrpc", "2.0", "id", id, "error", Json.Obj("code", -32601, "message", "Method not found")));
                    break;
            }
        }

        /// <summary>Gives a call its answer, now or as soon as the call arrives.</summary>
        public void Answer(string call, object answer)
        {
            object id;
            lock (_gate)
            {
                if (_waiting.TryGetValue(call, out id)) _waiting.Remove(call);
                else _answers[call] = answer;
            }
            if (id != null) Reply(id, answer);
        }

        private void Reply(object id, object result) { _out.Send(Json.Obj("jsonrpc", "2.0", "id", id, "result", result)); }

        public void Dispose()
        {
            _closed = true;
            _pipe.Dispose();
        }

        // ----- the other end, run by Claude Code -----

        /// <summary>Passes everything on between Claude Code and the pipe until one side ends.</summary>
        public static int Relay(string name)
        {
            try
            {
                using (var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous))
                {
                    pipe.Connect(5000);
                    Task.WaitAny(Copy(Console.OpenStandardInput(), pipe), Copy(pipe, Console.OpenStandardOutput()));
                }
                return 0;
            }
            catch (Exception) { return 1; } // Claude Code reports a tool that does not start, and Glide then ends the task.
        }

        private static Task Copy(Stream from, Stream to)
        {
            return Task.Factory.StartNew(delegate
            {
                var buffer = new byte[65536];
                try { for (int n = from.Read(buffer, 0, buffer.Length); n > 0; n = from.Read(buffer, 0, buffer.Length)) { to.Write(buffer, 0, n); to.Flush(); } }
                catch (IOException) { }
                catch (ObjectDisposedException) { }
            }, TaskCreationOptions.LongRunning);
        }
    }

    /// <summary>
    /// Writes messages one after the other, a line each. The caller never waits, so that a reader that is
    /// stuck cannot keep Stop from working.
    /// </summary>
    public sealed class LineWriter
    {
        private readonly Stream _to;
        private Task _last = Task.FromResult(0);

        public LineWriter(Stream to) { _to = to; }

        public void Send(object message)
        {
            byte[] line = Encoding.UTF8.GetBytes(Json.Write(message) + "\n");
            lock (_to) _last = _last.ContinueWith(delegate
            {
                try
                {
                    _to.Write(line, 0, line.Length);
                    _to.Flush();
                }
                catch (Exception) { } // The other side has ended or was closed. Whoever reads from it notices as well.
            }, TaskScheduler.Default);
        }
    }
}
