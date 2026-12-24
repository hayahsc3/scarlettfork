#if DEBUG
using Scarlett.Services.Downloads;
using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Updates
{
    /// <summary>
    /// Development only, Debug builds: a file named dev-game-updates in LocalState stands in for the stores' updates, to look
    /// at them without an account or a real update. A line for each: a game's key, "waiting", "cutoff", "working" or
    /// "optional" (the game starts without it), and the bytes to download ("steam:1245620 waiting 2400000000"). Nothing is
    /// asked, downloaded or installed then: Update only runs a bar. Read at every look.
    /// </summary>
    internal static partial class GameUpdates
    {
        /// <summary>The pretended updates already installed since the start.</summary>
        private static readonly HashSet<string> PretendDone = new();

        private static string PretendFile => Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "dev-game-updates");

        internal static bool Pretending => File.Exists(PretendFile);

        private static Dictionary<string, GameUpdate> Pretended()
        {
            var updates = new Dictionary<string, GameUpdate>();
            var games = LibraryService.Games.Concat(LibraryService.Apps).ToDictionary(g => g.Key);
            foreach (string line in File.ReadAllLines(PretendFile))
            {
                var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (words.Length < 2 || PretendDone.Contains(words[0]) || !games.TryGetValue(words[0], out var game)) continue;
                long bytes = words.Length > 2 && long.TryParse(words[2], out long size) ? size : 0;
                updates[game.Key] = new(game.Key, game.Source, "1", "2", bytes, words[1] != "optional", words[1] switch
                {
                    "cutoff" => GameUpdatePhase.Interrupted, "working" => GameUpdatePhase.Working, _ => GameUpdatePhase.Waiting,
                });
            }
            return updates;
        }

        /// <summary>A bar that fills in two minutes.</summary>
        internal sealed class PretendInstaller(string key) : IInstaller
        {
            private bool _paused;
            public bool CanPause => true;

            public async Task RunAsync(DownloadJob job, Action report, CancellationToken ct)
            {
                job.BytesTotal = 2_400_000_000;
                while (job.Progress < 1)
                {
                    await Task.Delay(1000, ct);
                    if (_paused) continue;
                    job.State = DownloadState.Downloading;
                    job.Progress = Math.Min(1, job.Progress + 1 / 120.0);
                    job.BytesDone = (long)(job.BytesTotal * job.Progress);
                    job.BytesPerSecond = 20_000_000;
                    report();
                }
                PretendDone.Add(key);
            }

            public void Pause(DownloadJob job) => _paused = true;
            public void Resume(DownloadJob job) => _paused = false;
            public void Cancel(DownloadJob job) { }
        }
    }
}
#endif
