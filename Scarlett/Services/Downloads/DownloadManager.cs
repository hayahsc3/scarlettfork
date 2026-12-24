using Microsoft.UI.Dispatching;
using Scarlett.Models;
using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Downloads
{
    /// <summary>One game being downloaded and installed by Scarlett.</summary>
    public sealed class DownloadJob
    {
        public required StoreItem Item { get; init; }
        public string Title => Item.Title;
        public GameSource Source => Item.Source;
        public DownloadState State { get; internal set; } = DownloadState.Queued;
        public double Progress { get; internal set; }          // 0..1
        public long BytesDone { get; internal set; }
        public long BytesTotal { get; internal set; }
        public double BytesPerSecond { get; internal set; }
        /// <summary>
        /// For download mode's power log: what the counter the speed is measured by counts ("steam download bytes",
        /// "steam disk writes"…). It is <see cref="DownloadedBytes"/> when set, else <see cref="BytesDone"/>. Null: no
        /// counter yet, the job's own rate is used.
        /// </summary>
        internal string? BytesKind { get; set; }
        /// <summary>Network bytes, where the store reports them apart from <see cref="BytesDone"/> (Legendary's "Downloaded").</summary>
        internal long? DownloadedBytes { get; set; }
        /// <summary>Bytes decompressed and written to disk, where the store reports them apart (Legendary's "Written", Steam's staged bytes).</summary>
        internal long? WrittenBytes { get; set; }
        /// <summary>Legendary's own speeds in bytes/s: raw download, decompressed, disk write.</summary>
        internal (double Raw, double Decompressed, double DiskWrite)? StoreRates { get; set; }
        public string? Message { get; internal set; }
        /// <summary>Why it failed (only meaningful when Failed): lets the UI say "not enough disk space" without reading Message.</summary>
        public DownloadFailure Failure { get; internal set; }
        /// <summary>While waiting for a game: its name (null when unknown), and whether Quick Resume has it suspended.</summary>
        internal string? WaitingFor { get; set; }
        internal bool WaitingForSuspended { get; set; }
        internal SteamWaitReason WaitReason { get; set; }
        /// <summary>It would start now, with the game left open, if the player signed in to Steam in Scarlett.</summary>
        internal bool NeedsSteamSignIn => State == DownloadState.WaitingForGame && SteamWait.NeedsSignIn(WaitReason);
        /// <summary>The button for that: "Sign in again" when the sign-in has expired, else "Sign in".</summary>
        internal string SteamSignInLabel => L10n.Get(WaitReason == SteamWaitReason.SignInExpired ? "SignInAgain" : "SignIn");
        internal bool Started { get; set; }
        /// <summary>The installed game this updates; null for an install.</summary>
        internal Game? Updates { get; init; }
        /// <summary>One of several started with Update all: one notice says how they went, once the last is through.</summary>
        internal bool Together { get; set; }
        /// <summary>Started by itself (GameUpdates.Automatic): it gives way to a game, and to the downloads the player asks for.</summary>
        internal bool Automatic { get; set; }
        /// <summary>An automatic update paused to give way, not by the player: it goes on by itself.</summary>
        internal bool SetAside { get; set; }
        /// <summary>An automatic update ended to give way: it is started again once it is quiet.</summary>
        internal bool LeftForLater { get; set; }
        /// <summary>The update has begun with the game's files: the game can't be started until it is through.</summary>
        internal bool Begun { get; set; }
        /// <summary>What to tell the player once it is through; null for nothing.</summary>
        internal (string Text, bool Failed)? Notice { get; set; }
        /// <summary>Pause all found it waiting its turn: it doesn't start until the player sets the queue going again.</summary>
        internal bool Held { get; set; }
        /// <summary>Paused, but it goes on when its turn comes: after Resume all, or when Resume on another one took its place.</summary>
        internal bool InTurn { get; set; }
        internal QueueEntry Entry => new(State, Started, Held, CanPause, InTurn, Waits);
        /// <summary>An update that waits for its game or its turn, the queue having let it start.</summary>
        internal bool Waits => Updates != null && Started && !Begun;
        /// <summary>It waits its turn in the queue: Download now can start it.</summary>
        internal bool InLine => DownloadQueue.Waiting(Entry);

        /// <summary>Time left at the current speed, or null when unknown.</summary>
        public TimeSpan? Remaining => BytesPerSecond > 1024 && BytesTotal > BytesDone
            ? TimeSpan.FromSeconds((BytesTotal - BytesDone) / BytesPerSecond) : null;

        public static string Eta(TimeSpan t) =>
            t.TotalHours >= 1 ? L10n.Format("PowerWayLeft0", L10n.Format("PlaytimeHoursMinutes", (int)t.TotalHours, t.Minutes))
            : t.TotalMinutes >= 1 ? L10n.Format("PowerWayLeft0", L10n.Format("PlaytimeMinutes", (int)t.TotalMinutes))
            : L10n.Get("LessThanAMinuteLeft");
        internal CancellationTokenSource Cancel { get; } = new();
        internal IInstaller Installer { get; init; } = null!;

        public bool CanPause => Installer.CanPause;

        public bool Active => State is DownloadState.Queued or DownloadState.WaitingForGame or DownloadState.Starting
                              or DownloadState.Downloading or DownloadState.Installing or DownloadState.Paused;

        /// <summary>"Downloading · 45% · 12.3 MB/s", "Waiting for your game to close"…</summary>
        public string Status => State switch
        {
            DownloadState.Queued => L10n.Get("Queued"),
            DownloadState.WaitingForGame => SteamWait.Status(WaitingFor, WaitingForSuspended, WaitReason, L10n.Get),
            DownloadState.Starting => Message ?? L10n.Get("StartingEllipsis"),
            DownloadState.Downloading => $"{Progress:P0}" + (BytesPerSecond > 0 ? L10n.Format("PerSecond", Size(BytesPerSecond)) : "") + (BytesTotal > 0 ? L10n.Format("OfTotals", Size(BytesDone), Size(BytesTotal)) : ""),
            DownloadState.Installing => L10n.Get("InstallingEllipsis"),
            DownloadState.Paused when InTurn => L10n.Get("Queued"),
            DownloadState.Paused => L10n.Format("PausedProgress", $"{Progress:P0}"),
            DownloadState.Done => L10n.Get("Installed"),
            DownloadState.Failed => L10n.Get("Failed") + (Message != null ? ": " + Message : ""),
            DownloadState.Canceled => L10n.Get("Canceled"),
            _ => State.ToString(),
        };

        public string Badge => State switch
        {
            DownloadState.Downloading or DownloadState.Paused => $"{Progress:P0}",
            DownloadState.WaitingForGame => L10n.Get("DownloadBadgeWaiting"),
            DownloadState.Done => L10n.Get("Installed"),
            DownloadState.Failed => L10n.Get("Failed"),
            _ => State == DownloadState.Installing ? L10n.Get("DownloadBadgeInstalling") : L10n.Get("Queued"),
        };

        public static string Size(double bytes) => DownloadFailures.Size(bytes);
    }

    /// <summary>A store-specific way to install a game.</summary>
    internal interface IInstaller
    {
        Task RunAsync(DownloadJob job, Action report, CancellationToken ct);
        bool CanPause { get; }
        void Pause(DownloadJob job);
        void Resume(DownloadJob job);
        void Cancel(DownloadJob job);
    }

    /// <summary>
    /// Queue of downloads: one runs at a time, the rest wait in order (like the Xbox queue). A Steam download
    /// that's waiting for your game to close doesn't hold up the queue. Installs happen in-app through each store's machinery (Windows Store API,
    /// Steam in the background, Legendary for Epic); you're notified when each one finishes.
    /// </summary>
    public static class DownloadManager
    {
        private static readonly List<DownloadJob> _jobs = new();
        private static DispatcherQueue? _ui;

        public static IReadOnlyList<DownloadJob> Jobs => _jobs;
        public static IEnumerable<DownloadJob> ActiveJobs => _jobs.Where(j => j.Active);

        /// <summary>Raised on the UI thread whenever a job changes.</summary>
        public static event Action? Changed;

        /// <summary>Raised on the UI thread when a download finishes (installed or failed).</summary>
        public static event Action<DownloadJob>? Finished;

        public static void Init(DispatcherQueue ui)
        {
            _ui = ui;
        }

        public static DownloadJob? Find(StoreItem item) =>
            _jobs.LastOrDefault(j => j.Source == item.Source && j.Item.Id == item.Id);

        public static DownloadJob Start(StoreItem item)
        {
            if (Find(item) is DownloadJob existing && existing.Active) return existing;
            return Add(item, item.Source switch
            {
                GameSource.Steam => new SteamInstaller(),
                GameSource.Epic => new EpicInstaller(),
                _ => new XboxInstaller(),
            });
        }

        /// <summary>
        /// Steam downloads that were still waiting for a game to close when Scarlett last closed: back in the list, and
        /// asked for again. Their manifests on the disk are the record (<see cref="SteamInstaller.WaitingInstalls"/>).
        /// </summary>
        internal static async void RestoreSteamWaits()
        {
            try
            {
                foreach (var item in await Task.Run(SteamInstaller.WaitingInstalls))
                {
                    if (Find(item) is { Active: true }) continue;
                    DebugLogger.Log($"[Downloads] {item.Title} was still waiting when Scarlett closed");
                    Add(item, new SteamInstaller(restored: true));
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Downloads] looking for waiting Steam downloads failed: {ex.Message}"); }
        }

        /// <summary>Updates an installed game through its store, once it is closed (<see cref="UpdateInstaller"/>).</summary>
        /// <param name="together">One of several started at once: they share one notice.</param>
        /// <param name="automatic">Nobody asked for it.</param>
        internal static DownloadJob Update(Game game, StoreItem item, bool together, bool automatic = false)
        {
            if (Find(item) is DownloadJob existing && existing.Active) return existing;
            _jobs.RemoveAll(j => !j.Active && j.Updates?.Key == game.Key); // one that failed before
#if DEBUG
            if (Scarlett.Services.Updates.GameUpdates.Pretending)
                return Add(item, new UpdateInstaller(game, new Scarlett.Services.Updates.GameUpdates.PretendInstaller(game.Key)), game, together, automatic);
#endif
            return Add(item, new UpdateInstaller(game, item.Source switch
            {
                GameSource.Steam => new SteamUpdater(),
                GameSource.Epic => new EpicInstaller(),
                _ => new XboxInstaller(updateFamily: game.SourceId),
            }), game, together, automatic);
        }

        /// <summary>
        /// The game is about to be uninstalled: an update of it that hasn't begun is dropped. False when one is at its files.
        /// </summary>
        internal static bool LetGoForUninstall(Game game)
        {
            foreach (var job in _jobs.Where(j => j.Active && j.Updates?.Key == game.Key).ToList())
            {
                if (job.Begun) return false;
                Cancel(job);
            }
            return true;
        }

        /// <summary>An update that waited for its game may begin: it is its turn, and the queue isn't held.</summary>
        internal static bool MayBegin(DownloadJob job) => !_held && _jobs.IndexOf(job) is >= 0 and var at && DownloadQueue.MayTakeTurn(Entries, at);

        private static DownloadJob Add(StoreItem item, IInstaller installer, Game? updates = null, bool together = false, bool automatic = false)
        {
            var job = new DownloadJob { Item = item, Installer = installer, Updates = updates, Together = together, Automatic = automatic };
            // What the player asks for comes before the updates that run by themselves.
            if (!automatic) Scarlett.Services.Updates.GameUpdates.GiveWay();
            _jobs.Add(job);
            DebugLogger.Log($"[Downloads] queued {(updates != null ? "update of " : "")}{item.Source} {item.Id} ({item.Title})");
            Pump();
            Raise();
            return job;
        }

        private static bool _held;

        /// <summary>
        /// Keep queued downloads from starting (Enhanced sleep pauses the queue before the device sleeps, so pausing the
        /// current download doesn't start the next). Releasing it starts the queue moving again.
        /// </summary>
        internal static void HoldQueue(bool held)
        {
            _held = held;
            if (held) return;
            // Awake, perhaps on battery now: whether an automatic update goes on is for GameUpdates to say, not for its turn.
            foreach (var job in _jobs.Where(j => j.Automatic && j.InTurn)) (job.InTurn, job.SetAside) = (false, true);
            Raise();
        }

        /// <summary>Start the next queued job, or go on with one paused before Resume all, if nothing is downloading.</summary>
        private static void Pump()
        {
            if (_held) return;
            int turn = DownloadQueue.Next(_jobs.Select(j => j.Entry).ToList());
            if (turn < 0) return;
            var next = _jobs[turn];
            if (next.State == DownloadState.Paused)
            {
                DebugLogger.Log($"[Downloads] resume {next.Source} {next.Item.Id} ({next.Title})");
                GoOn(next);
                return;
            }
            if (next.Started) return; // an update that waited for its game: it sees within seconds that the turn is its own
            next.Started = true;
            DebugLogger.Log($"[Downloads] start {next.Source} {next.Item.Id} ({next.Title})");
            _ = RunAsync(next);
        }

        /// <summary>The downloads' states as the sleep flow counts them (<see cref="DownloadQueue.WorkState"/>).</summary>
        internal static IEnumerable<DownloadState> WorkStates => _jobs.Select(j => DownloadQueue.WorkState(j.Entry));

        /// <summary>"Pause all / Resume all" resumes when pressed now.</summary>
        public static bool ResumesAll => DownloadQueue.ResumesAll(_jobs.Select(j => j.Entry).ToList());

        /// <summary>
        /// Pause every download that can be paused, and hold the queued ones, so that pausing the current one doesn't
        /// start the next. Kept on each download rather than as sleep's hold (<see cref="HoldQueue"/>): waking lets go of
        /// that one, and a game the player installs afterwards still starts. Steam's downloads go on: Scarlett can't pause
        /// them. False when that left nothing to pause.
        /// </summary>
        public static bool PauseAll()
        {
            bool steamOnly = !DownloadQueue.PausesAny(_jobs.Select(j => j.Entry).ToList()) && _jobs.Any(j => j.Active && !j.CanPause);
            foreach (var job in _jobs)
            {
                job.InTurn = job.SetAside = false;
                if (!job.Started || job.Waits) job.Held = true;
            }
            foreach (var job in _jobs.ToList()) Pause(job);
            Raise();
            return !steamOnly;
        }

        /// <summary>Let the queue move again: the paused downloads go on and the held ones start, one at a time, in their order.</summary>
        public static void ResumeAll()
        {
            LetGo();
            foreach (var job in _jobs)
            {
                Asked(job);
                job.InTurn = job.State == DownloadState.Paused;
            }
            Pump();
            Raise();
        }

        /// <summary>The player set a download going again: the ones Pause all held wait their turn as usual.</summary>
        private static void LetGo()
        {
            foreach (var job in _jobs) job.Held = false;
        }

        /// <summary>The player set this one going: from here on it is theirs, and gives way to nothing.</summary>
        private static void Asked(DownloadJob job) => job.Automatic = job.SetAside = false;

        /// <summary>The same for one the player picked out: how it went is said with its name, not counted with others.</summary>
        private static void AskedForThis(DownloadJob job)
        {
            Asked(job);
            job.Together = false;
        }

        private static List<QueueEntry> Entries => _jobs.Select(j => j.Entry).ToList();

        /// <summary>It is the waiting download that goes on next.</summary>
        public static bool IsNext(DownloadJob job) => _jobs.IndexOf(job) is >= 0 and int at && DownloadQueue.IsNext(Entries, at);

        /// <summary>It waits, and isn't the next: <see cref="DownloadFirst"/> has something to do.</summary>
        public static bool CanGoFirst(DownloadJob job) => _jobs.IndexOf(job) is >= 0 and int at && DownloadQueue.CanGoFirst(Entries, at);

        /// <summary>
        /// Puts a waiting download before the others that wait; the running one goes on (<see cref="StartNow"/> pauses it).
        /// The order is Scarlett's own: a waiting download hasn't been given to its store yet. One the store already has
        /// (Steam waiting for a game to close, for example) is in the store's hands and can't be moved.
        /// </summary>
        public static void DownloadFirst(DownloadJob job)
        {
            if (!CanGoFirst(job)) return;
            int at = _jobs.IndexOf(job);
            var (place, letGo) = DownloadQueue.PutFirst(Entries, at);
            Asked(job);
            if (letGo) LetGo();
            _jobs.RemoveAt(at);
            _jobs.Insert(place, job);
            DebugLogger.Log($"[Downloads] {job.Title} goes first");
            Raise();
        }

        /// <summary>Start a queued download right away: it jumps the queue, and the current download is paused if it can be.</summary>
        public static void StartNow(DownloadJob job)
        {
            if (!job.InLine) return;
            LetGo();
            AskedForThis(job); // also when it is the next already
            DownloadFirst(job);
            Scarlett.Services.Updates.GameUpdates.GiveWay();
            foreach (var running in _jobs.Where(j => j.Started && j.State is DownloadState.Downloading or DownloadState.Starting).ToList())
                if (running != job && running.CanPause) Pause(running); // giving way may have started this one already
            Pump();
            Raise();
        }

        /// <summary>Try a failed download again.</summary>
        public static void Retry(DownloadJob job)
        {
            if (job.State != DownloadState.Failed) return;
            _jobs.Remove(job);
            if (job.Updates is { } game) Update(game, job.Item, together: false);
            else Start(job.Item);
        }

        public static void Remove(DownloadJob job)
        {
            if (job.Active) return;
            _jobs.Remove(job);
            Raise();
        }

        private static async Task RunAsync(DownloadJob job)
        {
            try
            {
                await job.Installer.RunAsync(job, Raise, job.Cancel.Token);
                if (job.State != DownloadState.Canceled && job.State != DownloadState.Failed)
                {
                    job.State = DownloadState.Done;
                    job.Progress = 1;
                }
            }
            catch (OperationCanceledException)
            {
                job.State = DownloadState.Canceled;
            }
            catch (Exception ex)
            {
                job.State = DownloadState.Failed;
                job.Failure = DownloadFailures.Classify(ex);
                job.Message = DownloadFailures.MessageFor(ex);
                DebugLogger.Log($"[Downloads] {job.Title} failed ({job.Failure}): {ex}");
            }
            DebugLogger.Log($"[Downloads] {job.Title}: {job.State}");
            if (job.State is DownloadState.Done or DownloadState.Canceled) _jobs.Remove(job); // finished downloads leave the queue
            Pump();
            Raise();
            if (job.Updates != null) { EndUpdate(job); return; }
            if (job.State is DownloadState.Done or DownloadState.Failed)
                _ui?.TryEnqueue(() =>
                {
                    try { Finished?.Invoke(job); }
                    catch (Exception ex) { DebugLogger.Log($"[CRASH] download finished: {ex}"); }
                });
            if (job.State == DownloadState.Done)
            {
                Notify(L10n.Format("0IsReadyToPlay", job.Title), L10n.Get("InstalledAndAddedToYourLibrary"));
                _ = LibraryService.ForceRefreshAsync();
            }
            else if (job.State == DownloadState.Failed)
                Notify(L10n.Format("0CouldnTBeInstalled", job.Title), job.Message ?? L10n.Get("SomethingWentWrong"));
        }

        private static int _togetherDone, _togetherFailed, _automaticDone;

        /// <summary>An update is through, failed or was cancelled: says so where there is something to say, and looks at the library again.</summary>
        private static void EndUpdate(DownloadJob job)
        {
            Scarlett.Services.Updates.GameUpdates.Ended(job);
            if (job.Automatic && job.State == DownloadState.Failed) _jobs.Remove(job); // it stays in the list of updates
            job.Notice = UpdateNotice(job);
            if (job.Notice is { } notice)
            {
                _ui?.TryEnqueue(() =>
                {
                    try { Finished?.Invoke(job); }
                    catch (Exception ex) { DebugLogger.Log($"[CRASH] update finished: {ex}"); }
                });
                Notify(notice.Text, !job.Together && notice.Failed ? job.Message ?? L10n.Get("SomethingWentWrong") : "");
            }
            if (job.Begun) _ = Scarlett.Services.Updates.GameUpdates.AfterUpdateAsync(job);
        }

        /// <summary>
        /// "X is updated and ready to play", or that it failed. For several started with Update all, one line about all of
        /// them once none is left waiting; one kept back by its open game doesn't hold that up.
        /// </summary>
        private static (string Text, bool Failed)? UpdateNotice(DownloadJob job)
        {
            bool done = job.State == DownloadState.Done, failed = job.State == DownloadState.Failed;
            if (!job.Together)
                return done ? (L10n.Format("0IsUpdatedAndReady", job.Title), false)
                    : failed ? (L10n.Format("0CouldntBeUpdated", job.Title), true) : null;
            // Those that ran by themselves are counted apart from the player's. One of them that failed isn't mentioned: nobody
            // asked for it, the log has it, and it is still in the list.
            if (job.Automatic)
            {
                if (done) _automaticDone++;
                if (_automaticDone == 0 || _jobs.Any(j => j != job && j.Automatic && j.Active && j.State != DownloadState.WaitingForGame)) return null;
                int by = _automaticDone;
                _automaticDone = 0;
                return (by == 1 ? L10n.Get("OneGameWasUpdated") : L10n.Format("0GamesWereUpdated", by), false);
            }
            if (done) _togetherDone++;
            if (failed) _togetherFailed++;
            if (_jobs.Any(j => j != job && j.Together && !j.Automatic && j.Active && j.State != DownloadState.WaitingForGame)) return null;
            var (updated, not) = (_togetherDone, _togetherFailed);
            _togetherDone = _togetherFailed = 0;
            if (updated + not == 0) return null;
            string text = updated == 0 ? "" : updated == 1 ? L10n.Get("OneGameWasUpdated") : L10n.Format("0GamesWereUpdated", updated);
            if (not > 0) text = (text + " " + (not == 1 ? L10n.Get("OneUpdateFailed") : L10n.Format("0UpdatesFailed", not))).Trim();
            return (text, not > 0);
        }

        public static void Pause(DownloadJob job)
        {
            if (!job.Installer.CanPause || job.State is not (DownloadState.Downloading or DownloadState.Starting)) return;
            job.Installer.Pause(job);
            job.InTurn = false;
            job.State = DownloadState.Paused;
            Raise();
        }

        /// <summary>
        /// A paused download goes on. Only one runs at a time: the running one waits its turn meanwhile, and where it can't be
        /// paused this one goes on next, after it.
        /// </summary>
        /// <param name="byPlayer">False when waking resumes what sleep paused: what Pause all held then stays held.</param>
        public static void Resume(DownloadJob job, bool byPlayer = true)
        {
            if (job.State != DownloadState.Paused) return;
            if (!byPlayer && job.Automatic)
            {
                // Only when the charger, the connection and the player still leave it time: GameUpdates looks at that.
                job.SetAside = true;
                Raise();
                return;
            }
            if (byPlayer)
            {
                LetGo();
                AskedForThis(job);
            }
            if (DownloadQueue.WaitsWhenResumed(Entries, _jobs.IndexOf(job), byPlayer))
            {
                job.InTurn = true;
                if (byPlayer) DownloadFirst(job);
            }
            else
            {
                foreach (var running in _jobs.Where(j => j != job && j.State is DownloadState.Downloading or DownloadState.Starting).ToList())
                {
                    Pause(running);
                    running.InTurn = running.State == DownloadState.Paused;
                }
                GoOn(job);
            }
            if (byPlayer) Scarlett.Services.Updates.GameUpdates.GiveWay();
            Raise();
        }

        /// <summary>
        /// The player wants this update finished now (Play asked): it is theirs from here on, so it runs on battery too and
        /// gives way to nothing, whether it is still paused, held or going again by now.
        /// </summary>
        internal static void Continue(DownloadJob job)
        {
            if (!job.Active) return;
            AskedForThis(job);
            if (job.State == DownloadState.Paused) Resume(job);
            else if (job.InLine) StartNow(job);
            else
            {
                if (job.Held) LetGo();
                Pump();
                Raise();
            }
        }

        /// <summary>The player asked for all updates: the ones that run or wait by themselves are theirs from here on.</summary>
        internal static void AskedForAll()
        {
            foreach (var job in _jobs.Where(j => j.Automatic))
            {
                if (job.SetAside) job.InTurn = true;
                Asked(job);
            }
            Pump();
            Raise();
        }

        /// <summary>A paused download goes on when nothing else runs, at once or in its turn.</summary>
        internal static void GoOnInTurn(DownloadJob job)
        {
            if (job.State != DownloadState.Paused) return;
            job.InTurn = true;
            Pump();
            Raise();
        }

        private static void GoOn(DownloadJob job)
        {
            job.InTurn = false;
            job.Installer.Resume(job);
            job.State = DownloadState.Downloading;
        }

        public static void Cancel(DownloadJob job)
        {
            if (!job.Active) return;
            if (!job.Started)
            {
                // One restored after a restart has its manifest on the disk already.
                if (job.Source == GameSource.Steam && job.Updates == null) SteamInstaller.RemoveOurUntouchedStub(job.Item.Id);
                _jobs.Remove(job);
                Raise();
                if (job.Updates != null) EndUpdate(job);
                return;
            }
            job.Installer.Cancel(job);
            job.Cancel.Cancel();
            job.State = DownloadState.Canceled;
            Raise();
        }

        public static void ClearFinished()
        {
            _jobs.RemoveAll(j => !j.Active);
            Raise();
        }

        private static void Raise() => _ui?.TryEnqueue(() =>
        {
            // An error in a dispatcher callback ends the app with nothing in the log: log it and stay up.
            try
            {
                Pump(); // a job that started waiting for a game frees the queue
                Changed?.Invoke();
            }
            catch (Exception ex) { DebugLogger.Log($"[CRASH] download update: {ex}"); }
        });

        /// <summary>A small Windows notification, so you see it even while playing.</summary>
        private static void Notify(string title, string body)
        {
            try
            {
                var xml = new Windows.Data.Xml.Dom.XmlDocument();
                xml.LoadXml("<toast><visual><binding template=\"ToastGeneric\"><text></text><text></text></binding></visual></toast>");
                var texts = xml.GetElementsByTagName("text");
                texts[0].InnerText = title;
                texts[1].InnerText = body;
                Windows.UI.Notifications.ToastNotificationManager.CreateToastNotifier().Show(new Windows.UI.Notifications.ToastNotification(xml));
            }
            catch (Exception ex) { DebugLogger.Log($"[Downloads] notify failed: {ex.Message}"); }
        }
    }
}
