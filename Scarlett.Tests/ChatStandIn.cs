using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Tests
{
    /// <summary>
    /// A messages service on this machine, for the chat clients: answers requests and holds websocket conversations as each
    /// test says. Nothing here reaches a real service.
    /// </summary>
    internal sealed class ChatStandIn : IAsyncDisposable
    {
        private readonly HttpListener _listener;
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _accepting;

        /// <summary>Every request, "GET /path?query", in order.</summary>
        public ConcurrentQueue<string> Asked { get; } = new();

        /// <summary>What went wrong inside a test's own part, so it isn't lost.</summary>
        public ConcurrentQueue<Exception> Faults { get; } = new();

        public Func<HttpListenerRequest, string, (int Status, string Body)>? OnRequest;
        public Func<Peer, HttpListenerRequest, Task>? OnSocket;
        public string? Protocol;

        public int Port { get; }
        public string Http => $"http://localhost:{Port}";
        public string Ws => $"ws://localhost:{Port}";
        public CancellationToken Stopping => _stop.Token;

        public ChatStandIn()
        {
            var free = new TcpListener(IPAddress.Loopback, 0);
            free.Start();
            Port = ((IPEndPoint)free.LocalEndpoint).Port;
            free.Stop();
            _listener = new HttpListener();
            _listener.Prefixes.Add(Http + "/");
            _listener.Start();
            _accepting = AcceptAsync();
        }

        private async Task AcceptAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                HttpListenerContext context;
                try { context = await _listener.GetContextAsync(); }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
                _ = Task.Run(() => ServeAsync(context));
            }
        }

        private async Task ServeAsync(HttpListenerContext context)
        {
            try
            {
                Asked.Enqueue($"{context.Request.HttpMethod} {context.Request.RawUrl}");
                if (context.Request.IsWebSocketRequest && OnSocket != null)
                {
                    var socket = (await context.AcceptWebSocketAsync(Protocol)).WebSocket;
                    var peer = new Peer(socket, _stop.Token);
                    try { await OnSocket(peer, context.Request); }
                    finally { socket.Dispose(); }
                    return;
                }
                string body = await new StreamReader(context.Request.InputStream, Encoding.UTF8).ReadToEndAsync();
                var (status, answer) = OnRequest?.Invoke(context.Request, body) ?? (404, "");
                context.Response.StatusCode = status;
                await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(answer));
                context.Response.Close();
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or HttpListenerException or IOException or ObjectDisposedException) { } // the client left
            catch (Exception ex) { Faults.Enqueue(ex); }
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            _listener.Close();
            await _accepting.WaitAsync(TimeSpan.FromSeconds(5));
        }

        internal sealed class Peer(WebSocket socket, CancellationToken stopping)
        {
            public Task SendAsync(string text) => socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, stopping);

            /// <param name="pieces">Sent as this many parts of one message.</param>
            public async Task SendAsync(byte[] data, int pieces = 1)
            {
                int each = Math.Max(1, data.Length / pieces);
                for (int at = 0; at < data.Length; at += each)
                    await socket.SendAsync(new ArraySegment<byte>(data, at, Math.Min(each, data.Length - at)), WebSocketMessageType.Binary, at + each >= data.Length, stopping);
            }

            /// <summary>The next whole message; null once the client has closed.</summary>
            public async Task<byte[]?> ReadAsync()
            {
                var whole = new MemoryStream();
                var buffer = new byte[8192];
                while (true)
                {
                    var part = await socket.ReceiveAsync(buffer, stopping);
                    if (part.MessageType == WebSocketMessageType.Close) return null;
                    whole.Write(buffer, 0, part.Count);
                    if (part.EndOfMessage) return whole.ToArray();
                }
            }

            public async Task<string?> ReadTextAsync() => await ReadAsync() is { } data ? Encoding.UTF8.GetString(data) : null;

            /// <summary>Closes and waits for the client to: ended at once, what it hasn't read yet could be lost with the connection.</summary>
            public async Task CloseAsync()
            {
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, stopping);
                while (await ReadAsync() != null) { }
            }
        }
    }
}
