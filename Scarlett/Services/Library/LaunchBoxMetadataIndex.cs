using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using Microsoft.Win32.SafeHandles;

namespace Scarlett.Services.Library
{
    /// <summary>Kinds of LaunchBox artwork Scarlett offers.</summary>
    public enum LaunchBoxImageKind { BoxFront, Banner, Background, ClearLogo, Square, Screenshot }

    /// <summary>
    /// One LaunchBox game: its DatabaseID as text, name, platform, release date ("yyyy-MM-dd", or the year alone, or null)
    /// and its best front box image URL (or null).
    /// </summary>
    public sealed record LaunchBoxGame(string Id, string Title, string Platform, string? Released, string? ImageUrl);

    /// <summary>One image of one game. Region is "" for a world image.</summary>
    public sealed record LaunchBoxImage(string GameId, string Title, string Platform, LaunchBoxImageKind Kind, string Region, string Url);

    /// <summary>
    /// An offline index of LaunchBox's public games database, for games no store record covers (mostly emulated games and
    /// games added by hand). It is built once from LaunchBox's Metadata.zip into one file, LaunchBox.index, in its folder:
    /// <list type="bullet">
    /// <item>a 64-byte header: magic, format version, a build stamp, the file length, where the name table is and its hash;</item>
    /// <item>the overviews, UTF-8, written as the XML is read;</item>
    /// <item>each game's images, grouped by game and sorted: kind, order, region and the file name, 21 bytes when the name is a GUID;</item>
    /// <item>the name table: game columns sorted by DatabaseID, platform and region names, titles, and the normalised name
    /// keys (main names, then alternate names), all loaded into memory on first use.</item>
    /// </list>
    /// A build writes a temp file and moves it over the old one when complete. Lookups load the name table once per build
    /// stamp and read overviews and images by seeking, so they are safe on any thread, also during a rebuild. A file that
    /// is missing, of another format version, truncated or damaged counts as no index.
    /// </summary>
    internal static class LaunchBoxMetadataIndex
    {
        public const string ArchiveUrl = "https://gamesdb.launchbox-app.com/Metadata.zip";
        public const string ImageHost = "https://images.launchbox-app.com/";

        /// <summary>The index file's name in its folder.</summary>
        internal const string IndexFileName = "LaunchBox.index";

        private const int FormatVersion = 1;
        private const int HeaderSize = 64;
        private const long MaxTableBytes = 1L << 30;
        private const int ScreenshotLimit = 12;
        private const int ArtworkGames = 200;
        private const byte RawName = 0xFF;
        private static readonly byte[] Magic = "SLBXINDX"u8.ToArray();
        private static readonly string[] Extensions = { ".jpg", ".png", ".jpeg", ".gif", ".webp", ".bmp" };

        private static readonly HttpClient Http = CreateClient();
        private static readonly TimeSpan StallTimeout = TimeSpan.FromMinutes(2);
        private static readonly SemaphoreSlim BuildGate = new(1, 1);

        private static readonly object CacheGate = new();
        private static readonly object LoadGate = new();
        private static readonly Dictionary<string, Index> Cache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, long> BadStamps = new(StringComparer.OrdinalIgnoreCase);

        // ── Public lookups ──────────────────────────────────────────────

