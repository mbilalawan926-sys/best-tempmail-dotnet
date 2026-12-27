using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace BestTempmail.Tests
{
    /// <summary>A tiny HTTP server for tests, built on HttpListener. Records every request.</summary>
    internal sealed class MockServer : IDisposable
    {
        internal sealed class Req
        {
            public string Method = "";
            public string Path = "";
            public Dictionary<string, string> Query = new Dictionary<string, string>();
            public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public string Body = "";
        }

        internal sealed class Reply
        {
            public int Status;
            public Dictionary<string, string> Headers = new Dictionary<string, string>();
            public byte[] Body = Array.Empty<byte>();

            public Reply(int status, string body)
            {
                Status = status;
                Body = Encoding.UTF8.GetBytes(body);
            }

            public Reply With(string k, string v)
            {
                Headers[k] = v;
                return this;
            }
        }

        public static Reply Json(int status, string body) => new Reply(status, body).With("Content-Type", "application/json");

        private readonly HttpListener _listener = new HttpListener();
        private readonly Func<Req, Reply> _handler;
        private readonly List<Req> _requests = new List<Req>();
        public string Url { get; }

        public MockServer(Func<Req, Reply> handler)
        {
            _handler = handler;
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            // localhost, not 127.0.0.1: on Windows only localhost works without an admin URL reservation.
            _listener.Prefixes.Add($"http://localhost:{port}/");
            _listener.Start();
            Url = $"http://localhost:{port}/v1";
            _ = Task.Run(Loop);
        }

        public List<Req> Requests { get { lock (_requests) return _requests.ToList(); } }

        public int Waited => Requests.Count(r => r.Path.EndsWith("/wait", StringComparison.Ordinal));

        private async Task Loop()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await _listener.GetContextAsync().ConfigureAwait(false); }
                catch { return; }
                _ = Task.Run(() => Handle(ctx));
            }
        }

        private void Handle(HttpListenerContext ctx)
        {
            try
            {
                var raw = ctx.Request.RawUrl ?? "/";
                var qi = raw.IndexOf('?');
                var req = new Req
                {
                    Method = ctx.Request.HttpMethod,
                    Path = qi >= 0 ? raw.Substring(0, qi) : raw,
                };
                if (qi >= 0)
                {
                    foreach (var p in raw.Substring(qi + 1).Split('&', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var kv = p.Split('=', 2);
                        req.Query[Uri.UnescapeDataString(kv[0])] = kv.Length > 1 ? Uri.UnescapeDataString(kv[1]) : "";
                    }
                }
                foreach (string k in ctx.Request.Headers.AllKeys!) req.Headers[k] = ctx.Request.Headers[k]!;
                using (var sr = new StreamReader(ctx.Request.InputStream, Encoding.UTF8)) req.Body = sr.ReadToEnd();
                lock (_requests) _requests.Add(req);
                var reply = _handler(req);
                ctx.Response.StatusCode = reply.Status;
                foreach (var h in reply.Headers)
                {
                    if (h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) ctx.Response.ContentType = h.Value;
                    else ctx.Response.Headers[h.Key] = h.Value;
                }
                ctx.Response.ContentLength64 = reply.Body.Length;
                ctx.Response.OutputStream.Write(reply.Body, 0, reply.Body.Length);
                ctx.Response.Close();
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("mock server: " + e.Message);
                try { ctx.Response.Abort(); } catch { }
            }
        }

        public void Dispose()
        {
            try { _listener.Stop(); _listener.Close(); } catch { }
        }
    }
}
