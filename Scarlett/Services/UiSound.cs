using Microsoft.UI.Xaml;
using System;
using System.Collections.Generic;
using System.IO;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Streams;

namespace Scarlett.Services
{
    /// <summary>
    /// Navigation sounds for Scarlett's own controller-driven UI. Silent when the user turns sounds off
    /// (ElementSoundPlayer.State is Off), and plays each kind of sound at most once per 50 ms so fast
    /// scrolling doesn't stack them. With a sound gain set (<see cref="GainDb"/>) the sounds are Windows' own files
    /// with that gain on top (<see cref="UiSoundGain"/>), played through MediaPlayer instead of ElementSoundPlayer.
    /// </summary>
    public static class UiSound
    {
        private const long MinGapMs = 50;
        private static readonly Dictionary<ElementSoundKind, long> LastPlayed = new();
        private static readonly Dictionary<string, MediaPlayer> Players = new();
        private static readonly Random Pick = new();
        private static int _gainDb;

        /// <summary>The gain in dB (0 is the sounds as they are). Changing it drops the players made for the old gain.</summary>
        public static int GainDb
        {
            get => _gainDb;
            set
            {
                value = Math.Clamp(value, 0, UiSoundGain.MaxDb);
                if (value == _gainDb) return;
                _gainDb = value;
                foreach (var player in Players.Values) { try { player.Dispose(); } catch { } }
                Players.Clear();
            }
        }

        public static void Play(ElementSoundKind kind)
        {
            long now = Environment.TickCount64;
            if (LastPlayed.TryGetValue(kind, out long last) && now - last < MinGapMs) return;
            LastPlayed[kind] = now;
            if (_gainDb > 0 && ElementSoundPlayer.State != ElementSoundPlayerState.Off && TryPlayGained(kind)) return;
            try { ElementSoundPlayer.Play(kind); } catch { }
        }

        /// <summary>Plays Windows' file for <paramref name="kind"/> with the gain; false when it can't, so the stock path plays it.</summary>
        private static bool TryPlayGained(ElementSoundKind kind)
        {
            try
            {
                var files = UiSoundGain.Files(kind.ToString());
                if (files.Length == 0) return false;
                string file = files[files.Length == 1 ? 0 : Pick.Next(files.Length)];
                if (!Players.TryGetValue(file, out var player))
                {
                    var samples = UiSoundGain.ReadRaw(Path.Combine(UiSoundGain.MediaFolder, file));
                    if (samples == null) return false;
                    var stream = new InMemoryRandomAccessStream();
                    using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
                    {
                        writer.WriteBytes(UiSoundGain.Wav(samples, _gainDb));
                        writer.StoreAsync().AsTask().GetAwaiter().GetResult();
                        writer.DetachStream();
                    }
                    stream.Seek(0);
                    player = new MediaPlayer { Volume = 1.0, AudioCategory = MediaPlayerAudioCategory.GameEffects };
                    player.Source = MediaSource.CreateFromStream(stream, "audio/wav");
                    Players[file] = player;
                }
                player.PlaybackSession.Position = TimeSpan.Zero;
                player.Play();
                return true;
            }
            catch { return false; }
        }
    }
}
