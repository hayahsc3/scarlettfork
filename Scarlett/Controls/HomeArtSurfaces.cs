using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using Windows.Foundation;

namespace Scarlett.Controls
{
    /// <summary>
    /// The Home row's decoded art. A picture stays decoded while a tile shows it, and a few stay a while longer, so a
    /// row that is built again (a game started, closed or installed) has its art in the same frame instead of a moment
    /// later. UI thread only.
    /// </summary>
    internal static class HomeArtSurfaces
    {
        /// <summary>A tile's hold on a picture. <see cref="Art"/> can be drawn with at once; it shows when the picture is in.</summary>
        internal sealed class Lease
        {
            internal required string Key;
            internal required LoadedImageSurface Art;
            internal Action? Opened;
        }

        private sealed class Entry
        {
            public required LoadedImageSurface Art;
            public readonly List<Lease> Leases = new();
            public bool Loaded;
        }

        /// <summary>Pictures no tile shows that are kept decoded; the oldest goes when there are more.</summary>
        private const int IdleKept = 24;
        private static readonly Dictionary<string, Entry> Entries = new();
        private static readonly List<string> Idle = new();

        /// <param name="stamp">Tells a file that was replaced from the one decoded before (its time of last change).</param>
        /// <param name="decodeWidth">The widest the picture is decoded, in screen pixels.</param>
        /// <param name="opened">Called once the picture can be seen: right away for one already decoded. Never if it can't be read.</param>
        internal static Lease Take(string path, long stamp, int decodeWidth, Action? opened)
        {
            string key = $"{path}|{stamp}|{decodeWidth}";
            if (!Entries.TryGetValue(key, out var entry))
            {
                // Only the width is limited: no art is anywhere near this tall for its width.
                // The size a surface is asked for is in screen pixels, as an Image's DecodePixelWidth is.
                double width = decodeWidth;
                var art = LoadedImageSurface.StartLoadFromUri(new Uri(path), new Size(width, width * 8));
                entry = new Entry { Art = art };
                Entries[key] = entry;
                var loading = entry;
                art.LoadCompleted += (_, e) =>
                {
                    if (e.Status != LoadedImageSourceLoadStatus.Success) return;
                    loading.Loaded = true;
                    foreach (var lease in loading.Leases.ToArray()) lease.Opened?.Invoke();
                };
            }
            Idle.Remove(key);
            var taken = new Lease { Key = key, Art = entry.Art, Opened = opened };
            entry.Leases.Add(taken);
            if (entry.Loaded) opened?.Invoke();
            return taken;
        }

        /// <summary>The pictures no tile shows go now, not as the row is built again: Home let go of its tiles to rest (HomeSurface.ReleaseArt).</summary>
        internal static void DropIdle()
        {
            foreach (string key in Idle)
                if (Entries.Remove(key, out var gone)) gone.Art.Dispose();
            Idle.Clear();
        }

        internal static void Return(Lease lease)
        {
            lease.Opened = null;
            if (!Entries.TryGetValue(lease.Key, out var entry) || !entry.Leases.Remove(lease) || entry.Leases.Count > 0) return;
            Idle.Add(lease.Key);
            while (Idle.Count > IdleKept)
            {
                string oldest = Idle[0];
                Idle.RemoveAt(0);
                if (Entries.Remove(oldest, out var gone)) gone.Art.Dispose();
            }
        }
    }
}
