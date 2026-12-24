using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class DiscordPresenceRulesTests
    {
        // Entries as Discord's list writes them (read 2026-12-23), one of each kind.
        private const string List = """
            [
              {"id":"1","name":"Cyberpunk 2077","aliases":[],"executables":[
                {"is_launcher":false,"name":"x64/cyberpunk2077.exe","os":"win32"},
                {"is_launcher":true,"name":"redprelauncher.exe","os":"win32"},
                {"is_launcher":false,"name":"cyberpunk2077.app","os":"darwin"}]},
              {"id":"2","name":"Hollow Knight","executables":[{"is_launcher":false,"name":"hollow_knight.exe","os":"win32"}]},
              {"id":"3","name":"Minecraft","executables":[{"is_launcher":false,"name":">javaw.exe","os":"win32"}]},
              {"id":"4","name":"Team Fortress 2","executables":[{"arguments":"-game tf","is_launcher":false,"name":">hl2.exe","os":"win32"}]},
              {"id":"5","name":"Only on phones"},
              {"id":"6","name":"No programs","executables":null}
            ]
            """;

        private static DiscordDetectableGames? Parse(string json, int fewest = 1) =>
            DiscordDetectableGames.Parse(new MemoryStream(Encoding.UTF8.GetBytes(json)), fewest);

        [Theory]
        [InlineData(@"D:\Games\Hollow Knight\hollow_knight.exe", "Hollow Knight")]
        [InlineData(@"D:\Games\HOLLOW KNIGHT\Hollow_Knight.EXE", "Hollow Knight")]
        [InlineData("hollow_knight.exe", "Hollow Knight")]
        [InlineData(@"C:\GOG\Cyberpunk 2077\bin\x64\Cyberpunk2077.exe", "Cyberpunk 2077")]
        [InlineData(@"C:\Java\bin\javaw.exe", "Minecraft")]
        [InlineData(@"C:\Games\not_hollow_knight.exe", null)] // the name must start at a folder's edge
        [InlineData(@"C:\Games\Cyberpunk2077.exe", null)] // the folder is part of the name
        [InlineData(@"C:\Games\notx64\cyberpunk2077.exe", null)]
        [InlineData(@"C:\Cyberpunk 2077\REDprelauncher.exe", null)] // a launcher isn't the game
        [InlineData(@"C:\Steam\hl2.exe", null)] // only with launch arguments Scarlett doesn't know
        [InlineData("", null)]
        [InlineData(null, null)]
        public void AGameIsDetectedByItsProgramAsDiscordListsIt(string? path, string? game) =>
            Assert.Equal(game, Parse(List)!.Detected(path));

        [Fact]
        public void TheSavedCopyFindsTheSameGames()
        {
            var saved = new StringWriter();
            Parse(List)!.Save(saved);
            var loaded = DiscordDetectableGames.Load(new StringReader(saved.ToString()), fewest: 1)!;
            Assert.Equal(3, loaded.Count);
            Assert.Equal("Cyberpunk 2077", loaded.Detected(@"C:\bin\x64\cyberpunk2077.exe"));
            Assert.Equal("Minecraft", loaded.Detected("javaw.exe"));
            // Cut short or damaged: refused, not half used.
            Assert.Null(DiscordDetectableGames.Load(new StringReader("hollow_knight.exe\tHollow Knight\nx64/cyber"), fewest: 1));
        }

        [Theory]
        [InlineData("")]
        [InlineData("<html>blocked</html>")]
        [InlineData("""{"message":"401: Unauthorized","code":0}""")]
        [InlineData("""["a","b"]""")]
        [InlineData("[]")]
        [InlineData("""[{"id":"1","name":"A","executables":[{"name":"a.exe","os":"win32"}]""")]
        public void SomethingElseInTheListsPlaceIsRefused(string json) => Assert.Null(Parse(json));

        [Fact]
        public void AListFarTooShortIsRefused() =>
            Assert.Null(Parse(List, DiscordDetectableGames.FewestPrograms));

        [Theory]
        [InlineData(true, false, false, false, true)]
        [InlineData(true, false, false, true, false)] // Discord names it itself
        [InlineData(true, false, true, true, true)] // what Discord names is the emulator
        [InlineData(true, true, false, false, false)] // frozen by Quick Resume
        [InlineData(true, true, true, false, false)]
        [InlineData(false, false, true, false, false)]
        [InlineData(false, false, false, false, false)]
        public void OnlyARunningGameDiscordCantNameIsReported(bool on, bool suspended, bool emulated, bool detected, bool reported) =>
            Assert.Equal(reported, DiscordPresenceRules.Reports(on, suspended, emulated, detected));

        [Fact]
        public void TheCommandNamesTheGameItsSourceAndItsProcess()
        {
            var command = DiscordPresenceRules.Command(new("Super \"Metroid\"", "SNES · RetroArch", 4321, 1766500000), 99, "n1");
            using var json = JsonDocument.Parse(command);
            var root = json.RootElement;
            Assert.Equal("SET_ACTIVITY", root.GetProperty("cmd").GetString());
            Assert.Equal("n1", root.GetProperty("nonce").GetString());
            Assert.Equal(4321, root.GetProperty("args").GetProperty("pid").GetInt32());
            var activity = root.GetProperty("args").GetProperty("activity");
            Assert.Equal(0, activity.GetProperty("type").GetInt32());
            Assert.Equal(2, activity.GetProperty("status_display_type").GetInt32());
            Assert.Equal("Super \"Metroid\"", activity.GetProperty("details").GetString());
            Assert.Equal("SNES · RetroArch", activity.GetProperty("state").GetString());
            Assert.Equal(1766500000, activity.GetProperty("timestamps").GetProperty("start").GetInt64());
            Assert.Equal("scarlett", activity.GetProperty("assets").GetProperty("large_image").GetString());
        }

        [Fact]
        public void WhatIsntKnownIsLeftOut()
        {
            using var json = JsonDocument.Parse(DiscordPresenceRules.Command(new("Celeste", "", 1, 0), 99, "n"));
            var activity = json.RootElement.GetProperty("args").GetProperty("activity");
            Assert.False(activity.TryGetProperty("state", out _));
            Assert.False(activity.TryGetProperty("timestamps", out _));
        }

        [Fact]
        public void ClearingSendsNoActivity()
        {
            using var json = JsonDocument.Parse(DiscordPresenceRules.Command(null, 99, "n"));
            var args = json.RootElement.GetProperty("args");
            Assert.Equal(99, args.GetProperty("pid").GetInt32());
            Assert.Equal(JsonValueKind.Null, args.GetProperty("activity").ValueKind);
        }

        [Fact]
        public void TextsKeepToDiscordsLengths()
        {
            Assert.Null(DiscordPresenceRules.Text("  "));
            Assert.Null(DiscordPresenceRules.Text(null));
            Assert.Equal("Celeste", DiscordPresenceRules.Text(" Celeste "));
            Assert.Equal(2, DiscordPresenceRules.Text("N")!.Length);
            Assert.Equal(new string('a', 128), DiscordPresenceRules.Text(new string('a', 128)));
            var cut = DiscordPresenceRules.Text(new string('a', 200))!;
            Assert.Equal(128, cut.Length);
            Assert.EndsWith("…", cut);
            // An emoji at the cut is dropped whole, not halved.
            var emoji = DiscordPresenceRules.Text(new string('a', 126) + "🎮🎮")!;
            Assert.Equal(new string('a', 126) + "…", emoji);
        }

        [Fact]
        public void MessagesCarryTheirKindAndLength()
        {
            var handshake = DiscordPresenceRules.Handshake("123456789012345678");
            Assert.Equal("""{"v":1,"client_id":"123456789012345678"}""", Encoding.UTF8.GetString(handshake));
            var message = DiscordPresenceRules.Message(DiscordPresenceRules.Opcode.Handshake, handshake);
            Assert.Equal(new byte[] { 0, 0, 0, 0, (byte)handshake.Length, 0, 0, 0 }, message.Take(8).ToArray());
            Assert.Equal(handshake, message.Skip(DiscordPresenceRules.HeaderSize).ToArray());
            Assert.Equal((DiscordPresenceRules.Opcode.Handshake, handshake.Length), DiscordPresenceRules.Header(message));
        }

        [Fact]
        public void AHeaderThatMakesNoSenseIsRefused()
        {
            Assert.Null(DiscordPresenceRules.Header(new byte[] { 1, 0, 0, 0 }));
            Assert.Null(DiscordPresenceRules.Header(new byte[] { 9, 0, 0, 0, 1, 0, 0, 0 }));
            Assert.Null(DiscordPresenceRules.Header(new byte[] { 1, 0, 0, 0, 255, 255, 255, 255 }));
            Assert.Null(DiscordPresenceRules.Header(new byte[] { 1, 0, 0, 0, 0, 0, 0, 127 }));
        }
    }
}
