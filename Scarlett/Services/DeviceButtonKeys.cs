using Scarlett.Services.Power;
using System;
using System.Collections.Generic;

namespace Scarlett.Services
{
    /// <summary>
    /// Sends the keys the device buttons hold (<see cref="DeviceKeyHolds"/>) as the mapped keys are sent
    /// (GameSession.SetMappedKey), and makes sure none stays down: a key goes up when its button is let go (AllyButtons
    /// also reports that when the controller detaches or stops reporting), when Scarlett stops controlling the device,
    /// when the maps change under a held button, when the screen turns off, and when Scarlett closes. Any thread.
    /// </summary>
    internal static class DeviceButtonKeys
    {
        private static readonly object _gate = new();
        private static readonly DeviceKeyHolds _holds = new();
        private static bool _started;

        /// <summary>Once, at start: let go on a loss of control and on a change of the maps.</summary>
        public static void Start()
        {
            if (_started) return;
            _started = true;
            PowerService.ControlChanged += scarlett => { if (!scarlett) ReleaseAll("Scarlett no longer controls the device"); };
            SettingsStore.Changed += ReleaseStale;
        }

        /// <summary>
        /// A button that holds keys went down with this function (a key or combination), in this map context;
        /// <paramref name="layer"/>: the function is its secondary, the secondary layer was held.
        /// </summary>
        public static void Press(string button, DeviceFunction function, string? context, bool layer = false)
        {
            lock (_gate)
            {
                var down = _holds.Press(button, function, context, layer);
                foreach (var key in down) Send(key, down: true);
                DebugLogger.Log($"[Keys] {button} holds {KeyCombo.Keys(function.Key).Count} key(s) ({down.Count} sent down)");
            }
        }

        /// <summary>A button let go: its keys up.</summary>
        public static void Release(string button, string why)
        {
            lock (_gate)
            {
                if (!_holds.Holds(button)) return;
                var up = _holds.Release(button);
                foreach (var key in up) Send(key, down: false);
                DebugLogger.Log($"[Keys] {button} let go ({why}): {up.Count} key(s) up");
            }
        }

        /// <summary>Every held key up.</summary>
        public static void ReleaseAll(string why)
        {
            lock (_gate)
            {
                if (!_holds.Any) return;
                var up = _holds.ReleaseAll();
                foreach (var key in up) Send(key, down: false);
                DebugLogger.Log($"[Keys] device buttons let go ({why}): {up.Count} key(s) up");
            }
        }

        /// <summary>The settings were saved: a held button whose press now does something else lets go.</summary>
        private static void ReleaseStale()
        {
            IReadOnlyList<string> stale;
            lock (_gate)
            {
                if (!_holds.Any) return;
                var family = ControllerMap.DeviceFamily;
                bool quickAccess = ControllerMap.QuickAccessReplacesGameBar;
                var settings = SettingsStore.Data.DeviceButtons;
                stale = _holds.Stale((button, context, layer) => family is { } f
                    ? DeviceButtons.ForPress(settings, f, button, context, layer, quickAccess) : null);
            }
            foreach (var button in stale) Release(button, "its map changed");
        }

        private static void Send(ushort key, bool down)
        {
            try
            {
                if (!GameSession.SetMappedKey(key, down)) DebugLogger.Log($"[Keys] key 0x{key:X2} {(down ? "down" : "up")} NOT SENT (SendInput took nothing)");
            }
            catch (Exception ex) { DebugLogger.Log($"[Keys] key 0x{key:X2} failed: {ex.Message}"); }
        }
    }
}
