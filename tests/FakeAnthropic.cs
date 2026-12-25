using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Glide.Core;

namespace Glide.Tests
{
    /// <summary>
    /// Stands in for Anthropic's servers on this PC. The real Claude Code can then be tried without a
    /// sign-in, without the internet and without using any of the plan.
    /// </summary>
    public sealed class FakeAnthropic : IDisposable
    {
        public sealed class Request
        {
            public string Method, Path, Body;
            public readonly Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        private readonly TcpListener _listener = new TcpListener(IPAddress.Loopback, 0);
        private readonly List<Request> _requests = new List<Request>();
        private int _id;

        /// <summary>Builds the answer to a request for a message. Called on a background thread.</summary>
        public Func<Request, string> Reply = r => null;
        /// <summary>Extra lines for the header of each answer, such as plan limits.</summary>
        public string ExtraHeaders = "";
        public int Status = 200;
        /// <summary>The model that says it wrote the reply.</summary>
        public string Model = "claude-sonnet-5-6";

        public FakeAnthropic()
        {
            _listener.Start();
            new Thread(Listen) { IsBackground = true, Name = "fake Anthropic" }.Start();
        }

        public string Address { get { return "http://127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port; } }

        /// <summary>Everything that arrived, in order.</summary>
        public List<Request> All() { lock (_requests) return _requests.ToList(); }

        /// <summary>Only the requests for a message.</summary>
        public List<Request> Messages() { return All().Where(IsMessage).ToList(); }

        private static bool IsMessage(Request r) { return r.Method == "POST" && r.Path.StartsWith("/v1/messages") && !r.Path.Contains("count_tokens"); }

        private void Listen()
        {
            while (true)
            {
                TcpClient client;
                try { client = _listener.AcceptTcpClient(); }
                catch (SocketException) { return; }
                catch (ObjectDisposedException) { return; }
                ThreadPool.QueueUserWorkItem(delegate { try { Serve(client); } catch (IOException) { } catch (ObjectDisposedException) { } finally { client.Close(); } });
            }
        }

        private void Serve(TcpClient client)
        {
            using (var s = new BufferedStream(client.GetStream()))
            {
                string first = Line(s);
                if (first.Length == 0) return;
                string[] parts = first.Split(' ');
                var r = new Request { Method = parts[0], Path = parts[1] };
                for (string h = Line(s); h.Length > 0; h = Line(s)) r.Headers[h.Substring(0, h.IndexOf(':'))] = h.Substring(h.IndexOf(':') + 1).Trim();
                r.Body = Encoding.UTF8.GetString(Body(s, r.Headers));
                lock (_requests) _requests.Add(r);
                string body = IsMessage(r) ? Reply(r) : null;
                string head = body == null
                    ? "HTTP/1.1 404 Not Found\r\nContent-Type: application/json\r\n"
                    : "HTTP/1.1 " + Status + (Status == 200 ? " OK\r\nContent-Type: text/event-stream\r\n" : " Error\r\nContent-Type: application/json\r\n") + ExtraHeaders;
                Write(s, head + "Connection: close\r\n\r\n");
                // A reply can hold pauses, to show what happens while it is still arriving.
                string[] pieces = (body ?? "{}").Split('\0');
                for (int i = 0; i < pieces.Length; i++)
                {
                    if (i % 2 == 0) Write(s, pieces[i]);
                    else if (pieces[i] == "lost") { client.LingerState = new LingerOption(true, 0); return; }
                    else Thread.Sleep(int.Parse(pieces[i]));
                }
            }
        }

        private static void Write(Stream s, string text)
        {
            byte[] all = Encoding.UTF8.GetBytes(text);
            s.Write(all, 0, all.Length);
            s.Flush();
        }

        private static string Line(Stream s)
        {
            var b = new StringBuilder();
            for (int c = s.ReadByte(); c >= 0 && c != '\n'; c = s.ReadByte()) if (c != '\r') b.Append((char)c);
            return b.ToString();
        }

        private static byte[] Body(Stream s, Dictionary<string, string> headers)
        {
            var all = new MemoryStream();
            string v;
            if (headers.TryGetValue("Content-Length", out v)) Copy(s, all, int.Parse(v));
            else if (headers.TryGetValue("Transfer-Encoding", out v))
                for (int n = Convert.ToInt32(Line(s), 16); n > 0; n = Convert.ToInt32(Line(s), 16)) { Copy(s, all, n); Line(s); }
            return all.ToArray();
        }

        private static void Copy(Stream from, Stream to, int count)
        {
            var buffer = new byte[65536];
            while (count > 0)
            {
                int n = from.Read(buffer, 0, Math.Min(count, buffer.Length));
                if (n <= 0) throw new IOException("The request ended early.");
                to.Write(buffer, 0, n);
                count -= n;
            }
        }

        /// <summary>When the five hours are over: in a little less than two hours.</summary>
        public static readonly long Reset = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds + 7000;

        /// <summary>Header lines about the limits of a plan. Shares go from 0 to 1.</summary>
        public static string Plan(string status, string paidUsage, double fiveHours = 0.41, double week = 0.34)
        {
            var c = System.Globalization.CultureInfo.InvariantCulture;
            var lines = new[]
            {
                "status: " + status, "representative-claim: five_hour", "reset: " + Reset, "overage-status: " + paidUsage,
                "5h-utilization: " + fiveHours.ToString(c), "5h-reset: " + Reset, "7d-utilization: " + week.ToString(c), "7d-reset: " + (Reset + 400000)
            };
            return string.Join("", lines.Select(l => "anthropic-ratelimit-unified-" + l + "\r\n"));
        }

        /// <summary>An error in place of a reply.</summary>
        public string Error(int status, string type)
        {
            Status = status;
            return Json.Write(Json.Obj("type", "error", "error", Json.Obj("type", type, "message", "A test error.")));
        }

        // ----- answers in the format of the Messages API -----

        public object Text(string text) { return Json.Obj("type", "text", "text", text); }
        public object Tool(string name, object input) { return Json.Obj("type", "tool_use", "id", "toolu_test_" + Interlocked.Increment(ref _id), "name", name, "input", input); }
        /// <summary>The same call, with a pause or a break after its first action.</summary>
        public object Slowly(object call, object then) { ((IDictionary<string, object>)call)["then"] = then; return call; }
        /// <summary>A pause while the reply is arriving, in milliseconds.</summary>
        public object Pause(int ms) { return ms; }
        /// <summary>The connection breaks here, and the rest never arrives.</summary>
        public object Lost() { return "lost"; }

        /// <summary>A whole reply, after which the connection stays open for a while.</summary>
        public static string ClosingLate(string reply, int ms) { return reply + "\0" + ms + "\0"; }

        /// <summary>How long the conversation is, in tokens, as Claude counts it.</summary>
        public int Read = 300;

        public string Say(string text) { return Stream("end_turn", Text(text)); }

        /// <summary>One streamed reply, made of the blocks above.</summary>
        public string Stream(string stopReason, params object[] blocks)
        {
            var b = new StringBuilder();
            Event(b, "message_start", "message", Json.Obj("id", "msg_test_" + Interlocked.Increment(ref _id), "type", "message", "role", "assistant", "model", Model, "content", new object[0],
                "stop_reason", null, "stop_sequence", null, "usage", Json.Obj("input_tokens", 10, "cache_creation_input_tokens", 20, "cache_read_input_tokens", Read, "output_tokens", 1)));
            int index = 0;
            foreach (object o in blocks)
            {
                if (o is int) { b.Append('\0').Append((int)o).Append('\0'); continue; }
                if (o is string) return b.Append('\0').Append((string)o).Append('\0').ToString();
                var block = (IDictionary<string, object>)o;
                bool tool = (string)block["type"] == "tool_use";
                Event(b, "content_block_start", "index", index, "content_block", tool
                    ? Json.Obj("type", "tool_use", "id", block["id"], "name", block["name"], "input", Json.Obj())
                    : Json.Obj("type", "text", "text", ""));
                string text = tool ? Json.Write(block["input"]) : (string)block["text"];
                object then = Json.Get(block, "then");
                if (then != null)
                {
                    int cut = text.IndexOf('}') + 1;
                    Event(b, "content_block_delta", "index", index, "delta", Json.Obj("type", "input_json_delta", "partial_json", text.Substring(0, cut)));
                    b.Append('\0').Append(then).Append('\0');
                    if (then is string) return b.ToString();
                    text = text.Substring(cut);
                }
                Event(b, "content_block_delta", "index", index, "delta", tool ? Json.Obj("type", "input_json_delta", "partial_json", text) : Json.Obj("type", "text_delta", "text", text));
                Event(b, "content_block_stop", "index", index++);
            }
            var end = Json.Obj("stop_reason", stopReason, "stop_sequence", null);
            if (stopReason == "refusal") end["stop_details"] = Json.Obj("type", "refusal", "category", "cyber", "explanation", "A test refusal.");
            Event(b, "message_delta", "delta", end, "usage", Json.Obj("output_tokens", 40));
            Event(b, "message_stop");
            return b.ToString();
        }

        private static void Event(StringBuilder b, string type, params object[] fields)
        {
            var d = Json.Obj(fields);
            d["type"] = type;
            b.Append("event: ").Append(type).Append("\ndata: ").Append(Json.Write(d)).Append("\n\n");
        }

        public void Dispose() { _listener.Stop(); }
    }
}
