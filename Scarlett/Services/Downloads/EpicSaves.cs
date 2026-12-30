using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Scarlett.Models;

namespace Scarlett.Services.Downloads
{
    /// <summary>
    /// Epic cloud saves through `legendary sync-saves`: down before a game starts, up after it closes. The save folder is
    /// copied aside at both moments. Games without cloud saves are skipped by Legendary itself.
    /// </summary>
    internal static class EpicSaves
    {
        private static readonly TimeSpan BeforeLaunchLimit = TimeSpan.FromSeconds(45);
        private static readonly TimeSpan StartLimit = TimeSpan.FromMinutes(10);
        private static readonly TimeSpan Look = TimeSpan.FromSeconds(5);
        private const long CopyLimit = 500L << 20;
        private static readonly ConcurrentDictionary<string, CancellationTokenSource> Watches = new();
        private static readonly SemaphoreSlim Gate = new(1, 1);

        private static string BackupRoot => Path.Combine(ApplicationData.Current.LocalFolder.Path, "save-backups");

        /// <summary>
        /// Copies the save aside and brings down a newer cloud save. False when that didn't work: the game still starts,
        /// but nothing is sent up afterwards, so a cloud save that wasn't read is never covered by an older one.
        /// </summary>
        public static async Task<bool> BeforeLaunchAsync(Game game)
        {
            if (Watches.TryRemove(game.Key, out var old)) old.Cancel();
            using var limit = new CancellationTokenSource(BeforeLaunchLimit);
            try
            {
                await Gate.WaitAsync(limit.Token);
                try
                {
                    // With both directions off, Legendary only works out the save folder and notes it.
                    if (!await SyncAsync(game, "--skip-upload --skip-download", limit.Token)) return false;
                    var folder = EpicSaveRules.SavePath(Legendary.ReadInstalledJson(), game.SourceId);
                    if (folder == null) return false; // no cloud saves for this game
                    if (!Backup(game.SourceId, folder)) return false; // never written over without a copy
                    return await SyncAsync(game, "--skip-upload", limit.Token);
                }
                finally { Gate.Release(); }
            }
            catch (OperationCanceledException) { DebugLogger.Log($"[EpicSaves] {game.Name}: took too long, starting without it"); }
            catch (Exception ex) { DebugLogger.Log($"[EpicSaves] {game.Name}: {ex.GetType().Name}: {ex.Message}"); }
            return false;
        }

        /// <summary>Waits for the game to start and close, then copies the save aside and sends it up.</summary>
        public static void WatchForExit(Game game, bool upload)
        {
            if (game.InstallDir is not { Length: > 0 } folder) return;
            var watch = new CancellationTokenSource();
            Watches[game.Key] = watch;
            _ = Task.Run(async () =>
            {
                try
                {
                    var waited = Stopwatch.StartNew();
                    while (!Runs(folder))
                    {
                        if (waited.Elapsed > StartLimit) { DebugLogger.Log($"[EpicSaves] {game.Name}: never seen running"); return; }
                        await Task.Delay(Look, watch.Token);
                    }
                    // Three looks without it: a game that restarts itself isn't over.
                    for (int gone = 0; gone < 3; gone = Runs(folder) ? 0 : gone + 1)
                        await Task.Delay(Look, watch.Token);
                    await Gate.WaitAsync(watch.Token);
                    try
                    {
                        var saves = EpicSaveRules.SavePath(Legendary.ReadInstalledJson(), game.SourceId);
                        if (saves == null) return;
                        Backup(game.SourceId, saves);
                        if (upload) await SyncAsync(game, "--skip-download", watch.Token);
                    }
                    finally { Gate.Release(); }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { DebugLogger.Log($"[EpicSaves] {game.Name} after play: {ex.GetType().Name}: {ex.Message}"); }
            });
        }

        private static async Task<bool> SyncAsync(Game game, string direction, CancellationToken ct)
        {
            // AppName comes from the Epic manifest: a single argument, never an option of Legendary's.
            var app = game.SourceId;
            if (app.Length == 0 || app[0] == '-' || !System.Linq.Enumerable.All(app, c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
                return false;
            var (code, output) = await Legendary.RunAsync($"-y sync-saves {app} {direction} --accept-path", ct);
            DebugLogger.Log($"[EpicSaves] {game.Name}: sync-saves {direction} exit {code}{(code == 0 ? "" : ": " + output.Trim())}");
            return code == 0;
        }

        /// <summary>Copies the save folder into save-backups. True when there is a copy, or nothing to lose.</summary>
        private static bool Backup(string app, string folder)
        {
            try
            {
                if (!Directory.Exists(folder)) return true;
                var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
                var files = new DirectoryInfo(folder).GetFiles("*", options);
                if (files.Length == 0) return true;
                long size = 0;
                foreach (var file in files) size += file.Length;
                if (size > CopyLimit) { DebugLogger.Log($"[EpicSaves] {app}: save folder too large to copy"); return false; }
                var game = Path.Combine(BackupRoot, app);
                var copy = Path.Combine(game, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture));
                foreach (var file in files)
                {
                    var target = Path.Combine(copy, Path.GetRelativePath(folder, file.FullName));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    file.CopyTo(target);
                }
                foreach (var old in EpicSaveRules.Outdated(Directory.GetDirectories(game))) Directory.Delete(old, recursive: true);
                return true;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[EpicSaves] {app}: the save couldn't be copied: {ex.Message}");
                return false;
            }
        }

        private static bool Runs(string folder)
        {
            bool found = false;
            foreach (var process in Process.GetProcesses())
            {
                using (process)
                {
                    if (!found && PathOf((uint)process.Id) is string path && EpicSaveRules.IsInside(path, folder)) found = true;
                }
            }
            return found;
        }

        private static string? PathOf(uint pid)
        {
            var handle = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
            if (handle == IntPtr.Zero) return null;
            try
            {
                var path = new StringBuilder(1024);
                int length = path.Capacity;
                return QueryFullProcessImageName(handle, 0, path, ref length) ? path.ToString() : null;
            }
            finally { CloseHandle(handle); }
        }

        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    }
}
