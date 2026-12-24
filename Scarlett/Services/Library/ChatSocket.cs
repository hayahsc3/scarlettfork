using System;
using System.Buffers;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// A websocket to a service's messages: whole messages in and out, one at a time. What goes over it is never logged, and
    /// neither is its address (it can carry a key). No WinRT here, so the tests can run it against a stand-in server.
    /// </summary>
    internal sealed class ChatSocket : IDisposable
    {
        /// <summary>No message of a chat is near this; more is a broken or hostile server.</summary>
        internal const int MaxMessage = 4 * 1024 * 1024;

        private readonly ClientWebSocket _socket = new();
        private readonly SemaphoreSlim _sending = new(1, 1);

        private ChatSocket() { }

        /// <summary>Connects, within <paramref name="within"/>. Throws when it can't, without the address in what it says.</summary>
        /// <param name="agent">What Scarlett calls itself; null for nothing.</param>
        public static async Task<ChatSocket> ConnectAsync(Uri address, string? protocol, TimeSpan within, CancellationToken ct, string? agent = null)
        {
            var socket = new ChatSocket();
            try
            {
                if (protocol != null) socket._socket.Options.AddSubProtocol(protocol);
                if (agent != null) socket._socket.Options.SetRequestHeader("User-Agent", agent);
                // Notices a connection that died without a word (Wi-Fi gone).
                socket._socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(60);
                socket._socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(30);
                socket._socket.Options.CollectHttpResponseDetails = true;
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(within);
                try { await socket._socket.ConnectAsync(address, limit.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException("no answer in time"); }
                catch (WebSocketException ex)
                {
                    int status = (int)socket._socket.HttpStatusCode;
                    // Refused in as many words: the caller must not come back by itself.
                    if (status is 401 or 403 or 429) throw new ChatSocketRefusedException(status);
                    throw new IOException($"not connected ({ex.WebSocketErrorCode}, HTTP {status})");
                }
                return socket;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        /// <summary>The next whole message; null once the other side has closed. Throws when the connection breaks.</summary>
        public async Task<(bool Text, byte[] Data)?> ReceiveAsync(CancellationToken ct)
        {
            byte[] buffer = ArrayPool<byte>.Shared.Rent(16 * 1024);
            try
            {
                using var whole = new MemoryStream();
                while (true)
                {
                    WebSocketReceiveResult part;
                    try { part = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false); }
                    catch (WebSocketException ex) { throw new IOException($"connection lost ({ex.WebSocketErrorCode})"); }
                    if (part.MessageType == WebSocketMessageType.Close) return null;
                    whole.Write(buffer, 0, part.Count);
                    if (whole.Length > MaxMessage) throw new InvalidDataException("a message too long to be one");
                    if (part.EndOfMessage) return (part.MessageType == WebSocketMessageType.Text, whole.ToArray());
                }
            }
            // It held a message.
            finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
        }

        /// <summary>The code the other side closed with, or null.</summary>
        public int? CloseCode => _socket.CloseStatus is { } code ? (int)code : null;

        public Task SendTextAsync(string text, CancellationToken ct) => SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, ct);

        public Task SendBinaryAsync(byte[] data, CancellationToken ct) => SendAsync(data, WebSocketMessageType.Binary, ct);

        private async Task SendAsync(byte[] data, WebSocketMessageType type, CancellationToken ct)
        {
            await _sending.WaitAsync(ct).ConfigureAwait(false);
            try { await _socket.SendAsync(new ArraySegment<byte>(data), type, endOfMessage: true, ct).ConfigureAwait(false); }
            catch (WebSocketException ex) { throw new IOException($"connection lost ({ex.WebSocketErrorCode})"); }
            finally { _sending.Release(); }
        }

        /// <summary>Says goodbye, briefly: a server that doesn't answer isn't waited for.</summary>
        public async Task CloseAsync()
        {
            try
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                if (_socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                    await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, limit.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException) { }
        }

        // The semaphore is left to the collector: a send may still be on its way out of it.
        public void Dispose() => _socket.Dispose();
    }

    /// <summary>The server refused the connection itself, with this HTTP status.</summary>
    internal sealed class ChatSocketRefusedException(int status) : Exception($"connection refused, HTTP {status}")
    {
        public int Status { get; } = status;
    }
}
