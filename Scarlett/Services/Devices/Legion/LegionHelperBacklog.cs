using System;
using System.Collections.Generic;

namespace Scarlett.Services.Devices
{
    /// <summary>What <see cref="LegionHelperBacklog.Decide"/> says to do with a request.</summary>
    internal enum LegionSendDecision
    {
        Send,
        /// <summary>A poll skipped while an earlier request is unanswered: the first since the helper last caught up (log it).</summary>
        SkipFirst,
        /// <summary>A poll skipped again: already logged.</summary>
        Skip,
    }

    /// <summary>
    /// The requests sent to the Legion helper and not answered yet, including those whose caller stopped waiting. The
    /// helper reads one line at a time and answers in order, so a request that timed out is still in its pipe and is
    /// answered late; a poll sent behind it would only pile up (seen on a Go 2: a game at 7 W starved the helper, and a
    /// "watts" waited behind minutes of stale "sensors" and "state"). So while anything is unanswered, polls (reads whose
    /// value is only shown or compared later) are skipped; writes always go. Pure, for the tests.
    /// </summary>
    internal sealed class LegionHelperBacklog
    {
        /// <summary>How long a poll is waited for.</summary>
        internal const int PollTimeoutMs = 4000;
        /// <summary>How long a write is waited for: longer, it is what the user asked for.</summary>
        internal const int WriteTimeoutMs = 8000;

        private readonly object _gate = new();
        /// <summary>Unanswered request ids, in the order they were sent.</summary>
        private readonly List<int> _unanswered = new();
        private bool _timedOut, _skipLogged;

        /// <summary>A read whose answer is only shown or compared later: one word, no value.</summary>
        internal static bool IsPoll(string command) =>
            command is "state" or "sensors" or "caps" or "fanget" or "version" or "mode";

        internal static int TimeoutFor(string command) => IsPoll(command) ? PollTimeoutMs : WriteTimeoutMs;

        /// <summary>Requests sent and not answered yet.</summary>
        internal int Unanswered { get { lock (_gate) return _unanswered.Count; } }

        /// <summary>Whether to send <paramref name="command"/> now.</summary>
        internal LegionSendDecision Decide(string command)
        {
            lock (_gate)
            {
                if (_unanswered.Count == 0 || !IsPoll(command)) return LegionSendDecision.Send;
                if (_skipLogged) return LegionSendDecision.Skip;
                _skipLogged = true;
                return LegionSendDecision.SkipFirst;
            }
        }

        /// <summary>A request is about to be written (before it is, so an answer can't arrive first).</summary>
        internal void Sent(int id)
        {
            lock (_gate) _unanswered.Add(id);
        }

        /// <summary>The caller stopped waiting for <paramref name="id"/>; it stays unanswered until the helper answers it.</summary>
        internal void TimedOut(int id)
        {
            lock (_gate) if (_unanswered.Contains(id)) _timedOut = true;
        }

        /// <summary>
        /// The helper answered <paramref name="id"/>, late or not. It answers in order, so everything sent before it is
        /// settled too. True when that cleared a backlog left by a timeout: the helper caught up.
        /// </summary>
        internal bool Answered(int id)
        {
            lock (_gate)
            {
                int at = _unanswered.IndexOf(id);
                if (at < 0) return false;
                _unanswered.RemoveRange(0, at + 1);
                if (_unanswered.Count > 0 || !_timedOut) return false;
                _timedOut = false;
                _skipLogged = false;
                return true;
            }
        }

        /// <summary>The connection ended: nothing on it will be answered.</summary>
        internal void Dropped()
        {
            lock (_gate)
            {
                _unanswered.Clear();
                _timedOut = false;
                _skipLogged = false;
            }
        }
    }

    /// <summary>
    /// The power limit last sent to the Legion's firmware that got no answer: sent once more when the helper answers again,
    /// so a limit asked for while it was starved is applied in the end. Only the latest limit counts. Pure, for the tests.
    /// </summary>
    internal sealed class LegionUnconfirmedLimit
    {
        private readonly object _gate = new();
        private int? _watts;

        /// <summary>A limit was sent; <paramref name="answered"/> when the helper answered it (taken or refused).</summary>
        internal void Sent(int watts, bool answered)
        {
            lock (_gate) _watts = answered ? null : watts;
        }

        /// <summary>The limit to send again, once: null when the last one was answered or was already taken.</summary>
        internal int? Take()
        {
            lock (_gate)
            {
                var watts = _watts;
                _watts = null;
                return watts;
            }
        }

        /// <summary>No limit is wanted any more (power given back).</summary>
        internal void Forget()
        {
            lock (_gate) _watts = null;
        }
    }
}
