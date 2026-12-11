using System;

namespace Scarlett.Services.Sleep
{
    /// <summary>Where the screen-off set-up (the virtual display download mode switches the built-in panel off with) stands here.</summary>
    internal enum PanelOffSetupState
    {
        /// <summary>
        /// Not for this device: no built-in panel to switch off, a living-room PC, a device it isn't proven on, a Windows
        /// the bundled driver isn't built for, or a virtual display of the same kind that someone else installed (the
        /// driver is popular for game streaming), which Scarlett never touches.
        /// </summary>
        NotOffered,
        /// <summary>Nothing of it is installed: download mode dims to brightness 0 under the black screen.</summary>
        NotSetUp,
        /// <summary>
        /// Installed, but not by this version's set-up: by hand for the experiment (its tasks run a script from a folder
        /// any program can write to), or with an older driver or an older layout of Scarlett's own set-up. It works as
        /// it is; running the set-up again brings it up to date.
        /// </summary>
        NeedsUpdate,
        /// <summary>This version's set-up is in place.</summary>
        SetUp,
    }

    /// <summary>How a run of the set-up (or of its removal) ended.</summary>
    internal enum PanelOffSetupResult
    {
        Done,
        /// <summary>The admin prompt was declined.</summary>
        Declined,
        /// <summary>Another run is waiting on its prompt or still working.</summary>
        AlreadyRunning,
        /// <summary>Windows couldn't start the elevated script (too long, or the start failed).</summary>
        CouldNotStart,
        /// <summary>The script ran and a step failed; what it had added is removed again.</summary>
        Failed,
    }

    /// <summary>What can be read of the set-up without admin rights (<see cref="PanelOffSetup"/> reads it).</summary>
    /// <param name="Tasks">Both scheduled tasks exist.</param>
    /// <param name="Device">The virtual display device exists (on, disabled, or without a device node since boot).</param>
    /// <param name="Marker">
    /// Scarlett's set-up has run here, or started to: its registry key exists. The set-up writes it before it creates
    /// anything, so a run that was cut short is still known as Scarlett's.
    /// </param>
    /// <param name="DriverVersion">The driver version Scarlett's set-up recorded when it finished, or null.</param>
    /// <param name="Layout">The layout of Scarlett's own set-up as recorded (<see cref="PanelOffSetupRules.Layout"/>), or null.</param>
    internal readonly record struct PanelOffInstall(bool Tasks, bool Device, bool Marker, string? DriverVersion, int? Layout);

    /// <summary>
    /// The decisions of the screen-off set-up, free of Windows calls so they can be tested: where it stands, who is asked
    /// about it and when, and what a run's exit says.
    /// </summary>
    internal static class PanelOffSetupRules
    {
        /// <summary>The bundled driver's version (DriverVer in Assets\VirtualDisplay\MttVDD.inf).</summary>
        public const string DriverVersion = "26.12.3.103";

        /// <summary>
        /// Counts the changes to what the set-up leaves on the device besides the driver (the tasks, the switch script,
        /// the folder, the settings file). Raised when an installed set-up has to be run again to match.
        /// </summary>
        public const int Layout = 1;

        /// <summary>The exit code Windows gives a start whose admin prompt was declined (ERROR_CANCELLED).</summary>
        public const int PromptDeclined = 1223;

        public static PanelOffSetupState State(bool offered, PanelOffInstall install)
        {
            if (!offered || Foreign(install)) return PanelOffSetupState.NotOffered;
            // Half of it is as good as none: the switch needs the tasks and the device both.
            if (!install.Tasks || !install.Device) return PanelOffSetupState.NotSetUp;
            return install.DriverVersion == DriverVersion && install.Layout == Layout ? PanelOffSetupState.SetUp : PanelOffSetupState.NeedsUpdate;
        }

        /// <summary>
        /// The device is there and nothing says Scarlett put it there: no marker of the set-up, and none of the tasks
        /// (which the set-up done by hand for the experiment has, without a marker). Someone else's, left alone.
        /// </summary>
        public static bool Foreign(PanelOffInstall install) => install.Device && !install.Tasks && !install.Marker;

        /// <summary>Download mode can switch the panel off as things stand (<see cref="PanelOff"/> may use the tasks).</summary>
        public static bool Usable(PanelOffSetupState state) => state is PanelOffSetupState.SetUp or PanelOffSetupState.NeedsUpdate;

        /// <summary>A run of the set-up would change something.</summary>
        public static bool Wanted(PanelOffSetupState state) => state is PanelOffSetupState.NotSetUp or PanelOffSetupState.NeedsUpdate;

        /// <summary>
        /// The update screen's page: for people who already use download mode (Enhanced sleep on, Download mode not off)
        /// where the set-up is missing or out of date. Everyone else meets the set-up when they turn Enhanced sleep on.
        /// </summary>
        public static bool AskOnUpdate(PanelOffSetupState state, bool enhancedSleep, string? downloadMode) =>
            Wanted(state) && enhancedSleep && UsesDownloadMode(downloadMode);

        /// <summary>
        /// The set-up rides along in Enhanced sleep's own admin prompt (one prompt, not two) when download mode is in
        /// use and the set-up would change something.
        /// </summary>
        public static bool RideAlong(PanelOffSetupState state, string? downloadMode) => Wanted(state) && UsesDownloadMode(downloadMode);

        private static bool UsesDownloadMode(string? downloadMode) =>
            SleepModeDecision.DownloadModeFor(downloadMode) != SleepModeDecision.DownloadModeOff;

        /// <summary>
        /// What a run of the elevated script says: <paramref name="startError"/> is the Win32 error of a start that
        /// failed (null when it started), <paramref name="exitCode"/> the script's exit code (0 is done).
        /// </summary>
        public static PanelOffSetupResult Result(int? startError, int? exitCode)
        {
            if (startError == PromptDeclined) return PanelOffSetupResult.Declined;
            if (startError != null || exitCode == null) return PanelOffSetupResult.CouldNotStart;
            return exitCode == 0 ? PanelOffSetupResult.Done : PanelOffSetupResult.Failed;
        }
    }
}
