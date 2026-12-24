using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Scarlett.Services
{
    /// <summary>
    /// "Playing …" on the player's Discord profile (docs/discord-integration.md, Rich Presence design): which games Discord
    /// already names by itself, what Scarlett says about the others, and how it is written to the Discord app's local
    /// pipe. Used by DiscordPresence. No Windows calls: linked into the tests.
    /// </summary>
    internal static class DiscordPresenceRules
    {
        /// <summary>The art asset uploaded with Scarlett's Discord application.</summary>
        public const string Art = "scarlett";

        /// <summary>Discord takes texts of 2 to 128 characters.</summary>
        public const int MinText = 2, MaxText = 128;

        /// <summary>What Scarlett tells Discord about the game being played.</summary>
        /// <param name="Name">The game's name, as Scarlett shows it.</param>
        /// <param name="From">Where it comes from ("Steam", "SNES · RetroArch"), already in the player's language.</param>
        /// <param name="Pid">The game's process: Discord drops the activity when it ends.</param>
        /// <param name="StartedUnix">When it started, in Unix seconds; 0 when that isn't known.</param>
        public sealed record Playing(string Name, string From, int Pid, long StartedUnix);

        /// <summary>
        /// Whether Scarlett reports the running game. Not while the setting is off, while the game is suspended, or when
        /// Discord names the game itself. An emulated game is always reported: what Discord sees there is the emulator.
        /// </summary>
        public static bool Reports(bool settingOn, bool suspended, bool emulated, bool detected) =>
            settingOn && !suspended && (emulated || !detected);

        /// <summary>
        /// The SET_ACTIVITY command for a game, or, with null, the one that clears it. <paramref name="scarlettPid"/>
        /// goes with a clear, which still has to name a process.
        /// </summary>
        public static byte[] Command(Playing? playing, int scarlettPid, string nonce)
        {
            using var buffer = new MemoryStream();
            using (var json = new Utf8JsonWriter(buffer))
            {
                json.WriteStartObject();
                json.WriteString("cmd", "SET_ACTIVITY");
                json.WriteStartObject("args");
                json.WriteNumber("pid", playing?.Pid ?? scarlettPid);
                if (playing == null) json.WriteNull("activity");
                else
                {
                    json.WriteStartObject("activity");
                    json.WriteNumber("type", 0); // Playing
                    // The member list shows the details line, "Playing <game>", rather than the application's name.
                    if (Text(playing.Name) is { } name)
                    {
                        json.WriteNumber("status_display_type", 2);
                        json.WriteString("details", name);
                    }
                    if (Text(playing.From) is { } from) json.WriteString("state", from);
                    if (playing.StartedUnix > 0)
                    {
                        json.WriteStartObject("timestamps");
                        json.WriteNumber("start", playing.StartedUnix);
                        json.WriteEndObject();
                    }
                    json.WriteStartObject("assets");
                    json.WriteString("large_image", Art);
                    json.WriteString("large_text", "Scarlett");
                    json.WriteEndObject();
                    json.WriteEndObject();
                }
                json.WriteEndObject();
                json.WriteString("nonce", nonce);
                json.WriteEndObject();
            }
            return buffer.ToArray();
        }

        /// <summary>The first message on the pipe: which application is speaking.</summary>
        public static byte[] Handshake(string applicationId)
        {
            using var buffer = new MemoryStream();
            using (var json = new Utf8JsonWriter(buffer))
            {
                json.WriteStartObject();
                json.WriteNumber("v", 1);
                json.WriteString("client_id", applicationId);
                json.WriteEndObject();
            }
            return buffer.ToArray();
        }

        /// <summary>
        /// A text as Discord takes it: trimmed, cut to <see cref="MaxText"/> without splitting a character, and padded
        /// when it is a single one (a game called "N"). Null for nothing.
        /// </summary>
        public static string? Text(string? text)
        {
            text = text?.Trim();
            if (string.IsNullOrEmpty(text)) return null;
            if (text.Length < MinText) return text + "\u200B"; // a zero-width space (not yet tried with Discord)
            if (text.Length <= MaxText) return text;
            var cut = new StringBuilder(MaxText);
            var characters = StringInfo.GetTextElementEnumerator(text);
            while (characters.MoveNext())
            {
                var next = characters.GetTextElement();
                if (cut.Length + next.Length > MaxText - 1) break;
                cut.Append(next);
            }
            return cut.ToString().TrimEnd() + "…";
        }

        // ---- Messages on the pipe ----

        /// <summary>The kinds of message on the pipe.</summary>
        public enum Opcode { Handshake = 0, Frame = 1, Close = 2, Ping = 3, Pong = 4 }

        /// <summary>A message's opcode and length come before it, four bytes each.</summary>
        public const int HeaderSize = 8;

        /// <summary>The longest message read from the pipe. Discord's answers to these commands are far shorter.</summary>
        public const int MaxMessage = 1 << 20;

        /// <summary>A message with its header, ready to write.</summary>
        public static byte[] Message(Opcode opcode, ReadOnlySpan<byte> json)
        {
            var message = new byte[HeaderSize + json.Length];
            BinaryPrimitives.WriteInt32LittleEndian(message, (int)opcode);
            BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(4), json.Length);
            json.CopyTo(message.AsSpan(HeaderSize));
            return message;
        }

        /// <summary>The opcode and length a header names; null when it isn't one Scarlett can follow, and the pipe is closed.</summary>
        public static (Opcode Opcode, int Length)? Header(ReadOnlySpan<byte> header)
        {
            if (header.Length < HeaderSize) return null;
            int opcode = BinaryPrimitives.ReadInt32LittleEndian(header);
            int length = BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
            if (opcode is < 0 or > (int)Opcode.Pong || length is < 0 or > MaxMessage) return null;
            return ((Opcode)opcode, length);
        }
    }

    /// <summary>
    /// The programs Discord recognises as games, from its list of detectable games. Discord doesn't document the list, so
    /// one that doesn't look as expected is refused as a whole and the caller keeps the last good one.
    /// </summary>
    internal sealed class DiscordDetectableGames
    {
        /// <summary>Fewer programs than this isn't Discord's list (11,197 on 2026-12-23) but something else in its place.</summary>
        public const int FewestPrograms = 1000;

        // By file name: the endings a path may have ("x64/cyberpunk2077.exe"), each with the game's name.
        private readonly Dictionary<string, List<(string Ending, string Game)>> _byFile = new(StringComparer.Ordinal);

        public int Count { get; private set; }

        /// <summary>
        /// Reads Discord's list; null when it isn't one. Left out: programs of other systems, launchers, and the few
        /// that only count with certain launch arguments (Source games sharing hl2.exe), which Scarlett doesn't know.
        /// </summary>
        public static DiscordDetectableGames? Parse(Stream json, int fewest = FewestPrograms)
        {
            var games = new DiscordDetectableGames();
            try
            {
                using var document = JsonDocument.Parse(json);
                if (document.RootElement.ValueKind != JsonValueKind.Array) return null;
                foreach (var entry in document.RootElement.EnumerateArray())
                {
                    if (entry.ValueKind != JsonValueKind.Object) return null;
                    if (Value(entry, "name") is not { Length: > 0 } game) continue;
                    if (!entry.TryGetProperty("executables", out var programs) || programs.ValueKind != JsonValueKind.Array) continue;
                    foreach (var program in programs.EnumerateArray())
                    {
                        if (program.ValueKind != JsonValueKind.Object || Value(program, "os") != "win32") continue;
                        if (program.TryGetProperty("is_launcher", out var launcher) && launcher.ValueKind == JsonValueKind.True) continue;
                        if (Value(program, "arguments") is { Length: > 0 }) continue;
                        if (Value(program, "name") is { } name) games.Add(name, game);
                    }
                }
            }
            catch (JsonException) { return null; }
            return games.Count >= fewest ? games : null;
        }

        /// <summary>Scarlett's own copy: a line per program, its path ending and its game's name.</summary>
        public void Save(TextWriter to)
        {
            foreach (var endings in _byFile.Values)
                foreach (var (ending, game) in endings)
                    to.Write($"{ending}\t{game}\n");
        }

        /// <summary>Reads <see cref="Save"/>'s copy; null when it is damaged or cut short.</summary>
        public static DiscordDetectableGames? Load(TextReader from, int fewest = FewestPrograms)
        {
            var games = new DiscordDetectableGames();
            while (from.ReadLine() is { } line)
            {
                int tab = line.IndexOf('\t');
                if (tab <= 0 || tab == line.Length - 1) return null;
                games.Add(line[..tab], line[(tab + 1)..]);
            }
            return games.Count >= fewest ? games : null;
        }

        /// <summary>
        /// The game Discord takes a running program for, or null when it doesn't know it: the program's path is one of the
        /// list's names or ends with one, at a folder's edge.
        /// </summary>
        public string? Detected(string? programPath)
        {
            if (string.IsNullOrEmpty(programPath)) return null;
            var path = programPath.Replace('\\', '/').ToLowerInvariant();
            if (!_byFile.TryGetValue(path[(path.LastIndexOf('/') + 1)..], out var endings)) return null;
            foreach (var (ending, game) in endings)
                if (path.EndsWith(ending, StringComparison.Ordinal)
                    && (path.Length == ending.Length || path[path.Length - ending.Length - 1] == '/'))
                    return game;
            return null;
        }

        private void Add(string program, string game)
        {
            // ">javaw.exe" stands for the file name alone, which is what a name without a folder means here anyway.
            var ending = program.Trim().TrimStart('>').Replace('\\', '/').TrimStart('/').ToLowerInvariant();
            var file = ending[(ending.LastIndexOf('/') + 1)..];
            if (file.Length == 0) return;
            if (!_byFile.TryGetValue(file, out var endings)) _byFile[file] = endings = new(1);
            endings.Add((Line(ending), Line(game)));
            Count++;
        }

        // Kept to one line and one tab, whatever the list holds.
        private static string Line(string text) => text.ReplaceLineEndings(" ").Replace('\t', ' ');

        private static string? Value(JsonElement of, string name) =>
            of.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }
}
