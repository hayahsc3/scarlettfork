using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>The connection to the Discord app, against a pipe of the test's own that answers as Discord does.</summary>
    public sealed class DiscordPipeTests
    {
        private static readonly DiscordPresenceRules.Playing Game = new("Chrono Trigger", "Super Nintendo", 4321, 1_766_500_000);
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

        private readonly string _name = "scarlett-test-" + Guid.NewGuid().ToString("N");
        private readonly List<string> _log = new();
        private readonly CancellationTokenSource _stop = new(Patience);

        // Discord's pipe holds what it hasn't read yet; one without room (0) keeps a writer waiting until it reads.
        private NamedPipeServerStream Listen(int place = 0, int room = 65536) =>
            new(_name + place, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, room, room);

        private Task<DiscordPipe?> Connect(TimeSpan? patience = null) =>
            DiscordPipe.ConnectAsync("123", text => { lock (_log) _log.Add(text); }, _stop.Token, i => _name + i, patience);

        private async Task<(DiscordPresenceRules.Opcode Opcode, JsonElement Json)> Read(NamedPipeServerStream from)
        {
            var header = new byte[DiscordPresenceRules.HeaderSize];
            await from.ReadExactlyAsync(header, _stop.Token);
            var (opcode, length) = DiscordPresenceRules.Header(header)!.Value;
            var json = new byte[length];
            await from.ReadExactlyAsync(json, _stop.Token);
            return (opcode, JsonDocument.Parse(json).RootElement.Clone());
        }

        private Task Say(NamedPipeServerStream to, DiscordPresenceRules.Opcode opcode, string json) =>
            to.WriteAsync(DiscordPresenceRules.Message(opcode, Encoding.UTF8.GetBytes(json)), _stop.Token).AsTask();

        private async Task<DiscordPipe> Ready(NamedPipeServerStream discord, TimeSpan? patience = null)
        {
            var connecting = Connect(patience);
            await discord.WaitForConnectionAsync(_stop.Token);
            var (opcode, hello) = await Read(discord);
            Assert.Equal(DiscordPresenceRules.Opcode.Handshake, opcode);
            Assert.Equal("123", hello.GetProperty("client_id").GetString());
            await Say(discord, DiscordPresenceRules.Opcode.Frame, """{"cmd":"DISPATCH","evt":"READY","data":{"v":1}}""");
            return Assert.IsType<DiscordPipe>(await connecting);
        }

        private async Task Until(Func<bool> true_)
        {
            while (!true_()) await Task.Delay(10, _stop.Token);
        }

        [Fact(Timeout = 30_000)]
        public async Task SaysWhatIsPlayedAndTakesItBack()
        {
            using var discord = Listen();
            using var pipe = await Ready(discord);

            Assert.True(await pipe.SetAsync(Game, 99));
            var (opcode, command) = await Read(discord);
            Assert.Equal(DiscordPresenceRules.Opcode.Frame, opcode);
            Assert.Equal("SET_ACTIVITY", command.GetProperty("cmd").GetString());
            Assert.Equal("Chrono Trigger", command.GetProperty("args").GetProperty("activity").GetProperty("details").GetString());

            Assert.True(await pipe.SetAsync(null, 99));
            (_, command) = await Read(discord);
            Assert.Equal(JsonValueKind.Null, command.GetProperty("args").GetProperty("activity").ValueKind);
        }

        [Fact(Timeout = 30_000)]
        public async Task FindsDiscordOnALaterPipe()
        {
            using var discord = Listen(3);
            using var pipe = await Ready(discord);
            Assert.True(pipe.Open);
        }

        [Fact(Timeout = 30_000)]
        public async Task NoDiscordIsNoConnection() => Assert.Null(await Connect());

        [Fact(Timeout = 30_000)]
        public async Task ARefusedApplicationIsNoConnection()
        {
            using var discord = Listen();
            var connecting = Connect();
            await discord.WaitForConnectionAsync(_stop.Token);
            await Read(discord);
            await Say(discord, DiscordPresenceRules.Opcode.Close, """{"code":4000,"message":"Invalid Client ID"}""");
            Assert.Null(await connecting);
            Assert.Contains(_log, line => line.Contains("4000 Invalid Client ID"));
        }

        [Fact(Timeout = 30_000)]
        public async Task AnswersPings()
        {
            using var discord = Listen();
            using var pipe = await Ready(discord);
            await Say(discord, DiscordPresenceRules.Opcode.Ping, """{"n":7}""");
            var (opcode, json) = await Read(discord);
            Assert.Equal(DiscordPresenceRules.Opcode.Pong, opcode);
            Assert.Equal(7, json.GetProperty("n").GetInt32());
        }

        [Fact(Timeout = 30_000)]
        public async Task LogsARefusedActivityAndStaysConnected()
        {
            using var discord = Listen();
            using var pipe = await Ready(discord);
            await Say(discord, DiscordPresenceRules.Opcode.Frame, """{"cmd":"SET_ACTIVITY","evt":"ERROR","data":{"code":4000,"message":"child \"activity\" fails"}}""");
            await Until(() => { lock (_log) return _log.Count > 0; });
            Assert.True(pipe.Open);
        }

        [Fact(Timeout = 30_000)]
        public async Task NoticesDiscordClosing()
        {
            var discord = Listen();
            using var pipe = await Ready(discord);
            discord.Dispose();
            await Until(() => !pipe.Open);
            Assert.False(await pipe.SetAsync(Game, 99));
        }

        [Fact(Timeout = 30_000)]
        public async Task ADiscordThatStopsReadingCountsAsGone()
        {
            using var discord = Listen(room: 0);
            using var pipe = await Ready(discord, TimeSpan.FromSeconds(1));
            Assert.False(await pipe.SetAsync(Game, 99));
            Assert.False(pipe.Open);
        }

        [Fact(Timeout = 30_000)]
        public async Task WhatItCannotFollowEndsTheConnection()
        {
            using var discord = Listen();
            using var pipe = await Ready(discord);
            await discord.WriteAsync(new byte[] { 200, 0, 0, 0, 255, 255, 255, 127 }, _stop.Token);
            await Until(() => !pipe.Open);
        }
    }
}
