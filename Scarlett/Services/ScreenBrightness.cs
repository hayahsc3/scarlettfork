using System;
using System.Threading;

namespace Scarlett.Services
{
    /// <summary>The built-in display's brightness (WMI), shared by the Command Center widget and the sleep flow.</summary>
    internal static class ScreenBrightness
    {
        private static int _changes;

        /// <summary>
        /// Counts the brightnesses Scarlett sets (the player's slider, download mode, a level put back after a power plan
        /// switch), so one it is about to put back is known to be out of date (Power.BrightnessHold).
        /// </summary>
        public static int Changes => Volatile.Read(ref _changes);

        /// <summary>Brightness in percent, or null when the display doesn't report it.</summary>
        public static int? Get()
        {
            try
            {
                using var s = new System.Management.ManagementObjectSearcher(@"root\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness");
                foreach (System.Management.ManagementObject o in s.Get()) return Convert.ToInt32(o["CurrentBrightness"]);
            }
            catch { }
            return null;
        }

        public static void Set(int percent)
        {
            Interlocked.Increment(ref _changes);
            try
            {
                using var s = new System.Management.ManagementObjectSearcher(@"root\WMI", "SELECT * FROM WmiMonitorBrightnessMethods");
                foreach (System.Management.ManagementObject o in s.Get()) o.InvokeMethod("WmiSetBrightness", new object[] { 1u, (byte)percent });
            }
            catch (Exception ex) { DebugLogger.Log($"[Brightness] setting {percent}% failed: {ex.Message}"); }
        }
    }
}
