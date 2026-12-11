using System;
using System.Collections.Generic;

namespace Scarlett.Services
{
    /// <summary>
    /// Tells a press of a device button from a hold where Scarlett times it in software (a Legion Go's Legion L and R,
    /// and any extra button with a hold: DeviceButtonInfo.Hold), by the button's id in the maps. A button is timed when
    /// it goes down with a hold set in some map (DeviceButtons.HoldSetAnywhere); one that isn't goes at once, on the way
    /// down, and its release is passed on too (keys held with a back button go up with it). A timed button's press goes
    /// when it is let go before <see cref="ControllerTapShortcut.LongPressMs"/>; its hold goes once that time has passed
    /// with the button still down (<see cref="Tick"/>, on every report the controller sends, or at the release if no
    /// report came between), with no press after it. Whether the secondary layer was held is taken on the way down and
    /// carried to the press, which may come later. <see cref="Cancel"/> forgets every timed button without firing
    /// anything, for a controller that went away or silent.
    /// The Xbox Allys' Xbox button has <see cref="ControllerPressOrHold"/>, which is polled and always waits for the
    /// release; this one is fed downs and ups, goes at once where no hold is set, and carries the layer.
    /// The listener's thread only. Free of Windows calls so it can be tested.
    /// </summary>
    internal sealed class DevicePressOrHold
    {
        internal enum Kind
        {
            /// <summary>An untimed button went down: its press, now.</summary>
            Down,
            /// <summary>An untimed button came up.</summary>
            Up,
            /// <summary>A timed button was let go before the hold time: its press, now that it is up.</summary>
            Tap,
            /// <summary>A timed button stayed down past the hold time: its hold, once.</summary>
            Hold,
        }

        /// <param name="Layer">Whether the secondary layer was held as the button went down.</param>
        internal readonly record struct Gesture(string Button, Kind Kind, bool Layer);

        private readonly record struct Down(long At, bool Timed, bool Layer, bool Held);

        private readonly Dictionary<string, Down> _down = new();
        private static readonly IReadOnlyList<Gesture> None = Array.Empty<Gesture>();

        /// <summary>A button went down. <paramref name="timed"/>: it has a hold somewhere, so its press waits.</summary>
        internal Gesture? Press(string button, long now, bool timed, bool layer)
        {
            if (_down.ContainsKey(button)) return null;
            _down[button] = new Down(now, timed, layer, false);
            return timed ? null : new Gesture(button, Kind.Down, layer);
        }

        /// <summary>A button came up: its release, its press (let go in time), its hold (no report came to time it), or nothing.</summary>
        internal Gesture? Release(string button, long now)
        {
            if (!_down.Remove(button, out var down)) return null;
            if (!down.Timed) return new Gesture(button, Kind.Up, down.Layer);
            if (down.Held) return null;
            return new Gesture(button, now - down.At < ControllerTapShortcut.LongPressMs ? Kind.Tap : Kind.Hold, down.Layer);
        }

        /// <summary>The holds that are due now: timed buttons still down for the hold time, each once.</summary>
        internal IReadOnlyList<Gesture> Tick(long now)
        {
            List<Gesture>? due = null;
            foreach (var (button, down) in _down)
                if (down.Timed && !down.Held && now - down.At >= ControllerTapShortcut.LongPressMs)
                    (due ??= new()).Add(new Gesture(button, Kind.Hold, down.Layer));
            if (due == null) return None;
            foreach (var hold in due) _down[hold.Button] = _down[hold.Button] with { Held = true };
            return due;
        }

        /// <summary>
        /// The controller went away or silent: every timed button is forgotten, so neither its press nor its hold goes.
        /// Untimed buttons stay, so their release still comes.
        /// </summary>
        internal void Cancel()
        {
            var timed = new List<string>();
            foreach (var (button, down) in _down)
                if (down.Timed) timed.Add(button);
            foreach (var button in timed) _down.Remove(button);
        }
    }

    /// <summary>
    /// Whether the secondary layer is held by a device's back buttons (a Legion Go's back buttons with the Secondary
    /// function role): any one of them down. The caller says on the way down whether the button counts (it has the role
    /// and obeys its map then); a release always counts, so nothing stays held. The listener's thread only. Free of
    /// Windows calls so it can be tested.
    /// </summary>
    internal sealed class DeviceLayerHold
    {
        private readonly HashSet<string> _down = new();

        /// <summary>A role button is down.</summary>
        internal bool Held => _down.Count > 0;

        /// <summary>A button went down; <paramref name="role"/>: it holds the layer.</summary>
        internal void Press(string button, bool role)
        {
            if (role) _down.Add(button);
        }

        /// <summary>A button came up.</summary>
        internal void Release(string button) => _down.Remove(button);

        /// <summary>Every button let go.</summary>
        internal void Clear() => _down.Clear();
    }
}
