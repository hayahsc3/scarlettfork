using System.IO;

namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// The base layer of the screen "off" while download mode is dark: brightness 0 under the black sleep screen. It is
    /// instant and works everywhere. Switching the monitor off itself (SC_MONITORPOWER) would put this Modern Standby
    /// device into standby within a fraction of a second and stop the downloads, so where a virtual display is set up,
    /// <see cref="PanelOff"/> goes further on top of this: it moves the desktop to that display alone, which powers the
    /// built-in panel off for real while the system stays awake. The brightness is kept on disk so
    /// <see cref="TurnOn"/> also works after a crash. Both methods block (WMI): call them off the UI thread.
    /// </summary>
    internal static class ScreenPower
    {
        private const string FileName = "sleep-brightness";

        private static readonly DimmedScreen Screen = new(() => StateFile, ScreenBrightness.Get, ScreenBrightness.Set);

        /// <summary>The screen is "off" for download mode (or was when Scarlett ended): its brightness 0 is not the player's.</summary>
        public static bool IsOff => Screen.IsOff;

        public static void TurnOff() => Screen.TurnOff();

        /// <summary>Undo <see cref="TurnOff"/>, from this run or one that crashed. Does nothing if the screen wasn't turned off.</summary>
        public static void TurnOn() => Screen.TurnOn();

        private static string StateFile => Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, FileName);
    }
}
