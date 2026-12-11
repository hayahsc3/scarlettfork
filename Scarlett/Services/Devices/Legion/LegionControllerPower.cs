using Scarlett.Services.Power;
using Scarlett.Services.Sleep;
using System;
using System.IO;
using Windows.Gaming.Input;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// A Legion Go's gamepad switched off before a game is frozen for sleep, and on again once it has resumed
    /// (experimental). The controller drops and comes back around standby (its chip disconnects on suspend:
    /// https://lwn.net/Articles/998996/), which is what crashed Unity games on the Ally while they were frozen
    /// (SleepCoordinator.ControllerOffBeforeFreezeAsync): the same fix is needed here.
    /// No software power-off command for the Legion controllers is known, so the only switch is Windows' own:
    /// <see cref="GamepadRestart"/> disables and enables the XInput gamepad's USB interface (<see cref="LegionSleepFacts.Gamepad"/>:
    /// interface 0 on a Go 2), the way Device Manager does, through tasks set up once with one admin prompt (Settings →
    /// Quick Resume, Controller reconnect after sleep, Gamepad only). The interface Legion L / R, the back buttons, the
    /// touchpad switch and the back-button remap use stays on. Without the tasks nothing is switched (<see cref="TurnOff"/>
    /// says false), as there is no chip switch to fall back on. Nothing is ever written to the controller's firmware.
    /// Safety: the switch-off only runs while Enhanced sleep is on (<see cref="PowerButtonService.Enabled"/>), as does
    /// Quick Resume's restart. A flag file is written before the switch-off, so a crash midway is undone by
    /// <see cref="TurnOn"/> at the next start (SleepCoordinator.Init); the switch-on task also runs at every sign-in.
    /// Every step is logged with [Legion].
    /// </summary>
    internal sealed class LegionControllerPower : IControllerPower
    {
        private const string FileName = "legion-controller-off";

        private static readonly LegionControllerPower Detachable = new(LegionControllerKind.Detachable), BuiltIn = new(LegionControllerKind.BuiltIn);

        /// <summary>The model's controller. Holds no state of its own: the flag file and GamepadRestart's tasks are it.</summary>
        internal static LegionControllerPower For(LegionModel model) => model.Controller == LegionControllerKind.Detachable ? Detachable : BuiltIn;

        private readonly LegionWindowsGamepad _gamepad;

        private LegionControllerPower(LegionControllerKind kind) => _gamepad = new LegionWindowsGamepad(LegionSleepFacts.Gamepad(kind));

        /// <summary>The XInput gamepad is there (not in a DirectInput or FPS mode, which have none to switch).</summary>
        public bool Present => _gamepad.GamepadPresent();

        public bool IsOff
        {
            get
            {
                try { return File.Exists(StateFile); }
                catch { return false; }
            }
        }

        public bool TurnOff()
        {
            try
            {
                if (!PowerButtonService.Enabled) { DebugLogger.Log("[Legion] controller left on: Enhanced sleep is off"); return false; }
                if (!GamepadRestart.Installed) { DebugLogger.Log("[Legion] controller left on: Gamepad only isn't set up, and there is no other switch on this device"); return false; }
                if (!_gamepad.GamepadPresent()) { DebugLogger.Log("[Legion] controller left on: its XInput gamepad isn't there"); return false; }
                // First: a crash mid-switch still turns it back on at the next start.
                try { File.WriteAllText(StateFile, "gamepad"); }
                catch (Exception ex) { DebugLogger.Log($"[Legion] controller left on (flag not written): {ex.Message}"); return false; }
                DebugLogger.Log("[Legion] switching the gamepad off (its USB interface disabled in Windows)");
                bool off = false;
                try { off = GamepadRestart.SwitchOff(); }
                finally
                {
                    // Not off (or the switch threw): never leave it half switched; on again at once.
                    if (!off)
                    {
                        DebugLogger.Log("[Legion] the gamepad didn't switch off; switching it on again");
                        if (GamepadRestart.SwitchOn()) ClearFlag();
                        else DebugLogger.Log("[Legion] the gamepad didn't come back on; trying again next start");
                    }
                }
                if (off) DebugLogger.Log("[Legion] gamepad off");
                return off;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Legion] switching the gamepad off failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Undo <see cref="TurnOff"/>, from this run or one that crashed (the flag file says so). Does nothing when the
        /// flag isn't there: a gamepad left off by a run that ended some other way is switched on by the sign-in task.
        /// Nothing to write again afterwards (the controller's own settings were never touched), so
        /// <paramref name="post"/> isn't needed.
        /// </summary>
        public void TurnOn(Action<Action>? post)
        {
            try
            {
                if (!IsOff) return;
                DebugLogger.Log("[Legion] switching the gamepad on (its USB interface enabled in Windows)");
                if (GamepadRestart.SwitchOn())
                {
                    ClearFlag();
                    DebugLogger.Log("[Legion] gamepad on");
                }
                else DebugLogger.Log("[Legion] the gamepad didn't come back on; trying again next start");
            }
            catch (Exception ex) { DebugLogger.Log($"[Legion] switching the gamepad on failed: {ex.Message}"); }
        }

        public bool RestartTasksAvailable => GamepadRestart.Available;
        public bool RestartTasksInstalled => GamepadRestart.Installed;

        /// <summary>Quick Resume's reconnect (a restart of the gamepad's interface): only while Enhanced sleep is on, as the switch-off.</summary>
        public bool StartRestart()
        {
            if (!PowerButtonService.Enabled) { DebugLogger.Log("[Legion] gamepad not restarted: Enhanced sleep is off"); return false; }
            DebugLogger.Log("[Legion] restarting the gamepad (its USB interface restarted in Windows)");
            bool started = GamepadRestart.Start();
            DebugLogger.Log(started ? "[Legion] gamepad restart started" : "[Legion] gamepad restart didn't start");
            return started;
        }

        public IWindowsGamepad? WindowsGamepad => _gamepad;
        public string? RestartNoteKey => "ControllerReconnectLegionNote";

        private static void ClearFlag()
        {
            try { File.Delete(StateFile); }
            catch (Exception ex) { DebugLogger.Log($"[Legion] couldn't remove the controller flag: {ex.Message}"); }
        }

        private static string StateFile => Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, FileName);
    }

    /// <summary>
    /// A Legion's XInput gamepad as Windows sees it: found through Windows.Gaming.Input by its USB ids (Xbox mode only),
    /// the way Quick Resume tells the built-in gamepad from others.
    /// </summary>
    internal sealed class LegionWindowsGamepad : IWindowsGamepad
    {
        internal LegionWindowsGamepad(GamepadInterfaceIds ids) => Ids = ids;

        public GamepadInterfaceIds Ids { get; }

        /// <summary>
        /// Always: the controls (or, on the Go and Go 2, the receiver in the tablet) are part of the device. Asking
        /// Windows.Gaming.Input this early at startup could miss them; the setup itself finds the gamepad or says it
        /// couldn't.
        /// </summary>
        public bool ControllerPresent => true;

        public bool GamepadPresent()
        {
            try
            {
                foreach (var raw in RawGameController.RawGameControllers)
                    if (Ids.Matches(raw.HardwareVendorId, raw.HardwareProductId) && Gamepad.FromGameController(raw) != null) return true;
            }
            catch (Exception ex) { DebugLogger.Log($"[Legion] couldn't list the gamepads: {ex.Message}"); }
            return false;
        }
    }
}
