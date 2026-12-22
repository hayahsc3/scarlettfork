using Microsoft.UI.Xaml;
using System;
using System.Collections.Generic;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Streams;

namespace Scarlett.Services
{
    /// <summary>
    /// Navigation sounds for Scarlett's own controller-driven UI. Silent when the user turns sounds off
    /// (ElementSoundPlayer.State is Off), and plays each kind of sound at most once per 50 ms so fast
    /// scrolling doesn't stack them. With Sound boost on (<see cref="Boost"/> 1..3) the sounds are the louder ones
    /// <see cref="UiSoundSynth"/> makes, played through MediaPlayer instead of ElementSoundPlayer.
    /// </summary>
    public static class UiSound
    {
        private const long MinGapMs = 50;
        private static readonly Dictionary<ElementSoundKind, long> LastPlayed = new();
        private static readonly Dictionary<ElementSoundKind, MediaPlayer> Boosted = new();
        private static int _boost;

        /// <summary>0: the stock sounds; 1..3: louder synthesized ones. Changing it drops the players made for the old level.</summary>
        public static int Boost
        {
            get => _boost;
            set
            {
                value = Math.Clamp(value, 0, UiSoundSynth.MaxLevel);
                if (value == _boost) return;
                _boost = value;
                foreach (var player in Boosted.Values) { try { player.Dispose(); } catch { } }
                Boosted.Clear();
            }
        }

        public static void Play(ElementSoundKind kind)
        {
            long now = Environment.TickCount64;
            if (LastPlayed.TryGetValue(kind, out long last) && now - last < MinGapMs) return;
            LastPlayed[kind] = now;
            if (_boost > 0 && ElementSoundPlayer.State != ElementSoundPlayerState.Off && TryPlayBoosted(kind)) return;
            try { ElementSoundPlayer.Play(kind); } catch { }
        }

        /// <summary>Plays the boosted sound for <paramref name="kind"/>; false when it can't, so the stock one plays.</summary>
        private static bool TryPlayBoosted(ElementSoundKind kind)
        {
            try
            {
                if (!Boosted.TryGetValue(kind, out var player))
                {
                    var stream = new InMemoryRandomAccessStream();
                    var bytes = UiSoundSynth.Wav(UiSoundSynth.VoiceOf(kind.ToString()), _boost);
                    using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
                    {
                        writer.WriteBytes(bytes);
                        writer.StoreAsync().AsTask().GetAwaiter().GetResult();
                        writer.DetachStream();
                    }
                    stream.Seek(0);
                    player = new MediaPlayer { Volume = 1.0, AudioCategory = MediaPlayerAudioCategory.GameEffects };
                    player.Source = MediaSource.CreateFromStream(stream, "audio/wav");
                    Boosted[kind] = player;
                }
                player.PlaybackSession.Position = TimeSpan.Zero;
                player.Play();
                return true;
            }
            catch { return false; }
        }
    }
}
