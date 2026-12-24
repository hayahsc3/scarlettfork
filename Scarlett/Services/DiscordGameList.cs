using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;

namespace Scarlett.Services
{
    /// <summary>
    /// Discord's public list of the games it recognises by itself (<see cref="DiscordDetectableGames"/>), as Scarlett keeps
    /// it: fetched at most once a week, only once the player turned "Show what you play on Discord" on, and saved as a
    /// short copy in the local cache. The request names no account, game or device. A fetch that fails leaves the last
    /// good copy; with none, no game counts as recognised.
    /// </summary>
    internal static class DiscordGameList
    {
        private const string Address = "https://discord.com/api/v9/applications/detectable";
        private static readonly TimeSpan Fresh = TimeSpan.FromDays(7), RetryAfter = TimeSpan.FromHours(6);

        private static readonly SemaphoreSlim Gate = new(1, 1);
        private static DiscordDetectableGames? _games; // under Gate
        private static DateTime _retryAt;              // under Gate

        private static string Folder => ApplicationData.Current.LocalCacheFolder.Path;
        private static string ListFile => Path.Combine(Folder, "discord-games.txt");
        private static string TagFile => Path.Combine(Folder, "discord-games.etag");

        /// <summary>The list, brought up to date first when it is a week old; null when there is none. Off the UI thread.</summary>
        public static async Task<DiscordDetectableGames?> GetAsync(CancellationToken stop)
        {
            await Gate.WaitAsync(stop).ConfigureAwait(false);
            try
            {
                _games ??= ReadCopy();
                bool old = _games == null || DateTime.UtcNow - File.GetLastWriteTimeUtc(ListFile) > Fresh;
                if (old && DateTime.UtcNow >= _retryAt)
                {
                    _retryAt = DateTime.UtcNow + RetryAfter;
                    await FetchAsync(stop).ConfigureAwait(false);
                }
                return _games;
            }
            finally { Gate.Release(); }
        }

        private static DiscordDetectableGames? ReadCopy()
        {
            try
            {
                if (!File.Exists(ListFile)) return null;
                using var from = File.OpenText(ListFile);
                var games = DiscordDetectableGames.Load(from);
                if (games == null) DebugLogger.Log("[Discord] the saved game list is damaged; fetching it again");
                return games;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Discord] the saved game list can't be read: {ex.Message}");
                return null;
            }
        }

        private static async Task FetchAsync(CancellationToken stop)
        {
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("Scarlett-Launcher/1.0");
                using var request = new HttpRequestMessage(HttpMethod.Get, Address);
                if (_games != null && File.Exists(TagFile))
                    request.Headers.TryAddWithoutValidation("If-None-Match", File.ReadAllText(TagFile).Trim());
                using var answer = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop).ConfigureAwait(false);
                if (answer.StatusCode == HttpStatusCode.NotModified)
                {
                    File.SetLastWriteTimeUtc(ListFile, DateTime.UtcNow);
                    DebugLogger.Log("[Discord] game list: unchanged");
                    return;
                }
                answer.EnsureSuccessStatusCode();
                DiscordDetectableGames? games;
                using (var body = await answer.Content.ReadAsStreamAsync(stop).ConfigureAwait(false))
                    games = DiscordDetectableGames.Parse(body);
                if (games == null)
                {
                    DebugLogger.Log("[Discord] game list: not in the form expected; keeping the last one");
                    return;
                }
                // The tag goes first and comes back last, so it never stands beside a list it doesn't belong to.
                File.Delete(TagFile);
                var writing = ListFile + ".new";
                using (var to = File.CreateText(writing)) games.Save(to);
                File.Move(writing, ListFile, overwrite: true);
                if (answer.Headers.ETag is { } tag) File.WriteAllText(TagFile, tag.ToString());
                _games = games;
                DebugLogger.Log($"[Discord] game list: {games.Count} programs");
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Discord] game list not fetched: {ex.Message}");
            }
        }
    }
}
