namespace Scarlett.Services
{
    /// <summary>
    /// What a button shortcut for the touch keyboard does, and when a keyboard asked for with a back paddle held is opened
    /// (<see cref="OnScreenKeyboard.ToggleOnceKeysAreUp"/>). Windows closes the touch keyboard when a hardware key is let
    /// go, and a held paddle is such a key, so the keyboard is opened only once the paddle is up. Nothing shows until then,
    /// so the shortcut pressed again meanwhile keeps the request: it used to take it back, which looked like a shortcut
    /// that didn't work. Free of Windows calls so it can be tested; times are Environment.TickCount64.
    /// </summary>
    internal sealed class KeyboardShortcutWait
    {
        /// <summary>
        /// How long the keys may stay down after the last press before the request is dropped, so a key that never comes up
        /// doesn't open the keyboard out of nowhere much later.
        /// </summary>
        internal const int GiveUpMs = 10_000;
        /// <summary>
        /// How long after the last key came up the keyboard is opened: Windows closes it on that key coming up, and has to
        /// have seen that first.
        /// </summary>
        internal const int SettleMs = 150;

        internal enum PressResult
        {
            /// <summary>Use the keyboard's toggle now: it is up (close it), or no key is held (open it).</summary>
            Toggle,
            /// <summary>A wait starts: ask <see cref="Look"/> until it says otherwise.</summary>
            Wait,
            /// <summary>A wait is already under way and goes on, with its time starting over.</summary>
            StillWaiting,
        }

        internal enum LookResult { Nothing, Open, GiveUp }

        private long _pressedAt;
        private long? _upSince;

        /// <summary>A keyboard was asked for and waits for the keys to come up.</summary>
        internal bool Waiting { get; private set; }

        /// <summary>The shortcut was pressed. <paramref name="showing"/>: the keyboard is up now; <paramref name="keysHeld"/>: a paddle is held.</summary>
        internal PressResult Press(bool showing, bool keysHeld, long now)
        {
            if (showing)
            {
                // Up already, whoever opened it: the press closes it, and nothing is left to open afterwards.
                Waiting = false;
                return PressResult.Toggle;
            }
            if (Waiting)
            {
                _pressedAt = now;
                return PressResult.StillWaiting;
            }
            if (!keysHeld) return PressResult.Toggle;
            Waiting = true;
            _pressedAt = now;
            _upSince = null;
            return PressResult.Wait;
        }

        /// <summary>A look while waiting: whether to open the keyboard now, or to stop waiting.</summary>
        internal LookResult Look(bool keysHeld, long now)
        {
            if (!Waiting) return LookResult.Nothing;
            if (keysHeld)
            {
                _upSince = null;
                if (now - _pressedAt < GiveUpMs) return LookResult.Nothing;
                Waiting = false;
                return LookResult.GiveUp;
            }
            _upSince ??= now;
            if (now - _upSince < SettleMs) return LookResult.Nothing;
            Waiting = false;
            return LookResult.Open;
        }

        /// <summary>Drop the wait (there is nothing to look with).</summary>
        internal void Stop() => Waiting = false;
    }
}
