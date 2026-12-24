using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services.Downloads
{
    public enum DownloadState { Queued, WaitingForGame, Starting, Downloading, Installing, Paused, Done, Failed, Canceled }

    /// <summary>What the queue's rules need to know of a download (<see cref="DownloadQueue"/>).</summary>
    /// <param name="Started">Its installer has been started: it is past waiting its turn.</param>
    /// <param name="Held">Pause all left it where it was in the queue: it doesn't start until the player sets the queue going again.</param>
    /// <param name="CanPause">Its store lets Scarlett pause it (Steam doesn't).</param>
    /// <param name="InTurn">Paused, but Resume all was chosen: it goes on when its turn comes.</param>
    /// <param name="Waits">
    /// An update that has started but not begun: it waits for its game to close, and then in the queue like the others, but
    /// takes its turn by itself (<see cref="DownloadQueue.MayTakeTurn"/>).
    /// </param>
    internal readonly record struct QueueEntry(DownloadState State, bool Started, bool Held, bool CanPause, bool InTurn = false, bool Waits = false);

    /// <summary>The download queue's decisions, kept free of WinUI and the stores so they can be tested on their own.</summary>
    internal static class DownloadQueue
    {
        /// <summary>
        /// The download to start, or to resume when it is paused, by its place in the queue; -1 while one is running or
        /// none may start. Several can be paused at once (Download now pauses the current one): after Resume all they go
        /// on one after the other, not together.
        /// </summary>
        public static int Next(IReadOnlyList<QueueEntry> jobs)
        {
            if (jobs.Any(j => Running(j.State))) return -1;
            for (int i = 0; i < jobs.Count; i++)
                if (Coming(jobs[i])) return i;
            return -1;
        }

        /// <summary>
        /// Whether an update that takes its turn by itself may do so now: it has the turn already, or nothing runs and it is
        /// the next. The queue keeps the turn free for it meanwhile.
        /// </summary>
        public static bool MayTakeTurn(IReadOnlyList<QueueEntry> jobs, int job) => !jobs[job].Held
            && !jobs.Where((_, i) => i != job).Any(j => Running(j.State))
            && (Running(jobs[job].State) || Next(jobs) == job);

        /// <summary>
        /// The download that goes on after the running one; with everything paused, the one Resume all begins with. -1 for none.
        /// </summary>
        public static int Front(IReadOnlyList<QueueEntry> jobs)
        {
            bool moves = Moves(jobs);
            for (int i = 0; i < jobs.Count; i++)
                if (moves ? Coming(jobs[i]) : Waiting(jobs[i]) || jobs[i].State == DownloadState.Paused) return i;
            return -1;
        }

        /// <summary>It waits its turn and is the next to have it.</summary>
        public static bool IsNext(IReadOnlyList<QueueEntry> jobs, int job) => WaitsItsTurn(jobs[job]) && Front(jobs) == job;

        /// <summary>It waits its turn behind another, or is held while the rest goes on: "Download first" would change that.</summary>
        public static bool CanGoFirst(IReadOnlyList<QueueEntry> jobs, int job) => WaitsItsTurn(jobs[job]) && Front(jobs) != job;

        /// <summary>
        /// Where "Download first" puts a waiting download: its new place once it is taken out of the list, before all others
        /// that wait. LetGo: it is held while the queue goes on, and would be passed over; so the held ones are let go, as
        /// Download now and Resume do. With everything paused they stay held: nothing starts until the player says so.
        /// </summary>
        public static (int Place, bool LetGo) PutFirst(IReadOnlyList<QueueEntry> jobs, int job)
        {
            var others = jobs.Where((_, i) => i != job).ToList();
            bool moves = Moves(jobs);
            int place = others.FindIndex(j => WaitsItsTurn(j) || !moves && j.State == DownloadState.Paused);
            return (place < 0 ? job : Math.Min(place, job), moves && jobs[job].Held);
        }

        /// <summary>Something runs, or starts by itself when its turn comes.</summary>
        private static bool Moves(IReadOnlyList<QueueEntry> jobs) => jobs.Any(j => Running(j.State) || Coming(j));

        /// <summary>
        /// Whether "Pause all / Resume all" resumes: something is paused or held, and nothing is left that it could pause.
        /// A Steam download that can't be paused doesn't count, or the rest could never be resumed while it runs.
        /// </summary>
        public static bool ResumesAll(IReadOnlyList<QueueEntry> jobs) =>
            jobs.Any(j => j.State == DownloadState.Paused || (Waiting(j) || WaitsAgain(j)) && j.Held)
            && !PausesAny(jobs);

        /// <summary>Whether Pause all has anything to pause, or to hold in the queue.</summary>
        public static bool PausesAny(IReadOnlyList<QueueEntry> jobs) =>
            jobs.Any(j => Coming(j) || WaitsAgain(j) && !j.Held || CanStop(j));

        /// <summary>
        /// Whether a paused download that is resumed waits its turn, as only one runs at a time. The player's choice pauses
        /// the running one instead, where that can be done (not Steam's, nor one that is installing). After sleep nothing
        /// is interrupted.
        /// </summary>
        public static bool WaitsWhenResumed(IReadOnlyList<QueueEntry> jobs, int job, bool byPlayer) =>
            jobs.Where((_, i) => i != job).Any(j => Running(j.State) && !(byPlayer && CanStop(j)));

        /// <summary>
        /// The download's state as the sleep flow should count it: one held by Pause all is paused, not work to stay
        /// awake for. Nothing would ever finish it, so download mode would keep the device up until the battery ran out.
        /// One that Resume all lets go on in its turn is queued.
        /// </summary>
        public static DownloadState WorkState(QueueEntry job) =>
            Coming(job) ? DownloadState.Queued : Waiting(job) || WaitsAgain(job) && job.Held ? DownloadState.Paused : job.State;

        /// <summary>The Downloads page's order: what is running first (the large card), then the queue as it stands.</summary>
        public static List<T> Listed<T>(IEnumerable<T> jobs, Func<T, DownloadState> state) =>
            jobs.OrderBy(j => Running(state(j)) ? 0 : 1).ToList();

        private static bool Running(DownloadState state) => state is DownloadState.Starting or DownloadState.Downloading or DownloadState.Installing;

        private static bool CanStop(QueueEntry job) => job.CanPause && job.State is (DownloadState.Downloading or DownloadState.Starting);

        /// <summary>Starts, or goes on, by itself when its turn comes.</summary>
        private static bool Coming(QueueEntry job) => Waiting(job) ? !job.Held : job.State == DownloadState.Paused && job.InTurn;

        /// <summary>Not gone to its store yet, or paused until its turn comes: the queue decides when it goes.</summary>
        private static bool WaitsItsTurn(QueueEntry job) => Waiting(job) || Coming(job);

        /// <summary>
        /// An update that waits though it has started (<see cref="QueueEntry.Waits"/>), for its game or for its turn: Pause all
        /// holds it as it does the queued ones.
        /// </summary>
        private static bool WaitsAgain(QueueEntry job) =>
            job.Started && job.Waits && job.State is (DownloadState.Queued or DownloadState.WaitingForGame);

        /// <summary>In the queue, and not at its store yet. An update that waits for its game to close isn't: the others go on without it.</summary>
        public static bool Waiting(QueueEntry job) => job.State == DownloadState.Queued && (!job.Started || job.Waits);
    }
}
