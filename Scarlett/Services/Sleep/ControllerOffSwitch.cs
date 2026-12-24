using System;
using System.IO;

namespace Scarlett.Services.Sleep
{
    /// <summary>The two switches of the built-in controller <see cref="ControllerOffSwitch"/> works with, and what follows a switch-on.</summary>
    internal interface IControllerSwitches
    {
        /// <summary>Gamepad only is set up (GamepadRestart): the gamepad is switched in Windows, not the chip.</summary>
        bool GamepadInstalled { get; }
        bool GamepadOff();
        bool GamepadOn();
        /// <summary>The whole controller through its chip (AllyController.SetEnabled). True when it did.</summary>
        bool SetChip(bool on);
        /// <summary>The gamepad is missing from Windows although the chip is there.</summary>
        bool LeftOff();
        /// <summary>Watch for the gamepad arriving in Windows, from now until disposed.</summary>
        IGamepadArrival WatchArrival();
        /// <summary>Write the mapping to the chip again.</summary>
        void Rewrite();
    }

    internal interface IGamepadArrival : IDisposable
    {
        /// <summary>Wait, briefly, until the gamepad has arrived.</summary>
        void Wait();
    }

    /// <summary>
    /// <see cref="ControlsPower"/>'s work, with the switches and the flag file passed in so it can be tested: which switch
    /// is used, the flag that says so written before it, and the way back, in this run or the one after a crash.
    /// </summary>
    internal sealed class ControllerOffSwitch
    {
        private const string GamepadFlag = "gamepad";

        private readonly Func<string> _file;
        private readonly IControllerSwitches _switches;

        public ControllerOffSwitch(Func<string> file, IControllerSwitches switches)
        {
            _file = file;
            _switches = switches;
        }

        public bool IsOff
        {
            get
            {
                try { return File.Exists(_file()); }
                catch { return false; }
            }
        }

        public bool TurnOff()
        {
            if (_switches.GamepadInstalled)
            {
                try { File.WriteAllText(_file(), GamepadFlag); }
                catch (Exception ex) { DebugLogger.Log($"[Sleep] controller left on (flag not written): {ex.Message}"); return false; }
                if (_switches.GamepadOff()) { DebugLogger.Log("[Sleep] gamepad off"); return true; }
                DebugLogger.Log("[Sleep] the gamepad didn't switch off; switching it on again");
                _switches.GamepadOn();
                try { File.Delete(_file()); } catch { }
                return false;
            }
            try { File.WriteAllText(_file(), DateTime.UtcNow.ToString("O")); } // first: a crash mid-switch still turns it back on
            catch (Exception ex) { DebugLogger.Log($"[Sleep] controller left on (flag not written): {ex.Message}"); return false; }
            if (_switches.SetChip(false)) { DebugLogger.Log("[Sleep] controller off"); return true; }
            else
            {
                DebugLogger.Log("[Sleep] controller not switched off (not found, or the chip refused)");
                try { File.Delete(_file()); } catch { }
                // A refused switch is answered by switching on again, and the chip forgets its mapping when it is.
                _switches.Rewrite();
                return false;
            }
        }

        public void TurnOn(Action<Action>? post)
        {
            string? flag = null;
            try { if (File.Exists(_file())) flag = File.ReadAllText(_file()).Trim(); } catch { flag = ""; }
            if (flag == GamepadFlag)
            {
                // Only the gamepad was off: the chip still has its mapping and lights, so nothing is written again.
                if (_switches.GamepadOn())
                {
                    try { File.Delete(_file()); } catch { }
                    DebugLogger.Log("[Sleep] gamepad on");
                    return;
                }
                DebugLogger.Log("[Sleep] the gamepad didn't come back on; switching the whole controller off and on");
                _switches.SetChip(false);
            }
            else if (flag == null)
            {
                if (!_switches.LeftOff()) return;
                DebugLogger.Log("[Sleep] the built-in controller is switched off and nothing of Scarlett's says why; switching it on");
                // Left off in Windows (the tasks set up, Scarlett ended while it was off): that switch first.
                if (_switches.GamepadOn() && !_switches.LeftOff()) { DebugLogger.Log("[Sleep] gamepad on"); return; }
            }
            using (var arrival = _switches.WatchArrival())
            {
                if (!_switches.SetChip(true))
                {
                    DebugLogger.Log("[Sleep] the controller didn't come back on; trying again next start");
                    return;
                }
                try { File.Delete(_file()); } catch { }
                // The chip acknowledges before Windows has added the gamepad (as after Reconnect); then write the mapping again.
                arrival.Wait();
                DebugLogger.Log("[Sleep] controller on");
            }
            if (post == null) _switches.Rewrite();
            else post(_switches.Rewrite);
        }
    }
}
