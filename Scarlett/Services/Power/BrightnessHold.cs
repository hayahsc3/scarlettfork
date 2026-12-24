using System;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Power
{
    /// <summary>What <see cref="BrightnessHold"/> needs of the screen and of Windows' power plans (<see cref="PlanBrightness"/> has the real ones).</summary>
    internal interface IPlanBrightnessDevice
    {
        /// <summary>The screen's brightness now (percent), or null when the display doesn't report it.</summary>
        int? Level();
        void SetLevel(int percent);
        /// <summary>Counts every brightness Scarlett sets, so one the player picks meanwhile is told from one that moved by itself.</summary>
        int Changes { get; }
        /// <summary>Download mode has the screen dark: its brightness 0 is not the player's.</summary>
        bool Dark { get; }
        /// <summary>The brightness kept in a plan, plugged in and on battery (percent), or null when it can't be read.</summary>
        (uint Ac, uint Dc)? Stored(Guid plan);
        /// <summary>Keep this brightness in a plan, for both power sources. Whether Windows took it.</summary>
        bool Store(Guid plan, uint percent);
        void Log(string message);
    }

    /// <summary>
    /// One brightness whatever the power plan. A Windows power plan has a display brightness of its own, and Scarlett moves
    /// between Armoury Crate's plans as a game's power limit falls in another mode (AllyPower), so a game could bring back
    /// the brightness last used in its mode. Around such a switch the brightness in use is written into the plan about to
    /// become active, then looked at for two seconds and put back if it moved all the same. Only around Scarlett's own
    /// switches: at any other moment the brightness is the player's and Windows'. Nothing is done while the display
    /// doesn't report its brightness (a monitor on a dock) or download mode has it dark. No UI and no Windows calls in
    /// here: linked into the tests.
    /// </summary>
    internal sealed class BrightnessHold
    {
        /// <summary>Displays round to their own steps: this close (percent) is the same brightness.</summary>
        internal const int Tolerance = 3;

        /// <summary>When the brightness is looked at after a switch, each counted from the one before: two seconds in all.</summary>
        internal static readonly TimeSpan[] Checks =
            { TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(700), TimeSpan.FromMilliseconds(1000) };

        private readonly IPlanBrightnessDevice _device;
        private readonly Func<TimeSpan, Task> _wait;
        private readonly object _gate = new();
        private int _run;
        // The brightness being held after the last switch, and Scarlett's count of changes then; null once its checks ended.
        private (int Level, int Changes)? _held;

        public BrightnessHold(IPlanBrightnessDevice device, Func<TimeSpan, Task>? wait = null)
        {
            _device = device;
            _wait = wait ?? Task.Delay;
        }

        /// <summary>
        /// Makes <paramref name="plan"/> active through <paramref name="activate"/>, keeping the brightness. Always
        /// activates, once. Reading the brightness blocks (WMI): off the UI thread. The task is the looks afterwards; the
        /// caller needn't wait for it.
        /// </summary>
        public Task Keep(Guid plan, Action activate)
        {
            int changes = 0, level = 0, run = 0;
            bool holds = false;
            try
            {
                changes = _device.Changes;
                if (!_device.Dark && Wanted(changes) is int now
                    // Reading it took a while: download mode may have gone dark meanwhile (its 0 % isn't the player's),
                    // or the player picked another.
                    && !_device.Dark && _device.Changes == changes)
                {
                    level = now;
                    lock (_gate)
                    {
                        run = ++_run;
                        _held = (level, changes);
                    }
                    holds = true;
                    Carry(plan, level);
                }
            }
            // Never in the way of the switch itself.
            catch (Exception ex) { _device.Log($"plan {plan}: brightness not carried over: {ex.Message}"); }
            activate();
            return holds ? WatchAsync(run, plan, level, changes) : Task.CompletedTask;
        }

        /// <summary>
        /// The brightness to keep: what the switch before this one is still holding (the screen may have moved and not be
        /// back yet), unless Scarlett has set another since; otherwise the screen's.
        /// </summary>
        private int? Wanted(int changes)
        {
            lock (_gate)
                if (_held is { } held && held.Changes == changes) return held.Level;
            return _device.Level();
        }

        /// <summary>Writes the brightness in use into the plan, and says what the plan had.</summary>
        private void Carry(Guid plan, int level)
        {
            if (_device.Stored(plan) is not { } stored)
            {
                _device.Log($"plan {plan} doesn't say its brightness; keeping {level}%");
                return;
            }
            string had = $"plan {plan} had {stored.Ac}% plugged in, {stored.Dc}% on battery";
            if (stored.Ac == level && stored.Dc == level) return;
            _device.Log(_device.Store(plan, (uint)level) ? $"{had}; now {level}%, as the screen is" : $"{had}; it couldn't be changed to {level}%");
        }

        private async Task WatchAsync(int run, Guid plan, int level, int changes)
        {
            try
            {
                foreach (var pause in Checks)
                {
                    await _wait(pause).ConfigureAwait(false);
                    lock (_gate) if (_run != run) return; // a later switch holds it now
                    // The player moved the slider, or download mode went dark: theirs from here.
                    if (_device.Changes != changes || _device.Dark) return;
                    if (_device.Level() is not int now) return;
                    if (Math.Abs(now - level) <= Tolerance) continue;
                    if (_device.Changes != changes || _device.Dark) return; // reading it took a while
                    int mine = changes + 1;
                    _device.SetLevel(level);
                    // Setting it takes a while too: one the player picked meanwhile is theirs, not to be undone next look.
                    if (_device.Changes != mine) return;
                    changes = mine;
                    lock (_gate) if (_run == run) _held = (level, changes);
                    _device.Log($"after switching to plan {plan} the brightness went to {now}%; put back to {level}%");
                }
            }
            catch (Exception ex) { _device.Log($"plan {plan}: brightness not checked: {ex.Message}"); }
            finally
            {
                lock (_gate) if (_run == run) _held = null;
            }
        }
    }
}
