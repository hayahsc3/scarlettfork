using Scarlett.Models;
using Scarlett.Services.Devices;

namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// Whether Enhanced sleep is there on this PC and switched on: the one place that asks, read each time, so a change of
    /// the update channel or the device counts at once. The power button has its own, narrower question
    /// (<see cref="PowerButtonService.CanOwnButton"/>, <see cref="PowerButtonService.Enabled"/>).
    /// </summary>
    internal static class SleepGate
    {
        /// <summary>What this PC can do, for a device choice that may not be saved yet (first-run setup).</summary>
        public static SleepAbilities AbilitiesAs(bool livingRoom)
        {
            var (modernStandby, s3) = PowerActions.States;
            return SleepAbilities.For(Handheld.Current.PowerButton?.CanRun == true, livingRoom, modernStandby, s3, ExperimentalFeatures.Channel);
        }

        /// <summary>Enhanced sleep is offered here, with Scarlett's power button or without it.</summary>
        public static bool CanRun => !DevPreview.Active && AbilitiesAs(DeviceProfile.IsLivingRoom).Offered;

        /// <summary>
        /// Switched on. Where Scarlett takes the power button, only while that works: after its helper kept stopping,
        /// Enhanced sleep is off as a whole until Scarlett restarts, as the notice then says.
        /// </summary>
        public static bool Enabled => PowerButtonService.CanOwnButton
            ? PowerButtonService.Enabled
            : SettingsStore.Data.EnhancedSleep && CanRun;

        /// <summary>False only when Windows says there is no battery: the rows about one are left out.</summary>
        public static bool HasBattery
        {
            get
            {
                try { return Windows.System.Power.PowerManager.BatteryStatus != Windows.System.Power.BatteryStatus.NotPresent; }
                catch { return true; }
            }
        }
    }
}
