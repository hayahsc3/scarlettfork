using Scarlett.Models;
using System;
using System.Threading.Tasks;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// Quick launch (Settings → Performance, Experimental channel): from Play until the game is up, the device runs at its
    /// Turbo level with CPU boost on; then the game's preset or the normal settings are in force. The loading screen begins
    /// and ends it (through <see cref="PowerService"/>), and PowerService.Tick asks at every tick whether it still holds.
    /// Nothing of the limit is saved, so there is nothing to put back: the next tick works it out without the raise. CPU
    /// boost lives in Windows' power plans, so that part is remembered on disk (<see cref="LaunchBoostPlans"/>).
    /// UI thread, except where noted.
    /// </summary>
    internal static class QuickLaunch
    {
        private static Game? _game;
        private static long _since;
        private static bool _boostAsked;
        private static volatile bool _boost;
        private static Task _boostWork = Task.CompletedTask;

        /// <summary>The device can do it and the player's channel has it: its row shows.</summary>
        internal static bool Offered => PowerService.Supported && ExperimentalFeatures.IsOn(ExperimentalFeature.QuickLaunch);

        /// <summary>The player's choice, or what it is without one.</summary>
        internal static bool On => SettingsStore.Data.QuickLaunch ?? QuickLaunchRules.OnByDefault;

        internal static void Set(bool on)
        {
            SettingsStore.Data.QuickLaunch = on;
            SettingsStore.Save();
            DebugLogger.Log($"[QuickLaunch] {(on ? "on" : "off")}");
            if (!on) End("turned off");
        }

        /// <summary>Play was pressed. The limit follows with the tick after this.</summary>
        internal static void Begin(Game g)
        {
            End("another launch");
            if (g.IsApp || !Offered || !On || SafeStart.Active) return;
            _game = g;
            _since = Environment.TickCount64;
            DebugLogger.Log($"[QuickLaunch] {g.Name}: begins");
        }

        /// <summary>The launch is over, or something else needs the device's power as it was. The caller has the limit applied again.</summary>
        internal static void End(string why)
        {
            if (_game is not { } game) return;
            _game = null;
            DebugLogger.Log($"[QuickLaunch] {game.Name}: ends after {(Environment.TickCount64 - _since) / 1000.0:0.0} s ({why})");
            Boost(false);
        }

        /// <summary>
        /// The player changed CPU boost or the fan during the launch: their change stands, and the limit is their own again too.
        /// A change of the limit or its way ends it where that is saved, which applies the limit itself.
        /// </summary>
        internal static void PlayerChanged()
        {
            if (_game == null) return;
            End(ByPlayer);
            PowerService.Reapply();
        }

        internal const string ByPlayer = "the player changed the settings";

        /// <summary>
        /// Every tick: whether the launch runs raised now. <paramref name="target"/> is the limit that would apply without it;
        /// with none set (0), Windows decides, and CPU boost is left alone too.
        /// </summary>
        internal static bool Holds(PowerSource source, int target, bool overridden)
        {
            if (_game is not { } game) return false;
            var facts = new QuickLaunchFacts((Environment.TickCount64 - _since) / 1000.0, PowerService.ScarlettControl, overridden,
                DynamicPowerControl.Way(game, source), source, Charge());
            if (QuickLaunchRules.Ends(facts) is { } why)
            {
                End(why);
                return false;
            }
            Boost(target > 0);
            return target > 0;
        }

        /// <summary>Scarlett is closing: CPU boost is put back before the exit, as long as that takes no longer than <paramref name="limit"/>.</summary>
        internal static void ShutDown(TimeSpan limit)
        {
            if (_game != null)
            {
                End("Scarlett is closing");
                PowerService.Reapply(); // the raised limit isn't what stays behind
            }
            try
            {
                if (!_boostWork.Wait(limit)) DebugLogger.Log("[QuickLaunch] CPU boost is still being put back as Scarlett closes; the next start does it");
            }
            catch (Exception ex) { DebugLogger.Log($"[QuickLaunch] closing: {ex.Message}"); }
        }

        /// <summary>
        /// CPU boost for the launch, on or back, off the UI thread: writing the power plans can take a moment. One after
        /// another, each reading what is wanted by then.
        /// </summary>
        private static void Boost(bool on)
        {
            if (_boostAsked == on) return;
            _boostAsked = _boost = on;
            _boostWork = _boostWork.ContinueWith(_ => CpuBoost.LendToLaunch(_boost), TaskScheduler.Default);
        }

        private static int? Charge()
        {
            try { return Windows.System.Power.PowerManager.RemainingChargePercent; }
            catch { return null; }
        }
    }
}
