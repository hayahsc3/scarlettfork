using System;
using System.IO;

namespace Scarlett.Services.Devices
{
    /// <summary><see cref="ControllerPowerHold"/>'s flag: on disk, so it outlives a crash, and kept in memory once read.</summary>
    internal sealed class HoldFlag
    {
        private readonly object _gate = new();
        // Read from the file once, then kept here: IsOff is asked often.
        private bool? _active;
        private readonly Func<string> _file;

        public HoldFlag(Func<string> file) => _file = file;

        /// <summary>The built-in controller is held off for another controller (the flag file is there).</summary>
        public bool Active
        {
            get
            {
                lock (_gate)
                {
                    if (_active is bool known) return known;
                    try { _active = File.Exists(_file()); }
                    catch { _active = false; }
                    return _active.Value;
                }
            }
        }

        /// <summary>Take the hold: the flag file is written first, so a crash from here on still finds it. False when it couldn't be.</summary>
        public bool Take(string why)
        {
            lock (_gate)
            {
                try { File.WriteAllText(_file(), DateTime.UtcNow.ToString("O")); }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[ExternalController] hold not taken (flag not written): {ex.Message}");
                    return false;
                }
                _active = true;
            }
            DebugLogger.Log($"[ExternalController] built-in controls held off: {why}");
            return true;
        }

        /// <summary>Let go of the hold. The controller is the caller's to switch on first.</summary>
        public void Release(string why)
        {
            lock (_gate)
            {
                if (_active == false) return;
                try { File.Delete(_file()); }
                catch (Exception ex) { DebugLogger.Log($"[ExternalController] couldn't remove the hold's flag: {ex.Message}"); }
                _active = false;
            }
            DebugLogger.Log($"[ExternalController] hold released: {why}");
        }
    }
}
