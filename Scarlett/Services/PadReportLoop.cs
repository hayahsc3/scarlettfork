using System;
using System.Collections.Generic;

namespace Scarlett.Services
{
    /// <summary>What DualSenseInput's listener thread waits on and reads from: its message queue and a timer.</summary>
    internal interface IPadReportQueue
    {
        /// <summary>Wait for a message, however long that takes, and handle it. False when the listener is to end.</summary>
        bool HandleNext();

        /// <summary>Handle every message already waiting, without waiting for more. False when the listener is to end.</summary>
        bool HandleWaiting();

        /// <summary>Let reports collect for <see cref="PadRest.WaitMs"/>. How long that took, in milliseconds; negative when it can't.</summary>
        double Collect();

        /// <summary>Environment.TickCount64.</summary>
        long Now { get; }
    }

    /// <summary>
    /// The listener's loop. Many controllers go on reporting while they lie still, hundreds of times a second, and waking
    /// the thread for each report costs more than reading it. So while every controller is at rest (<see cref="PadRest"/>) the
    /// reports of about 4 ms are left to collect and then all read, in order. In use, each is read as it comes. A
    /// controller that sends nothing costs nothing: the thread then waits for the next message. Free of Windows calls, so
    /// the tests can check it.
    /// </summary>
    internal static class PadReportLoop
    {
        public static void Run(IPadReportQueue queue, PadRest rest)
        {
            while (queue.HandleNext())
            {
                // What came with that message, before any wait: nothing waits longer than one.
                if (!rest.MayCollect(queue.Now)) continue;
                if (!queue.HandleWaiting()) return;
                while (rest.MayCollect(queue.Now))
                {
                    long reports = rest.Reports;
                    double took = queue.Collect();
                    if (!queue.HandleWaiting()) return;
                    rest.Collected(took, rest.Reports - reports, queue.Now);
                    if (rest.Reports == reports) break; // silent: wait for a message instead
                }
            }
        }
    }

    /// <summary>What a report says about its controller being in use.</summary>
    internal enum PadUse
    {
        /// <summary>It lies still, or nobody reads it.</summary>
        No,
        /// <summary>Not all of the report was read.</summary>
        Maybe,
        Yes,
    }

    /// <summary>
    /// Whether the controllers' reports may collect for a moment before they are read: only while no controller's last
    /// report shows it in use, and none has for a while. So only the first press after a pause can come later, by one wait.
    /// (While nobody reads a controller's reports, it counts as at rest.) Given up for a while when the waits don't help:
    /// they come back late, or the controller reports too seldom for a wait to collect anything. One thread.
    /// </summary>
    internal sealed class PadRest
    {
        internal const int WaitMs = 4;
        /// <summary>At rest: not in use for this long. Longer than the pauses inside a double press or a combination.</summary>
        internal const long RestAfterMs = 1000;
        /// <summary>A wait this long came back late. More than about one in a hundred, and the waits are given up.</summary>
        internal const double LateMs = 8;
        private const int LatePoints = 100, TooLate = 3 * LatePoints;
        /// <summary>This many waits in a row that collected one report or none: one wake for each costs less.</summary>
        internal const int ThinInARow = 8;
        internal const long GiveUpForMs = 60_000;
        /// <summary>Longer than any wait: the device slept meanwhile.</summary>
        private const double SleptMs = 1000;

        private readonly HashSet<IntPtr> _inUse = new();
        private long _usedAt, _notBefore;
        private int _late, _thin;

        public PadRest(long now) => _usedAt = now;

        /// <summary>Messages with reports heard so far, from every controller.</summary>
        public long Reports { get; private set; }

        /// <summary>For the log: waits, their time in all, the longest, and how often they were given up.</summary>
        public int Waits { get; private set; }
        public double WaitedMs { get; private set; }
        public double LongestMs { get; private set; }
        public int GivenUp { get; private set; }

        /// <summary>A controller's report was read. In use counts until its next report, which may only come when something changes.</summary>
        public void Heard(IntPtr device, PadUse use, long now)
        {
            Reports++;
            // The first report after it was let go still counts as use.
            bool was = _inUse.Remove(device);
            if (use == PadUse.Yes) _inUse.Add(device);
            // Maybe in use holds the waits off for a second only: the controller may send nothing more.
            if (use != PadUse.No || was) _usedAt = now;
        }

        /// <summary>A controller came or went: read every report as it comes for a while.</summary>
        public void Changed(IntPtr device, long now)
        {
            _inUse.Remove(device);
            _usedAt = now;
        }

        public bool MayCollect(long now) => _inUse.Count == 0 && now - _usedAt >= RestAfterMs && now >= _notBefore;

        /// <summary>A wait ended after <paramref name="ms"/> and collected so many reports; negative: there is no timer to wait with.</summary>
        public void Collected(double ms, long reports, long now)
        {
            if (ms < 0)
            {
                _notBefore = long.MaxValue;
                GivenUp++;
                return;
            }
            if (ms < SleptMs)
            {
                Waits++;
                WaitedMs += ms;
                LongestMs = Math.Max(LongestMs, ms);
            }
            _late = ms >= LateMs ? _late + LatePoints : Math.Max(0, _late - 1);
            _thin = reports <= 1 ? _thin + 1 : 0;
            if (_late < TooLate && _thin < ThinInARow) return;
            _late = _thin = 0;
            GivenUp++;
            _notBefore = now + GiveUpForMs;
        }

        /// <summary>The counts were written to the log: start them again.</summary>
        public void ResetCounts()
        {
            Waits = GivenUp = 0;
            WaitedMs = LongestMs = 0;
        }
    }
}
