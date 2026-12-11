using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services
{
    /// <summary>
    /// Which keys the device buttons that hold keys (<see cref="DeviceButtons.HoldsKeys"/>) hold down, and which to send
    /// down or up as they are pressed and let go. A key two held buttons share goes down with the first and up with the
    /// last. Each held button remembers the function, the map context it was pressed in and whether the secondary layer
    /// was held, so a change of the maps can be checked against it (<see cref="Stale(Func{string, string?, bool, DeviceFunction?})"/>). Free of Windows calls so it can be tested; not thread-safe
    /// (<see cref="DeviceButtonKeys"/> locks around it).
    /// </summary>
    internal sealed class DeviceKeyHolds
    {
        private sealed record Held(string Button, DeviceFunction Function, string? Context, bool Layer, ushort[] Keys);

        private readonly List<Held> _held = new();

        /// <summary>Any button holds keys.</summary>
        public bool Any => _held.Count > 0;

        /// <summary>The button holds keys.</summary>
        public bool Holds(string button) => _held.Exists(h => h.Button == button);

        /// <summary>
        /// A button went down with a key or combination: the keys to send down, modifiers first, leaving out those
        /// another held button already holds. Nothing for a function that isn't a key, or a button already holding.
        /// <paramref name="layer"/>: the function is the button's secondary, the layer was held.
        /// </summary>
        public IReadOnlyList<ushort> Press(string button, DeviceFunction function, string? context, bool layer = false)
        {
            if (!function.IsKey || Holds(button)) return Array.Empty<ushort>();
            var keys = KeyCombo.Keys(function.Key).ToArray();
            var down = keys.Where(key => !IsHeld(key)).Distinct().ToList();
            _held.Add(new Held(button, function, context, layer, keys));
            return down;
        }

        /// <summary>A button let go: the keys to send up, in reverse order, leaving out those another held button still holds.</summary>
        public IReadOnlyList<ushort> Release(string button)
        {
            int index = _held.FindIndex(h => h.Button == button);
            if (index < 0) return Array.Empty<ushort>();
            var keys = _held[index].Keys;
            _held.RemoveAt(index);
            return keys.Reverse().Where(key => !IsHeld(key)).Distinct().ToList();
        }

        /// <summary>Every button let go: every held key to send up, the last pressed first.</summary>
        public IReadOnlyList<ushort> ReleaseAll()
        {
            var up = new List<ushort>();
            for (int i = _held.Count - 1; i >= 0; i--)
                foreach (var key in _held[i].Keys.Reverse())
                    if (!up.Contains(key)) up.Add(key);
            _held.Clear();
            return up;
        }

        /// <summary>
        /// The held buttons whose press, looked up again in the context it was pressed in (<paramref name="now"/>: null
        /// for nothing), isn't the function they hold any more: the maps changed under them.
        /// </summary>
        public IReadOnlyList<string> Stale(Func<string, string?, DeviceFunction?> now) => Stale((button, context, _) => now(button, context));

        /// <summary>The same, looked up with the secondary layer as it was held when each button went down.</summary>
        public IReadOnlyList<string> Stale(Func<string, string?, bool, DeviceFunction?> now) =>
            _held.Where(h => now(h.Button, h.Context, h.Layer) != h.Function).Select(h => h.Button).ToList();

        private bool IsHeld(ushort key) => _held.Exists(h => Array.IndexOf(h.Keys, key) >= 0);
    }
}