        /// <summary>Whether a usable index (current format version) is in the folder. Reads only the file's header.</summary>
        public static bool Exists(string folder)
        {
            try
            {
                string? path = IndexPath(folder);
                if (path == null || !File.Exists(path)) return false;
                using var file = OpenRead(path);
                if (!TryReadHeader(file, out var header)) return false;
                lock (CacheGate) return !(BadStamps.TryGetValue(path, out long bad) && bad == header.Stamp);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Games whose name or any alternate name matches the query, best first, at most <paramref name="limit"/>.</summary>
        public static IReadOnlyList<LaunchBoxGame> Search(string folder, string query, int limit = 30)
        {
            if (limit <= 0 || string.IsNullOrWhiteSpace(query)) return Array.Empty<LaunchBoxGame>();
            return Use<IReadOnlyList<LaunchBoxGame>>(folder, Array.Empty<LaunchBoxGame>(), (index, reader) =>
            {
                var games = Rank(index, query, limit);
                var found = new List<LaunchBoxGame>(games.Count);
                foreach (int g in games) found.Add(GameOf(index, reader, g));
                return found;
            });
        }

        /// <summary>
        /// The game named exactly <paramref name="name"/> (main or alternate name, compared by normalised key), or null.
        /// When several match: the given LaunchBox platform first, then "Windows", then a main name before an alternate
        /// one, then the game with the most images.
        /// </summary>
        public static LaunchBoxGame? FindExact(string folder, string name, string? platform = null)
        {
            string key = NormalizeKey(name);
            if (key.Length == 0) return null;
            byte[] wanted = Encoding.UTF8.GetBytes(key);
            return Use<LaunchBoxGame?>(folder, null, (index, reader) =>
            {
                int best = -1;
                (int Tier, int Alternate, int Images) bestRank = default;
                for (int i = 0; i < index.NameCount; i++)
                {
                    if (!index.Key(i).SequenceEqual(wanted.AsSpan())) continue;
                    int g = index.GameOfName(i);
                    string own = index.PlatformOf(g);
                    int tier = platform != null && own.Equals(platform, StringComparison.OrdinalIgnoreCase) ? 0
                        : own.Equals("Windows", StringComparison.OrdinalIgnoreCase) ? 1 : 2;
                    var rank = (tier, i < index.GameCount ? 0 : 1, -index.TotalImages[g]);
                    if (best < 0 || rank.CompareTo(bestRank) < 0) { best = g; bestRank = rank; }
                }
                return best < 0 ? null : GameOf(index, reader, best);
            });
        }

        /// <summary>
        /// A game's details by DatabaseID: its overview as the description and up to 12 screenshots, gameplay first. Null
        /// when the index has no such game.
        /// </summary>
        public static GameDetails? Fetch(string folder, string id)
        {
            if (!int.TryParse(id?.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int databaseId)) return null;
            return Use<GameDetails?>(folder, null, (index, reader) =>
            {
                int g = Array.BinarySearch(index.Ids, databaseId);
                if (g < 0) return null;
                string? description = null;
                if (index.OverviewLength[g] > 0)
                {
                    description = Encoding.UTF8.GetString(reader.Read(index.OverviewOffset[g], index.OverviewLength[g])).Trim();
                    if (description.Length == 0) description = null;
                }
                var screenshots = Pictures(index, reader, g)
                    .Where(p => p.Kind == LaunchBoxImageKind.Screenshot)
                    .OrderBy(p => p.Sub).ThenBy(p => p.RegionRank).ThenBy(p => p.Order)
                    .Take(ScreenshotLimit)
                    .Select(p => new MetadataMedia(p.Url, p.Url))
                    .ToList();
                return new GameDetails
                {
                    Source = GameMetadata.LaunchBoxSource,
                    Id = databaseId.ToString(CultureInfo.InvariantCulture),
                    Title = index.Title(g),
                    Description = description,
                    Screenshots = screenshots,
                    Facts = GameFacts.Of(null, GameFacts.YearIn(FormatReleased(index.Released[g]))),
                    Fetched = DateTime.UtcNow,
                };
            });
        }

        /// <summary>
        /// Images of the kinds asked for, from games matching the query as <see cref="Search"/> does, at most
        /// <paramref name="limit"/>. Ordered by game, then by the order of <paramref name="kinds"/>, then North America and
        /// world images before other regions.
        /// </summary>
        public static IReadOnlyList<LaunchBoxImage> SearchArtwork(string folder, string query, IReadOnlyList<LaunchBoxImageKind> kinds, int limit = 40)
        {
            if (limit <= 0 || kinds == null || kinds.Count == 0 || string.IsNullOrWhiteSpace(query)) return Array.Empty<LaunchBoxImage>();
            return Use<IReadOnlyList<LaunchBoxImage>>(folder, Array.Empty<LaunchBoxImage>(), (index, reader) =>
            {
                var found = new List<LaunchBoxImage>();
                foreach (int g in Rank(index, query, ArtworkGames))
                {
                    var pictures = Pictures(index, reader, g);
                    if (pictures.Count == 0) continue;
                    string id = index.Ids[g].ToString(CultureInfo.InvariantCulture), title = index.Title(g), platform = index.PlatformOf(g);
                    foreach (var p in pictures
                        .Select(p => (Picture: p, Wanted: IndexOf(kinds, p.Kind)))
                        .Where(x => x.Wanted >= 0)
                        .OrderBy(x => x.Wanted).ThenBy(x => x.Picture.RegionRank).ThenBy(x => x.Picture.Sub).ThenBy(x => x.Picture.Order)
                        .Select(x => x.Picture))
                    {
                        found.Add(new LaunchBoxImage(id, title, platform, p.Kind, p.Region, p.Url));
                        if (found.Count >= limit) return found;
                    }
                }
                return found;
            });
        }

        // ── Building ────────────────────────────────────────────────────

        /// <summary>
        /// Downloads the archive to <paramref name="archivePath"/> (through a ".part" file), builds the index into
        /// <paramref name="folder"/>, deletes the archive and returns the number of games. Throws on failure; any previous
        /// index stays in place.
        /// </summary>
        public static async Task<long> DownloadAndBuildAsync(string folder, string archivePath, CancellationToken cancel = default)
        {
            await BuildGate.WaitAsync(cancel).ConfigureAwait(false);
            string part = archivePath + ".part";
            try
            {
                string? directory = Path.GetDirectoryName(Path.GetFullPath(archivePath));
                if (directory != null) Directory.CreateDirectory(directory);
                var clock = Stopwatch.StartNew();
                long bytes = await DownloadAsync(part, cancel).ConfigureAwait(false);
                File.Move(part, archivePath, overwrite: true);
                DebugLogger.Log($"[LaunchBox] Downloaded {bytes / (1024 * 1024)} MB in {clock.Elapsed.TotalSeconds:F0} s");
                return await Task.Run(() => Build(archivePath, folder, cancel), cancel).ConfigureAwait(false);
            }
            finally
            {
                TryDelete(part);
                TryDelete(archivePath);
                BuildGate.Release();
            }
        }

        /// <summary>
        /// Builds the index into <paramref name="folder"/> from an archive on disk and returns the number of games. The new
        /// index replaces the old one only when complete; lookups on other threads pick it up on their next call.
        /// </summary>
        public static long BuildFromArchive(string archivePath, string folder)
        {
            BuildGate.Wait();
            try { return Build(archivePath, folder, CancellationToken.None); }
            finally { BuildGate.Release(); }
        }

        private static long Build(string archivePath, string folder, CancellationToken cancel)
        {
            Directory.CreateDirectory(folder);
            DeleteStaleTemps(folder);
            string final = Path.Combine(folder, IndexFileName);
            string temp = Path.Combine(folder, $"{IndexFileName}.{Guid.NewGuid():N}.tmp");
            var clock = Stopwatch.StartNew();
            try
            {
                long games;
                using (var zip = ZipFile.OpenRead(archivePath))
                {
                    var entry = zip.Entries.FirstOrDefault(e => e.FullName.Equals("Metadata.xml", StringComparison.OrdinalIgnoreCase))
                        ?? zip.Entries.FirstOrDefault(e => e.Name.Equals("Metadata.xml", StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidDataException("The LaunchBox archive has no Metadata.xml.");
                    using var xml = entry.Open();
                    using var output = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 16);
                    games = new Builder(output, cancel).Build(xml);
                    output.Flush(flushToDisk: true);
                }
                Replace(temp, final);
                DebugLogger.Log($"[LaunchBox] Indexed {games} games in {clock.Elapsed.TotalSeconds:F1} s");
                return games;
            }
            catch (Exception ex)
            {
                TryDelete(temp);
                DebugLogger.Log($"[LaunchBox] Build failed: {ex.GetType().Name}: {ex.Message}");
                throw;
            }
        }

        private static HttpClient CreateClient()
        {
            var client = new HttpClient(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(30) })
            {
                Timeout = TimeSpan.FromMinutes(10),
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Scarlett-Launcher/1.0");
            return client;
        }

        // The client's timeout ends when the headers arrive, so the body has its own: a read that stalls for two minutes fails.
        private static async Task<long> DownloadAsync(string part, CancellationToken cancel)
        {
            using var response = await Http.GetAsync(ArchiveUrl, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            long? expected = response.Content.Headers.ContentLength;
            byte[] buffer = ArrayPool<byte>.Shared.Rent(1 << 17);
            long total = 0;
            try
            {
                await using var source = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
                await using var target = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.Asynchronous);
                using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                while (true)
                {
                    stall.CancelAfter(StallTimeout);
                    int read;
                    try { read = await source.ReadAsync(buffer.AsMemory(), stall.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
                    {
                        throw new TimeoutException("The LaunchBox download stalled.");
                    }
                    if (read == 0) break;
                    await target.WriteAsync(buffer.AsMemory(0, read), cancel).ConfigureAwait(false);
                    total += read;
                }
                await target.FlushAsync(cancel).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
            if (expected is long length && total != length) throw new IOException($"The LaunchBox download ended early ({total} of {length} bytes).");
            return total;
        }

        // A lookup may have the old file open for a moment, which makes Windows refuse the move: try again for a while.
        private static void Replace(string temp, string final)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    File.Move(temp, final, overwrite: true);
                    return;
                }
                catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 200)
                {
                    Thread.Sleep(25);
                }
            }
        }

        private static void DeleteStaleTemps(string folder)
        {
            try
            {
                foreach (string file in Directory.EnumerateFiles(folder, IndexFileName + ".*.tmp")) TryDelete(file);
            }
            catch (Exception) { }
        }

        private static void TryDelete(string path)
        {
            try { File.Delete(path); } catch (Exception) { }
        }

        // ── Names ───────────────────────────────────────────────────────

        /// <summary>
        /// A name's matching key: lower case letters and digits only, accents folded (é → e) and "&amp;" read as "and", so
        /// "Ratchet &amp; Clank" and "ratchet and clank" have the same key.
        /// </summary>
        internal static string NormalizeKey(string? text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var key = new StringBuilder(text.Length + 4);
            bool ascii = true;
            foreach (char c in text)
            {
                if (c >= 0x80) { ascii = false; break; }
                if (c is >= 'a' and <= 'z' or >= '0' and <= '9') key.Append(c);
                else if (c is >= 'A' and <= 'Z') key.Append((char)(c | 0x20));
                else if (c == '&') key.Append("and");
            }
            if (ascii) return key.ToString();

            // Keep letters and numbers first, so compatibility folding can't turn a symbol such as ™ into letters.
            key.Clear();
            Span<char> pair = stackalloc char[2];
            foreach (Rune rune in text.EnumerateRunes())
            {
                if (rune.Value == '&') key.Append("and");
                else if (IsWordRune(rune)) key.Append(pair[..rune.EncodeToUtf16(pair)]);
            }
            string folded = key.ToString().Normalize(NormalizationForm.FormKD);
            key.Clear();
            foreach (Rune rune in folded.EnumerateRunes())
            {
                if (!IsWordRune(rune)) continue;
                Rune lower = Rune.ToLowerInvariant(rune);
                switch (lower.Value)
                {
                    case 'ø': key.Append('o'); break;
                    case 'æ': key.Append("ae"); break;
                    case 'œ': key.Append("oe"); break;
                    case 'ß': key.Append("ss"); break;
                    case 'đ': case 'ð': key.Append('d'); break;
                    case 'ł': key.Append('l'); break;
                    case 'ħ': key.Append('h'); break;
                    case 'ı': key.Append('i'); break;
                    case 'þ': key.Append("th"); break;
                    default: key.Append(pair[..lower.EncodeToUtf16(pair)]); break;
                }
            }
            return key.ToString();
        }

        private static bool IsWordRune(Rune rune)
        {
            switch (Rune.GetUnicodeCategory(rune))
            {
                case UnicodeCategory.ModifierLetter:
                    return rune.Value is < 0x02B0 or > 0x02FF;   // ʼ and friends are apostrophes, not letters
                case UnicodeCategory.UppercaseLetter:
                case UnicodeCategory.LowercaseLetter:
                case UnicodeCategory.TitlecaseLetter:
                case UnicodeCategory.OtherLetter:
                case UnicodeCategory.DecimalDigitNumber:
                case UnicodeCategory.LetterNumber:
                case UnicodeCategory.OtherNumber:
                    return true;
                default:
                    return false;
            }
        }

        // Games matching the query, best first: exact key, then key starting with the query, then key containing every
        // word of the query. Within a rank a main name beats an alternate one, then shorter names win, then games with more
        // images. One entry per game.
        private static List<int> Rank(Index index, string query, int limit)
        {
            var ranked = new List<int>();
            string key = NormalizeKey(query);
            if (key.Length == 0 || limit <= 0) return ranked;
            byte[] whole = Encoding.UTF8.GetBytes(key);
            byte[][] words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Select(NormalizeKey).Where(w => w.Length > 0).Distinct(StringComparer.Ordinal)
                .OrderByDescending(w => w.Length).Select(w => Encoding.UTF8.GetBytes(w)).ToArray();
            if (words.Length == 0) words = new[] { whole };
            int longest = words[0].Length;

            int games = index.GameCount;
            long[] best = ArrayPool<long>.Shared.Rent(games);
            try
            {
                best.AsSpan(0, games).Fill(long.MaxValue);
                for (int i = 0; i < index.NameCount; i++)
                {
                    var name = index.Key(i);
                    int rank;
                    if (name.StartsWith(whole.AsSpan())) rank = name.Length == whole.Length ? 0 : 1;
                    else
                    {
                        if (name.Length < longest) continue;
                        bool all = true;
                        foreach (byte[] word in words)
                        {
                            if (name.IndexOf(word.AsSpan()) < 0) { all = false; break; }
                        }
                        if (!all) continue;
                        rank = 2;
                    }
                    bool alternate = i >= games;
                    int g = alternate ? index.AltGame[i - games] : i;
                    long score = ((long)rank << 60) | ((alternate ? 1L : 0L) << 59) | ((long)Math.Min(name.Length, 0xFFFF) << 32)
                        | (uint)(int.MaxValue - Math.Max(0, index.TotalImages[g]));
                    if (score < best[g]) best[g] = score;
                }

                // Keep the best few in a max-heap, so a short query that matches most names doesn't sort them all.
                var top = new PriorityQueue<int, (long Score, int Game)>(limit + 1, Comparer<(long Score, int Game)>.Create((a, b) => b.CompareTo(a)));
                for (int g = 0; g < games; g++)
                {
                    long score = best[g];
                    if (score == long.MaxValue) continue;
                    if (top.Count < limit) top.Enqueue(g, (score, g));
                    else if (top.TryPeek(out _, out var worst) && (score, g).CompareTo(worst) < 0) top.DequeueEnqueue(g, (score, g));
                }
                while (top.Count > 0) ranked.Add(top.Dequeue());
                ranked.Reverse();
                return ranked;
            }
            finally
            {
                ArrayPool<long>.Shared.Return(best);
            }
        }

        private static int IndexOf(IReadOnlyList<LaunchBoxImageKind> kinds, LaunchBoxImageKind kind)
        {
            for (int i = 0; i < kinds.Count; i++) if (kinds[i] == kind) return i;
            return -1;
        }

        private static LaunchBoxGame GameOf(Index index, Reader reader, int g)
        {
            string? box = null;
            int boxRank = int.MaxValue;
            foreach (var picture in Pictures(index, reader, g))
            {
                if (picture.Kind == LaunchBoxImageKind.BoxFront && picture.RegionRank < boxRank)
                {
                    box = picture.Url;
                    boxRank = picture.RegionRank;
                }
            }
            return new LaunchBoxGame(index.Ids[g].ToString(CultureInfo.InvariantCulture), index.Title(g), index.PlatformOf(g),
                FormatReleased(index.Released[g]), box);
        }

        // ── Images ──────────────────────────────────────────────────────

        private readonly record struct Picture(LaunchBoxImageKind Kind, byte Sub, string Region, int RegionRank, string Url, int Order);

        // One image entry: kind, sub-order, region (ushort), then either an extension number and the file name's GUID
        // (16 bytes) or 0xFF, a ushort length and the file name in UTF-8.
        private static List<Picture> Pictures(Index index, Reader reader, int g)
        {
            var pictures = new List<Picture>();
            int length = index.ImagesLength[g];
            if (length == 0) return pictures;
            byte[] block = reader.Read(index.ImagesOffset[g], length);
            int at = 0;
            while (at + 5 <= block.Length)
            {
                byte kind = block[at], sub = block[at + 1], format = block[at + 4];
                int region = BinaryPrimitives.ReadUInt16LittleEndian(block.AsSpan(at + 2));
                at += 5;
                string file;
                if (format == RawName)
                {
                    if (at + 2 > block.Length) break;
                    int size = BinaryPrimitives.ReadUInt16LittleEndian(block.AsSpan(at));
                    at += 2;
                    if (at + size > block.Length) break;
                    file = EscapePath(Encoding.UTF8.GetString(block, at, size));
                    at += size;
                }
                else
                {
                    if (format >= Extensions.Length || at + 16 > block.Length) break;
                    file = new Guid(block.AsSpan(at, 16)).ToString("D") + Extensions[format];
                    at += 16;
                }
                if (kind > (byte)LaunchBoxImageKind.Screenshot) continue;
                string regionName = region < index.Regions.Length ? index.Regions[region] : "";
                pictures.Add(new Picture((LaunchBoxImageKind)kind, sub, regionName, RegionRank(regionName), ImageHost + file, pictures.Count));
            }
            return pictures;
        }

        private static string EscapePath(string file) => string.Join('/', file.Split('/').Select(Uri.EscapeDataString));

        // North America and world images come before other regions.
        private static int RegionRank(string region) =>
            region.Length == 0
            || region.Equals("North America", StringComparison.OrdinalIgnoreCase)
            || region.Equals("United States", StringComparison.OrdinalIgnoreCase)
            || region.Equals("USA", StringComparison.OrdinalIgnoreCase)
            || region.Equals("World", StringComparison.OrdinalIgnoreCase) ? 0 : 1;

        // The kinds Scarlett keeps, and their order within a kind: plain banners before Steam ones, gameplay screenshots first.
        private static bool TryKind(string type, out LaunchBoxImageKind kind, out byte sub)
        {
            sub = 0;
            kind = default;
            if (Is(type, "Box - Front")) kind = LaunchBoxImageKind.BoxFront;
            else if (Is(type, "Banner")) kind = LaunchBoxImageKind.Banner;
            else if (Is(type, "Steam Banner")) { kind = LaunchBoxImageKind.Banner; sub = 1; }
            else if (Is(type, "Fanart - Background")) kind = LaunchBoxImageKind.Background;
            else if (Is(type, "Clear Logo")) kind = LaunchBoxImageKind.ClearLogo;
            else if (Is(type, "Square")) kind = LaunchBoxImageKind.Square;
            else if (type.StartsWith("Screenshot", StringComparison.OrdinalIgnoreCase))
            {
                kind = LaunchBoxImageKind.Screenshot;
                sub = Is(type, "Screenshot - Gameplay") ? (byte)0
                    : Is(type, "Screenshot - Game Title") ? (byte)1
                    : Is(type, "Screenshot - Game Select") ? (byte)2
                    : Is(type, "Screenshot - Game Over") ? (byte)3
                    : Is(type, "Screenshot - High Scores") ? (byte)4 : (byte)5;
            }
            else return false;
            return true;

            static bool Is(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
        }

        // ── Dates ───────────────────────────────────────────────────────

        // yyyyMMdd, yyyy0000 for a year alone, 0 for none. The date part is taken as written, without time zone shifts.
        private static int ParseReleased(string? date, string? year)
        {
            date = date?.Trim();
            if (date is { Length: >= 10 }
                && DateTime.TryParseExact(date.AsSpan(0, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                return day.Year * 10000 + day.Month * 100 + day.Day;
            if (int.TryParse(year?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int y) && y is >= 1 and <= 9999) return y * 10000;
            if (date is { Length: >= 4 } && int.TryParse(date.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out y) && y >= 1) return y * 10000;
            return 0;
        }

        private static string? FormatReleased(int value)
        {
            if (value <= 0) return null;
            int year = value / 10000, month = value / 100 % 100, day = value % 100;
            return month == 0
                ? year.ToString("D4", CultureInfo.InvariantCulture)
                : string.Create(CultureInfo.InvariantCulture, $"{year:D4}-{month:D2}-{day:D2}");
        }

        // ── Reading the file ────────────────────────────────────────────

        private readonly record struct Header(long Stamp, long TableOffset, int TableLength, ulong TableHash, int GameCount);

        private static string? IndexPath(string folder) =>
            string.IsNullOrWhiteSpace(folder) ? null : Path.GetFullPath(Path.Combine(folder, IndexFileName));

        // Shared for delete too, so a rebuild can move its new file over this one while it is open.
        private static SafeFileHandle OpenRead(string path) =>
            File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.RandomAccess);

        private static void ReadExactly(SafeFileHandle file, Span<byte> into, long offset)
        {
            while (into.Length > 0)
            {
                int read = RandomAccess.Read(file, into, offset);
                if (read <= 0) throw new EndOfStreamException("The LaunchBox index ended early.");
                into = into[read..];
                offset += read;
            }
        }

        private static bool TryReadHeader(SafeFileHandle file, out Header header)
        {
            header = default;
            long length = RandomAccess.GetLength(file);
            if (length < HeaderSize) return false;
            Span<byte> h = stackalloc byte[HeaderSize];
            ReadExactly(file, h, 0);
            if (!h[..8].SequenceEqual(Magic)
                || BinaryPrimitives.ReadInt32LittleEndian(h[8..]) != FormatVersion
                || BinaryPrimitives.ReadInt32LittleEndian(h[12..]) != HeaderSize) return false;
            long stamp = BinaryPrimitives.ReadInt64LittleEndian(h[16..]);
            long declared = BinaryPrimitives.ReadInt64LittleEndian(h[24..]);
            long tableOffset = BinaryPrimitives.ReadInt64LittleEndian(h[32..]);
            long tableLength = BinaryPrimitives.ReadInt64LittleEndian(h[40..]);
            ulong hash = BinaryPrimitives.ReadUInt64LittleEndian(h[48..]);
            int games = BinaryPrimitives.ReadInt32LittleEndian(h[56..]);
            if (declared != length || tableLength <= 0 || tableLength > MaxTableBytes || tableOffset < HeaderSize
                || tableOffset != length - tableLength || games <= 0) return false;
            header = new Header(stamp, tableOffset, (int)tableLength, hash, games);
            return true;
        }

        // The index in the folder now, loaded once per build; null when there is none or it is damaged.
        private static Index? Current(string path)
        {
            if (!File.Exists(path)) return null;
            using var file = OpenRead(path);
            if (!TryReadHeader(file, out var header)) return null;
            lock (CacheGate)
            {
                if (Cache.TryGetValue(path, out var cached) && cached.Stamp == header.Stamp) return cached;
                if (BadStamps.TryGetValue(path, out long bad) && bad == header.Stamp) return null;
            }
            lock (LoadGate)
            {
                lock (CacheGate)
                {
                    if (Cache.TryGetValue(path, out var cached) && cached.Stamp == header.Stamp) return cached;
                    if (BadStamps.TryGetValue(path, out long bad) && bad == header.Stamp) return null;
                }
                Index? index = null;
                var clock = Stopwatch.StartNew();
                try
                {
                    index = Index.Load(file, header);
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException or OverflowException or ArgumentException)
                {
                    DebugLogger.Log($"[LaunchBox] Index unreadable: {ex.Message}");
                }
                lock (CacheGate)
                {
                    if (index != null)
                    {
                        Cache[path] = index;
                        BadStamps.Remove(path);
                    }
                    else
                    {
                        Cache.Remove(path);
                        BadStamps[path] = header.Stamp;
                    }
                }
                if (index != null) DebugLogger.Log($"[LaunchBox] Loaded {index.GameCount} games, {index.NameCount} names in {clock.ElapsedMilliseconds} ms");
                return index;
            }
        }

        private static T Use<T>(string folder, T fallback, Func<Index, Reader, T> work)
        {
            try
            {
                string? path = IndexPath(folder);
                if (path == null) return fallback;
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    var index = Current(path);
                    if (index == null) return fallback;
                    using var reader = new Reader(path, index.Stamp);
                    try
                    {
                        return work(index, reader);
                    }
                    catch (StaleIndexException)
                    {
                        // A rebuild replaced the file between loading the names and reading a record: load the new one.
                    }
                }
                return fallback;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[LaunchBox] Lookup failed: {ex.GetType().Name}: {ex.Message}");
                return fallback;
            }
        }

        private sealed class StaleIndexException : Exception { }

        // Reads records from the same build the names came from. Opens the file only when a record is needed, so the
        // name scan holds no handle that would hold up a rebuild's move.
        private sealed class Reader : IDisposable
        {
            private readonly string _path;
            private readonly long _stamp;
            private SafeFileHandle? _file;

            public Reader(string path, long stamp)
            {
                _path = path;
                _stamp = stamp;
            }

            public byte[] Read(long offset, int length)
            {
                if (length <= 0) return Array.Empty<byte>();
                if (_file == null)
                {
                    var file = OpenRead(_path);
                    if (!TryReadHeader(file, out var header) || header.Stamp != _stamp)
                    {
                        file.Dispose();
                        throw new StaleIndexException();
                    }
                    _file = file;
                }
                var data = new byte[length];
                ReadExactly(_file, data, offset);
                return data;
            }

            public void Dispose() => _file?.Dispose();
        }

        // The name table, in memory. Columns are indexed by game, in DatabaseID order. Names 0..GameCount-1 are the main
        // names; the rest are alternate names, their games in AltGame.
        private sealed class Index
        {
            public long Stamp;
            public int GameCount;
            public string[] Platforms = Array.Empty<string>();
            public string[] Regions = Array.Empty<string>();
            public int[] Ids = Array.Empty<int>();
            public int[] Released = Array.Empty<int>();
            public ushort[] Platform = Array.Empty<ushort>();
            public long[] OverviewOffset = Array.Empty<long>();
            public int[] OverviewLength = Array.Empty<int>();
            public long[] ImagesOffset = Array.Empty<long>();
            public int[] ImagesLength = Array.Empty<int>();
            public int[] TotalImages = Array.Empty<int>();
            public int[] TitleStarts = Array.Empty<int>();
            public byte[] Titles = Array.Empty<byte>();
            public int[] KeyStarts = Array.Empty<int>();
            public byte[] Keys = Array.Empty<byte>();
            public int[] AltGame = Array.Empty<int>();

            public int NameCount => KeyStarts.Length - 1;
            public ReadOnlySpan<byte> Key(int name) => Keys.AsSpan(KeyStarts[name], KeyStarts[name + 1] - KeyStarts[name]);
            public int GameOfName(int name) => name < GameCount ? name : AltGame[name - GameCount];
            public string Title(int g) => Encoding.UTF8.GetString(Titles, TitleStarts[g], TitleStarts[g + 1] - TitleStarts[g]);
            public string PlatformOf(int g) => Platforms[Platform[g]];

            public static Index? Load(SafeFileHandle file, Header header)
            {
                var table = new byte[header.TableLength];
                ReadExactly(file, table, header.TableOffset);
                if (Hash(table) != header.TableHash)
                {
                    DebugLogger.Log("[LaunchBox] Index damaged: the name table's hash doesn't match");
                    return null;
                }
                var read = new Cursor(table);
                int games = read.Count(), alternates = read.Count(), platforms = read.Count(), regions = read.Count();
                int titleBytes = read.Count(), keyBytes = read.Count();
                if (games != header.GameCount) throw new InvalidDataException("Game count mismatch.");
                var index = new Index { Stamp = header.Stamp, GameCount = games };
                index.Platforms = new string[platforms];
                for (int i = 0; i < platforms; i++) index.Platforms[i] = read.Text();
                index.Regions = new string[regions];
                for (int i = 0; i < regions; i++) index.Regions[i] = read.Text();
                index.Ids = read.Column<int>(games);
                index.Released = read.Column<int>(games);
                index.Platform = read.Column<ushort>(games);
                index.OverviewOffset = read.Column<long>(games);
                index.OverviewLength = read.Column<int>(games);
                index.ImagesOffset = read.Column<long>(games);
                index.ImagesLength = read.Column<int>(games);
                index.TotalImages = read.Column<int>(games);
                index.TitleStarts = read.Column<int>(games + 1);
                index.Titles = read.Column<byte>(titleBytes);
                index.KeyStarts = read.Column<int>(checked(games + alternates + 1));
                index.Keys = read.Column<byte>(keyBytes);
                index.AltGame = read.Column<int>(alternates);
                if (!read.AtEnd) throw new InvalidDataException("Trailing bytes in the name table.");
                index.Check(header.TableOffset);
                return index;
            }

            // Everything a lookup indexes with is in range, so a damaged file fails here and not in a search.
            private void Check(long dataEnd)
            {
                static void Require(bool ok) { if (!ok) throw new InvalidDataException("The LaunchBox index is inconsistent."); }
                static void Starts(int[] starts, int total)
                {
                    Require(starts.Length > 0 && starts[0] == 0 && starts[^1] == total);
                    for (int i = 1; i < starts.Length; i++) Require(starts[i] >= starts[i - 1]);
                }
                Starts(TitleStarts, Titles.Length);
                Starts(KeyStarts, Keys.Length);
                Require(Platforms.Length > 0);
                for (int g = 0; g < GameCount; g++)
                {
                    Require(g == 0 || Ids[g] > Ids[g - 1]);
                    Require(Platform[g] < Platforms.Length);
                    Require(OverviewLength[g] >= 0 && OverviewOffset[g] >= HeaderSize && OverviewOffset[g] <= dataEnd - OverviewLength[g]);
                    Require(ImagesLength[g] >= 0 && ImagesOffset[g] >= HeaderSize && ImagesOffset[g] <= dataEnd - ImagesLength[g]);
                }
                foreach (int g in AltGame) Require(g >= 0 && g < GameCount);
            }
        }

        private ref struct Cursor
        {
            private readonly ReadOnlySpan<byte> _data;
            private int _at;

            public Cursor(ReadOnlySpan<byte> data)
            {
                _data = data;
                _at = 0;
            }

            public bool AtEnd => _at == _data.Length;

            public int Count()
            {
                int value = BinaryPrimitives.ReadInt32LittleEndian(Take(4));
                if (value < 0) throw new InvalidDataException("Negative count in the LaunchBox index.");
                return value;
            }

            public string Text() => Encoding.UTF8.GetString(Take(Count()));

            // The file is written little-endian, as every machine Scarlett runs on is.
            public T[] Column<T>(int count) where T : unmanaged =>
                MemoryMarshal.Cast<byte, T>(Take(checked(count * System.Runtime.CompilerServices.Unsafe.SizeOf<T>()))).ToArray();

            private ReadOnlySpan<byte> Take(int length)
            {
                if (length < 0 || length > _data.Length - _at) throw new InvalidDataException("The LaunchBox index is truncated.");
                var span = _data.Slice(_at, length);
                _at += length;
                return span;
            }
        }

        private static ulong Hash(ReadOnlySpan<byte> data)
        {
            ulong h = 0x6A09E667F3BCC909UL ^ (ulong)data.Length;
            var words = MemoryMarshal.Cast<byte, ulong>(data);
            foreach (ulong word in words)
            {
                h = (h ^ word) * 0x9E3779B97F4A7C15UL;
                h ^= h >> 31;
            }
            for (int i = words.Length * 8; i < data.Length; i++) h = (h ^ data[i]) * 0x100000001B3UL;
            h ^= h >> 33;
            h *= 0xFF51AFD7ED558CCDUL;
            h ^= h >> 33;
            return h;
        }

        // ── Writing the file ────────────────────────────────────────────

        // Streams Metadata.xml once. Overviews go straight to the output; games, alternate names and images wait in
        // compact lists until the end, because LaunchBox doesn't keep a game's records together.
        private sealed class Builder
        {
            private readonly FileStream _out;
            private readonly CancellationToken _cancel;
            private readonly List<PendingGame> _games = new();
            private readonly HashSet<int> _seen = new();
            private readonly List<(int Game, string Key)> _alternates = new();
            private readonly ChunkList<PendingImage> _images = new();
            private readonly List<string> _rawNames = new();
            private readonly Dictionary<int, int> _imageTotals = new();
            private readonly Dictionary<string, ushort> _platformIds = new(StringComparer.Ordinal);
            private readonly List<string> _platforms = new();
            private readonly Dictionary<string, ushort> _regionIds = new(StringComparer.Ordinal) { [""] = 0 };
            private readonly List<string> _regions = new() { "" };
            private long _records;

            private record struct PendingGame(int Id, string Title, ushort Platform, int Released, long OverviewOffset, int OverviewLength);

            private struct PendingImage
            {
                public int Game;
                public Guid Name;
                public int Raw;
                public byte Kind, Sub, Extension;
                public ushort Region;
            }

            public Builder(FileStream output, CancellationToken cancel)
            {
                _out = output;
                _cancel = cancel;
            }

            public long Build(Stream xml)
            {
                _out.Write(new byte[HeaderSize]);
                ReadRecords(xml);
                if (_games.Count == 0) throw new InvalidDataException("Metadata.xml lists no games.");
                return Finish();
            }

            private void ReadRecords(Stream stream)
            {
                var settings = new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    IgnoreComments = true,
                    IgnoreProcessingInstructions = true,
                    IgnoreWhitespace = true,
                    CheckCharacters = false,
                    CloseInput = false,
                };
                using var xml = XmlReader.Create(stream, settings);
                xml.MoveToContent();
                if (xml.NodeType != XmlNodeType.Element || xml.LocalName != "LaunchBox")
                    throw new InvalidDataException("Metadata.xml doesn't start with <LaunchBox>.");
                if (xml.IsEmptyElement) return;
                int depth = xml.Depth;
                xml.Read();
                while (!xml.EOF)
                {
                    if (xml.NodeType == XmlNodeType.Element)
                    {
                        if (++_records % 4096 == 0) _cancel.ThrowIfCancellationRequested();
                        switch (xml.LocalName)
                        {
                            case "Game": ReadGame(xml); break;
                            case "GameAlternateName": ReadAlternateName(xml); break;
                            case "GameImage": ReadImage(xml); break;
                            default: xml.Skip(); break;
                        }
                    }
                    else if (xml.NodeType == XmlNodeType.EndElement && xml.Depth == depth) break;
                    else xml.Read();
                }
            }

            private void ReadGame(XmlReader xml)
            {
                string? id = null, name = null, platform = null, date = null, year = null, overview = null;
                int depth = xml.Depth;
                if (!EnterRecord(xml)) return;
                while (NextField(xml, depth))
                {
                    switch (xml.LocalName)
                    {
                        case "DatabaseID": id = Text(xml); break;
                        case "Name": name = Text(xml); break;
                        case "Platform": platform = Text(xml); break;
                        case "ReleaseDate": date = Text(xml); break;
                        case "ReleaseYear": year = Text(xml); break;
                        case "Overview": overview = Text(xml); break;
                        default: xml.Skip(); break;
                    }
                }
                if (!TryId(id, out int databaseId) || string.IsNullOrWhiteSpace(name) || !_seen.Add(databaseId)) return;

                long offset = HeaderSize;
                int length = 0;
                overview = overview?.Trim();
                if (!string.IsNullOrEmpty(overview))
                {
                    byte[] buffer = ArrayPool<byte>.Shared.Rent(Encoding.UTF8.GetMaxByteCount(overview.Length));
                    try
                    {
                        length = Encoding.UTF8.GetBytes(overview, buffer);
                        offset = _out.Position;
                        _out.Write(buffer, 0, length);
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(buffer);
                    }
                }
                _games.Add(new PendingGame(databaseId, name.Trim(), Intern(_platformIds, _platforms, platform?.Trim() ?? ""),
                    ParseReleased(date, year), offset, length));
            }

            private void ReadAlternateName(XmlReader xml)
            {
                string? id = null, name = null;
                int depth = xml.Depth;
                if (!EnterRecord(xml)) return;
                while (NextField(xml, depth))
                {
                    switch (xml.LocalName)
                    {
                        case "DatabaseID": id = Text(xml); break;
                        case "AlternateName": name = Text(xml); break;
                        default: xml.Skip(); break;
                    }
                }
                if (!TryId(id, out int databaseId)) return;
                string key = NormalizeKey(name);
                if (key.Length > 0) _alternates.Add((databaseId, key));
            }

            private void ReadImage(XmlReader xml)
            {
                string? id = null, file = null, type = null, region = null;
                int depth = xml.Depth;
                if (!EnterRecord(xml)) return;
                while (NextField(xml, depth))
                {
                    switch (xml.LocalName)
                    {
                        case "DatabaseID": id = Text(xml); break;
                        case "FileName": file = Text(xml); break;
                        case "Type": type = Text(xml); break;
                        case "Region": region = Text(xml); break;
                        default: xml.Skip(); break;
                    }
                }
                if (!TryId(id, out int databaseId)) return;
                CollectionsMarshal.GetValueRefOrAddDefault(_imageTotals, databaseId, out _)++;
                file = file?.Trim();
                if (string.IsNullOrEmpty(file) || type == null || !TryKind(type.Trim(), out var kind, out byte sub)) return;

                var image = new PendingImage
                {
                    Game = databaseId,
                    Kind = (byte)kind,
                    Sub = sub,
                    Region = Intern(_regionIds, _regions, region?.Trim() ?? ""),
                    Raw = -1,
                };
                int dot = file.LastIndexOf('.');
                int extension = dot > 0 ? Array.FindIndex(Extensions, e => file.AsSpan(dot).Equals(e, StringComparison.Ordinal)) : -1;
                // A GUID in lower case comes back from the 16 bytes exactly as written; anything else is kept as text.
                if (extension >= 0 && Guid.TryParseExact(file.AsSpan(0, dot), "D", out var guid) && !HasUpperCase(file.AsSpan(0, dot)))
                {
                    image.Name = guid;
                    image.Extension = (byte)extension;
                }
                else
                {
                    if (Encoding.UTF8.GetByteCount(file) > ushort.MaxValue) return;
                    image.Raw = _rawNames.Count;
                    image.Extension = RawName;
                    _rawNames.Add(file);
                }
                _images.Add(image);
            }

            private static bool HasUpperCase(ReadOnlySpan<char> text)
            {
                foreach (char c in text) if (c is >= 'A' and <= 'Z') return true;
                return false;
            }

            private static bool TryId(string? text, out int id) =>
                int.TryParse(text?.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out id);

            private static ushort Intern(Dictionary<string, ushort> ids, List<string> names, string name)
            {
                if (ids.TryGetValue(name, out ushort id)) return id;
                if (names.Count > ushort.MaxValue) throw new InvalidDataException("Too many distinct platform or region names.");
                id = (ushort)names.Count;
                ids[name] = id;
                names.Add(name);
                return id;
            }

            // Moves into a record's children; false (and past it) when the record is empty.
            private static bool EnterRecord(XmlReader xml)
            {
                bool empty = xml.IsEmptyElement;
                xml.Read();
                return !empty;
            }

            // Moves to the record's next field element; false, and past the record's end, when there are no more.
            private static bool NextField(XmlReader xml, int depth)
            {
                while (!xml.EOF)
                {
                    if (xml.NodeType == XmlNodeType.Element && xml.Depth == depth + 1) return true;
                    if (xml.NodeType == XmlNodeType.EndElement && xml.Depth == depth)
                    {
                        xml.Read();
                        return false;
                    }
                    xml.Read();
                }
                return false;
            }

            // A field's text, leaving the reader past its end. Text inside unexpected child elements is included.
            private static string Text(XmlReader xml)
            {
                if (xml.IsEmptyElement)
                {
                    xml.Read();
                    return "";
                }
                int depth = xml.Depth;
                string? first = null;
                StringBuilder? more = null;
                xml.Read();
                while (!xml.EOF && !(xml.NodeType == XmlNodeType.EndElement && xml.Depth == depth))
                {
                    if (xml.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace)
                    {
                        if (first == null) first = xml.Value;
                        else (more ??= new StringBuilder(first)).Append(xml.Value);
                    }
                    xml.Read();
                }
                xml.Read();
                return more?.ToString() ?? first ?? "";
            }

            private long Finish()
            {
                _cancel.ThrowIfCancellationRequested();
                int n = _games.Count;
                var ids = new int[n];
                var order = new int[n];
                for (int i = 0; i < n; i++)
                {
                    ids[i] = _games[i].Id;
                    order[i] = i;
                }
                Array.Sort(ids, order);

                var imagesOffset = new long[n];
                var imagesLength = new int[n];
                WriteImages(ids, imagesOffset, imagesLength);
                long tableOffset = _out.Position;

                // Main keys, then alternate keys that differ from their game's main key, one of each per game.
                var mainKeys = new string[n];
                for (int t = 0; t < n; t++) mainKeys[t] = NormalizeKey(_games[order[t]].Title);
                var alternates = new List<(int Game, string Key)>(_alternates.Count);
                foreach (var (id, key) in _alternates)
                {
                    int t = Array.BinarySearch(ids, id);
                    if (t >= 0 && key != mainKeys[t]) alternates.Add((t, key));
                }
                _alternates.Clear();
                alternates.Sort((a, b) => a.Game != b.Game ? a.Game.CompareTo(b.Game) : string.CompareOrdinal(a.Key, b.Key));
                int kept = 0;
                for (int a = 0; a < alternates.Count; a++)
                {
                    if (kept == 0 || alternates[a] != alternates[kept - 1]) alternates[kept++] = alternates[a];
                }
                alternates.RemoveRange(kept, alternates.Count - kept);

                var titles = new MemoryStream();
                var titleStarts = new int[n + 1];
                var keys = new MemoryStream();
                var keyStarts = new int[n + alternates.Count + 1];
                for (int t = 0; t < n; t++)
                {
                    titles.Write(Encoding.UTF8.GetBytes(_games[order[t]].Title));
                    titleStarts[t + 1] = checked((int)titles.Length);
                    keys.Write(Encoding.UTF8.GetBytes(mainKeys[t]));
                    keyStarts[t + 1] = checked((int)keys.Length);
                }
                var altGame = new int[alternates.Count];
                for (int a = 0; a < alternates.Count; a++)
                {
                    altGame[a] = alternates[a].Game;
                    keys.Write(Encoding.UTF8.GetBytes(alternates[a].Key));
                    keyStarts[n + a + 1] = checked((int)keys.Length);
                }

                var released = new int[n];
                var platform = new ushort[n];
                var overviewOffset = new long[n];
                var overviewLength = new int[n];
                var totals = new int[n];
                for (int t = 0; t < n; t++)
                {
                    var game = _games[order[t]];
                    released[t] = game.Released;
                    platform[t] = game.Platform;
                    overviewOffset[t] = game.OverviewOffset;
                    overviewLength[t] = game.OverviewLength;
                    totals[t] = _imageTotals.TryGetValue(game.Id, out int count) ? count : 0;
                }

                long size = 24 + _platforms.Concat(_regions).Sum(p => 4L + Encoding.UTF8.GetByteCount(p)) + 40L * n
                    + 4L * (n + 1) + titles.Length + 4L * keyStarts.Length + keys.Length + 4L * altGame.Length;
                if (size > MaxTableBytes) throw new InvalidDataException("The LaunchBox name table is too large.");
                using var table = new MemoryStream((int)size);
                var w = new BinaryWriter(table);
                w.Write(n);
                w.Write(alternates.Count);
                w.Write(_platforms.Count);
                w.Write(_regions.Count);
                w.Write(checked((int)titles.Length));
                w.Write(checked((int)keys.Length));
                foreach (string name in _platforms.Concat(_regions))
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(name);
                    w.Write(bytes.Length);
                    w.Write(bytes);
                }
                w.Write(MemoryMarshal.AsBytes(ids.AsSpan()));
                w.Write(MemoryMarshal.AsBytes(released.AsSpan()));
                w.Write(MemoryMarshal.AsBytes(platform.AsSpan()));
                w.Write(MemoryMarshal.AsBytes(overviewOffset.AsSpan()));
                w.Write(MemoryMarshal.AsBytes(overviewLength.AsSpan()));
                w.Write(MemoryMarshal.AsBytes(imagesOffset.AsSpan()));
                w.Write(MemoryMarshal.AsBytes(imagesLength.AsSpan()));
                w.Write(MemoryMarshal.AsBytes(totals.AsSpan()));
                w.Write(MemoryMarshal.AsBytes(titleStarts.AsSpan()));
                w.Write(titles.GetBuffer().AsSpan(0, (int)titles.Length));
                w.Write(MemoryMarshal.AsBytes(keyStarts.AsSpan()));
                w.Write(keys.GetBuffer().AsSpan(0, (int)keys.Length));
                w.Write(MemoryMarshal.AsBytes(altGame.AsSpan()));
                w.Flush();
                var tableBytes = table.GetBuffer().AsSpan(0, (int)table.Length);
                _out.Write(tableBytes);

                Span<byte> header = stackalloc byte[HeaderSize];
                header.Clear();
                Magic.CopyTo(header);
                BinaryPrimitives.WriteInt32LittleEndian(header[8..], FormatVersion);
                BinaryPrimitives.WriteInt32LittleEndian(header[12..], HeaderSize);
                BinaryPrimitives.WriteInt64LittleEndian(header[16..], Random.Shared.NextInt64(1, long.MaxValue));
                BinaryPrimitives.WriteInt64LittleEndian(header[24..], tableOffset + tableBytes.Length);
                BinaryPrimitives.WriteInt64LittleEndian(header[32..], tableOffset);
                BinaryPrimitives.WriteInt64LittleEndian(header[40..], tableBytes.Length);
                BinaryPrimitives.WriteUInt64LittleEndian(header[48..], Hash(tableBytes));
                BinaryPrimitives.WriteInt32LittleEndian(header[56..], n);
                _out.Position = 0;
                _out.Write(header);
                return n;
            }

            // Writes each game's images together, in table order, sorted by kind, sub-order, region and file order.
            private void WriteImages(int[] ids, long[] offsets, int[] lengths)
            {
                int n = ids.Length, count = _images.Count;
                var starts = new int[n + 1];
                var owner = new int[count];
                for (int i = 0; i < count; i++)
                {
                    int t = Array.BinarySearch(ids, _images[i].Game);
                    owner[i] = t;
                    if (t >= 0) starts[t + 1]++;
                }
                for (int t = 0; t < n; t++) starts[t + 1] += starts[t];
                var grouped = new int[starts[n]];
                var next = (int[])starts.Clone();
                for (int i = 0; i < count; i++) if (owner[i] >= 0) grouped[next[owner[i]]++] = i;
                owner = null!;
                next = null!;

                var regionRanks = _regions.Select(RegionRank).ToArray();
                Comparison<int> byOrder = (a, b) =>
                {
                    ref PendingImage x = ref _images[a];
                    ref PendingImage y = ref _images[b];
                    int c = x.Kind.CompareTo(y.Kind);
                    if (c == 0) c = x.Sub.CompareTo(y.Sub);
                    if (c == 0) c = regionRanks[x.Region].CompareTo(regionRanks[y.Region]);
                    return c != 0 ? c : a.CompareTo(b);
                };
                var entry = new byte[7 + ushort.MaxValue];
                for (int t = 0; t < n; t++)
                {
                    if ((t & 4095) == 0) _cancel.ThrowIfCancellationRequested();
                    long start = _out.Position;
                    offsets[t] = start;
                    var mine = grouped.AsSpan(starts[t], starts[t + 1] - starts[t]);
                    mine.Sort(byOrder);
                    foreach (int i in mine)
                    {
                        ref PendingImage image = ref _images[i];
                        entry[0] = image.Kind;
                        entry[1] = image.Sub;
                        BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(2), image.Region);
                        entry[4] = image.Extension;
                        int size;
                        if (image.Extension == RawName)
                        {
                            int written = Encoding.UTF8.GetBytes(_rawNames[image.Raw], entry.AsSpan(7));
                            BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(5), (ushort)written);
                            size = 7 + written;
                        }
                        else
                        {
                            image.Name.TryWriteBytes(entry.AsSpan(5));
                            size = 21;
                        }
                        _out.Write(entry, 0, size);
                    }
                    lengths[t] = checked((int)(_out.Position - start));
                }
            }
        }

        // A growing list in 64k-item chunks, so a million images never need one huge array or a copy to grow.
        private sealed class ChunkList<T> where T : struct
        {
            private const int Shift = 16, Size = 1 << Shift;
            private readonly List<T[]> _chunks = new();

            public int Count { get; private set; }

            public ref T this[int i] => ref _chunks[i >> Shift][i & (Size - 1)];

            public void Add(in T item)
            {
                if ((Count & (Size - 1)) == 0 && Count >> Shift == _chunks.Count) _chunks.Add(new T[Size]);
                _chunks[Count >> Shift][Count & (Size - 1)] = item;
                Count++;
            }
        }
    }
}
