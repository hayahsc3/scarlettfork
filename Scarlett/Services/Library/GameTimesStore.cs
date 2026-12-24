using Scarlett.Extensions;
using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// The times file on this device (docs/time-to-beat.md): the copy saved, and at most once a day a look for a newer one
    /// beside the theme catalogue. Everybody asks for the same file, so nobody learns which games a player has. Until the
    /// file is published there is nothing to show, and the page, Settings and Game details say nothing about times. Work
    /// happens on the thread pool; nothing throws. No XAML or WinRT: linked into the tests.
    /// </summary>
    internal sealed class GameTimesStore
    {
        internal const string Url = CatalogueRules.Origin + "v1/time-to-beat.json";
        internal const string FileName = "time-to-beat.json", NextFile = "ask-again.txt";
        internal const long MaxBytes = 8 * 1024 * 1024;

        internal static readonly TimeSpan AskEvery = TimeSpan.FromDays(1);
        /// <summary>After no answer (no connection, or the file isn't published) it is asked for again sooner, but not at once.</summary>
        internal static readonly TimeSpan AskAgain = TimeSpan.FromHours(6);

        private readonly string _folder;
        private readonly ICatalogueTransport _transport;
        private readonly Func<DateTimeOffset> _now;
        private readonly Func<bool> _metered;
        private readonly SemaphoreSlim _asking = new(1, 1);
        private readonly object _gate = new();
        private Task? _loading;
        private volatile GameTimesFile? _file;

        /// <param name="metered">The connection is paid by use: the file, up to 8 MB, waits for another one.</param>
        public GameTimesStore(string folder, ICatalogueTransport transport, Func<DateTimeOffset>? now = null, Func<bool>? metered = null)
        {
            _folder = folder;
            _transport = transport;
            _now = now ?? (() => DateTimeOffset.UtcNow);
            _metered = metered ?? (() => false);
        }

        /// <summary>The file in use was read or replaced. Raised on a thread pool thread.</summary>
        public event Action? Changed;

        /// <summary>There are times to show: a file is here and has games in it.</summary>
        public bool Available => _file is { Count: > 0 };

        /// <summary>A game's times, or null; also while the saved file is still being read (then <see cref="Changed"/> follows).</summary>
        public GameTimes? Find(GameTimesQuery query) => _file?.Find(query);

        /// <summary>Reads the saved file, once.</summary>
        public Task LoadAsync()
        {
            lock (_gate) return _loading ??= Task.Run(Load);
        }

        private void Load()
        {
            try
            {
                string path = Path.Combine(_folder, FileName);
                if (!File.Exists(path) || GameTimesFile.Parse(File.ReadAllBytes(path)) is not { } file) return;
                _file = file;
                DebugLogger.Log($"[Times] {file.Count} games");
            }
            catch (Exception ex) { DebugLogger.Log($"[Times] the saved file can't be read: {ex.GetType().Name}"); return; }
            Changed?.Invoke();
        }

        /// <summary>
        /// Asks for the file unless one came in the last day (<see cref="AskEvery"/>), or none came in the last hours
        /// (<see cref="AskAgain"/>). Not on a metered connection: then the next call looks again.
        /// </summary>
        public Task RefreshAsync() => Task.Run(async () =>
        {
            await LoadAsync().ConfigureAwait(false);
            if (!await _asking.WaitAsync(0).ConfigureAwait(false)) return;
            try
            {
                var now = _now();
                string nextFile = Path.Combine(_folder, NextFile);
                // A time further off than is ever set is a clock that was wrong; without a file to show, the shorter wait holds.
                if (File.Exists(nextFile) && DateTimeOffset.TryParse(File.ReadAllText(nextFile), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var next)
                    && now < next && next - now <= (_file == null ? AskAgain : AskEvery)) return;
                if (_metered()) return;
                Directory.CreateDirectory(_folder);
                void AskIn(TimeSpan wait) => File.WriteAllText(nextFile, (now + wait).ToString("O", CultureInfo.InvariantCulture));
                AskIn(AskAgain); // until all of it has worked

                var bytes = await _transport.GetAsync(Url, MaxBytes, CancellationToken.None).ConfigureAwait(false);
                if (bytes == null) return;
                if (GameTimesFile.Parse(bytes) is not { } file) { AskIn(AskEvery); DebugLogger.Log("[Times] the file fetched isn't one this Scarlett reads; kept the saved one"); return; }
                string path = Path.Combine(_folder, FileName), temporary = path + ".tmp";
                File.WriteAllBytes(temporary, bytes);
                File.Move(temporary, path, overwrite: true);
                _file = file;
                AskIn(AskEvery);
                DebugLogger.Log($"[Times] fetched, {file.Count} games");
            }
            catch (Exception ex) { DebugLogger.Log($"[Times] not refreshed: {ex.GetType().Name}"); return; }
            finally { _asking.Release(); }
            Changed?.Invoke();
        });
    }
}
