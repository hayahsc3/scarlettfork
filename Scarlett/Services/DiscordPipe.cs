using System;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services
{
    /// <summary>
    /// One connection to the Discord app on this device, over the local pipe it opens for other programs. Scarlett only
    /// says which application it is and what is being played (<see cref="DiscordPresenceRules"/>); it never signs in and
    /// asks Discord for nothing. Discord takes the activity off the profile when the connection closes. No Windows calls:
    /// linked into the tests, which stand in for Discord.
    /// </summary>
    internal sealed class DiscordPipe : IDisposable
    {
        /// <summary>Discord opens the first free one of these; more than one runs where Discord PTB or Canary does too.</summary>
        private const int Pipes = 10;
        private static readonly TimeSpan OpenTime = TimeSpan.FromMilliseconds(100), AnswerTime = TimeSpan.FromSeconds(5);

        private readonly Stream _pipe;
        private readonly SemaphoreSlim _writing = new(1, 1);
        private readonly CancellationTokenSource _closing = new();
        private readonly Action<string> _log;
        private readonly TimeSpan _patience;
        private volatile bool _open = true;

        private DiscordPipe(Stream pipe, Action<string> log, TimeSpan patience)
        {
            _patience = patience;
            _pipe = pipe;
            _log = log;
        }

        /// <summary>Discord is still at the other end.</summary>
        public bool Open => _open;

        /// <summary>
        /// Connects to the first Discord that answers as ready; null when none runs, or it refuses the application.
        /// </summary>
        /// <param name="nameOf">The name of the nth pipe; Discord's own unless a test stands in for it.</param>
        /// <param name="patience">How long a Discord that has stopped reading is waited for before it counts as gone.</param>
        public static async Task<DiscordPipe?> ConnectAsync(string applicationId, Action<string> log, CancellationToken stop, Func<int, string>? nameOf = null, TimeSpan? patience = null)
        {
            for (int i = 0; i < Pipes; i++)
            {
                var pipe = new NamedPipeClientStream(".", nameOf?.Invoke(i) ?? "discord-ipc-" + i, PipeDirection.InOut, PipeOptions.Asynchronous);
                DiscordPipe? discord = null;
                try
                {
                    await pipe.ConnectAsync(OpenTime, stop).ConfigureAwait(false);
                    discord = new DiscordPipe(pipe, log, patience ?? AnswerTime);
                    if (await discord.GreetAsync(applicationId, stop).ConfigureAwait(false))
                    {
                        _ = discord.ListenAsync();
                        return discord;
                    }
                }
                catch (TimeoutException) { } // no such pipe
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    log($"pipe {i}: {ex.Message}");
                }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested) { log($"pipe {i} didn't answer"); }
                catch
                {
                    discord?.Dispose();
                    pipe.Dispose();
                    throw;
                }
                discord?.Dispose();
                pipe.Dispose();
            }
            return null;
        }

        /// <summary>Tells Discord what is being played, or, with null, that nothing is. False when the connection has gone.</summary>
        public async Task<bool> SetAsync(DiscordPresenceRules.Playing? playing, int scarlettPid)
        {
            if (!_open) return false;
            try
            {
                await WriteAsync(DiscordPresenceRules.Opcode.Frame,
                    DiscordPresenceRules.Command(playing, scarlettPid, Guid.NewGuid().ToString()), _closing.Token).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (Ended(ex))
            {
                _open = false;
                return false;
            }
        }

        private async Task<bool> GreetAsync(string applicationId, CancellationToken stop)
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(stop);
            wait.CancelAfter(AnswerTime);
            await WriteAsync(DiscordPresenceRules.Opcode.Handshake, DiscordPresenceRules.Handshake(applicationId), wait.Token).ConfigureAwait(false);
            while (await ReadAsync(wait.Token).ConfigureAwait(false) is { } message)
            {
                switch (message.Opcode)
                {
                    case DiscordPresenceRules.Opcode.Frame when Event(message.Json) == "READY":
                        return true;
                    case DiscordPresenceRules.Opcode.Ping:
                        await WriteAsync(DiscordPresenceRules.Opcode.Pong, message.Json, wait.Token).ConfigureAwait(false);
                        break;
                    case DiscordPresenceRules.Opcode.Close:
                        _log("Discord refused the connection: " + Reason(message.Json));
                        return false;
                }
            }
            return false;
        }

        // Discord's pings are answered, its refusals logged, and its going noticed. Everything else it says is dropped:
        // what it tells a program that connects includes the account's name, which Scarlett has no use for.
        private async Task ListenAsync()
        {
            try
            {
                while (await ReadAsync(_closing.Token).ConfigureAwait(false) is { } message)
                {
                    if (message.Opcode == DiscordPresenceRules.Opcode.Close)
                    {
                        _log("Discord closed the connection: " + Reason(message.Json));
                        break;
                    }
                    if (message.Opcode == DiscordPresenceRules.Opcode.Ping)
                        await WriteAsync(DiscordPresenceRules.Opcode.Pong, message.Json, _closing.Token).ConfigureAwait(false);
                    else if (message.Opcode == DiscordPresenceRules.Opcode.Frame && Event(message.Json) == "ERROR")
                        _log("Discord didn't take the activity: " + Reason(message.Json));
                }
            }
            catch (Exception ex) when (Ended(ex)) { }
            _open = false;
        }

        private async Task WriteAsync(DiscordPresenceRules.Opcode opcode, byte[] json, CancellationToken stop)
        {
            // A write lasts until Discord has taken it, which a Discord that hangs never does.
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(stop);
            wait.CancelAfter(_patience);
            await _writing.WaitAsync(wait.Token).ConfigureAwait(false);
            try { await _pipe.WriteAsync(DiscordPresenceRules.Message(opcode, json), wait.Token).ConfigureAwait(false); }
            finally { _writing.Release(); }
        }

        /// <summary>The next message; null once the pipe has ended or says something Scarlett can't follow.</summary>
        private async Task<(DiscordPresenceRules.Opcode Opcode, byte[] Json)?> ReadAsync(CancellationToken stop)
        {
            var header = new byte[DiscordPresenceRules.HeaderSize];
            if (await _pipe.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, stop).ConfigureAwait(false) < header.Length) return null;
            if (DiscordPresenceRules.Header(header) is not { } next) return null;
            var json = new byte[next.Length];
            await _pipe.ReadExactlyAsync(json, stop).ConfigureAwait(false);
            return (next.Opcode, json);
        }

        private static string? Event(byte[] json) => Read(json, root => Text(root, "evt"));

        /// <summary>The code and message of a refusal, which name no account.</summary>
        private static string Reason(byte[] json) => Read(json, root =>
        {
            var from = root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object ? data : root;
            return $"{(from.TryGetProperty("code", out var code) ? code.ToString() : "no code")} {Text(from, "message")}".TrimEnd();
        }) ?? "no reason given";

        private static string? Read(byte[] json, Func<JsonElement, string?> value)
        {
            try
            {
                using var document = JsonDocument.Parse(json);
                return document.RootElement.ValueKind == JsonValueKind.Object ? value(document.RootElement) : null;
            }
            catch (JsonException) { return null; }
        }

        private static string? Text(JsonElement of, string name) =>
            of.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        private static bool Ended(Exception ex) => ex is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException;

        public void Dispose()
        {
            _open = false;
            _closing.Cancel();
            _pipe.Dispose();
        }
    }
}
