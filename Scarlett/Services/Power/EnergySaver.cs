using System;
using System.Runtime.InteropServices;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// Whether Windows' Energy saver is on. While it is, Windows runs under Best power efficiency whatever power mode is
    /// chosen, and holds the processor back whatever its EPP is (measured on a Legion Go 2, 83N0, Windows 11 26300). Asked by
    /// Windows 11's own status (GUID_ENERGY_SAVER_STATUS: 0 off, 1 standard, 2 high savings): the older battery saver status
    /// and flag stay "off" with it.
    /// </summary>
    internal static class EnergySaver
    {
        private delegate uint Changed(IntPtr context, uint type, IntPtr setting);

        [StructLayout(LayoutKind.Sequential)]
        private struct Subscription { public Changed Callback; public IntPtr Context; }

        private const uint DeviceNotifyCallback = 2;
        private const int DataAt = 20; // POWERBROADCAST_SETTING: the setting's GUID (16 bytes), the length (4), the value

        private static volatile int _status;
        private static readonly Changed Callback = OnChanged; // kept for as long as Windows may call it
        private static readonly bool Watching = Watch();

        /// <summary>On now, as Windows last said. False when it can't be asked.</summary>
        public static bool On => Watching && _status > 0;

        private static bool Watch()
        {
            try
            {
                var status = new Guid("550e8400-e29b-41d4-a716-446655440000");
                var subscription = new Subscription { Callback = Callback };
                uint r = PowerSettingRegisterNotification(ref status, DeviceNotifyCallback, ref subscription, out _); // says the value now, too
                if (r != 0) DebugLogger.Log($"[WindowsPower] Energy saver can't be watched ({r})");
                return r == 0;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[WindowsPower] watching Energy saver failed: {ex.Message}");
                return false;
            }
        }

        // On a thread of Windows' own.
        private static uint OnChanged(IntPtr context, uint type, IntPtr setting)
        {
            if (setting == IntPtr.Zero) return 0;
            int status = Marshal.ReadInt32(setting, DataAt);
            if (status != _status) DebugLogger.Log($"[WindowsPower] Energy saver: {(status > 0 ? "on" : "off")} ({status})");
            _status = status;
            return 0;
        }

        [DllImport("powrprof.dll")]
        private static extern uint PowerSettingRegisterNotification(ref Guid setting, uint flags, ref Subscription recipient, out IntPtr handle);
    }
}
