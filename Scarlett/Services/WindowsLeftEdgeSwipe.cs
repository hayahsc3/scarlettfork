using Microsoft.Win32;
using System;
using System.Runtime.InteropServices;

namespace Scarlett.Services
{
    /// <summary>
    /// Windows' own swipe in from the left screen edge (Settings → Bluetooth &amp; devices → Touch), which opens Game Bar
    /// in Xbox mode. While Scarlett's left swipe opens Quick access (TouchScreenInput) it is off, or both would open;
    /// what was there is put back when Scarlett closes or its swipe is turned off. Turning Game Bar itself off in
    /// Windows (its capture settings, its policy) does not stop the swipe opening it: this setting does.
    /// Windows documents no way to change it, so Scarlett does what Settings does: read Windows' touch settings
    /// whole, change the one, write them back. Windows then stores it as Left_Edgy_Enabled, which is how Scarlett
    /// knows it changed the right one; anything unexpected and the settings go back as they were.
    /// </summary>
    internal static class WindowsLeftEdgeSwipe
    {
        // The touch settings as Settings reads and writes them (SettingsHandlers_Touch.dll): 17 numbers, the left
        // edge the 15th and the right edge after it. Windows refuses a read of any other size.
        private const uint GetTouchSettings = 0x92, SetTouchSettings = 0x93;
        private const int Count = 17, Bytes = Count * sizeof(int), LeftEdge = 14, RightEdge = 15;
        private const uint StoreAndTell = 0x1 | 0x2; // SPIF_UPDATEINIFILE | SPIF_SENDCHANGE
        private const string Key = @"Software\Microsoft\Wisp\Touch", Stored = "Left_Edgy_Enabled";

        /// <summary>
        /// Turn Windows' left edge swipe off (<paramref name="takeOver"/>) or give it back. <paramref name="restore"/>
        /// is what Scarlett remembered to put back; the return value is what to remember from now on. A swipe the
        /// user turned off themselves is left alone (WindowsControllerShortcuts.Next).
        /// </summary>
        internal static int? Apply(bool takeOver, int? restore)
        {
            if (!takeOver && restore == null) return null; // nothing of Scarlett's to undo
            int? remembered = restore;
            try
            {
                var settings = new int[Count];
                if (!SystemParametersInfoW(GetTouchSettings, Bytes, settings, 0) || !Known(settings[LeftEdge], settings[RightEdge]))
                {
                    DebugLogger.Log($"[Touch] Windows' left edge swipe: its touch settings could not be read (error {Marshal.GetLastWin32Error()}); left alone");
                    return remembered;
                }
                int current = settings[LeftEdge];
                if (WindowsControllerShortcuts.Next(takeOver, current, ref restore) is not { } next) return restore;
                var before = (int[])settings.Clone();
                settings[LeftEdge] = next;
                bool written = SystemParametersInfoW(SetTouchSettings, Bytes, settings, StoreAndTell);
                int error = Marshal.GetLastWin32Error();
                var after = new int[Count];
                bool took = written && SystemParametersInfoW(GetTouchSettings, Bytes, after, 0) && after[LeftEdge] == next;
                int? stored = StoredValue();
                if (!took || (stored is { } value && value != next))
                {
                    if (written) SystemParametersInfoW(SetTouchSettings, Bytes, before, StoreAndTell);
                    DebugLogger.Log($"[Touch] Windows' left edge swipe: {current} -> {next} did not take (written={written}, error {error}, stored as {stored?.ToString() ?? "nothing"}); put back");
                    return remembered;
                }
                DebugLogger.Log($"[Touch] Windows' left edge swipe: {current} -> {next} (stored as {stored?.ToString() ?? "nothing"})");
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Touch] Windows' left edge swipe failed: {ex.Message}");
                return remembered;
            }
            return restore;
        }

        /// <summary>The two edge settings are on or off and nothing else: anything else is not the settings Scarlett knows.</summary>
        internal static bool Known(int leftEdge, int rightEdge) => leftEdge is 0 or 1 && rightEdge is 0 or 1;

        private static int? StoredValue()
        {
            using var key = Registry.CurrentUser.OpenSubKey(Key);
            return key?.GetValue(Stored) is int value ? value : null;
        }

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SystemParametersInfoW(uint action, uint size, [In, Out] int[] settings, uint flags);
    }
}
