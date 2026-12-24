using System.IO;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// The built-in controller held off for another controller (ExternalControllerSwitch). While the hold is on, the
    /// device's controller switch as everyone else gets it (<see cref="Handheld.Current"/>'s ControllerPower) says the
    /// controller is off and switches nothing, so a sleep, a wake, Quick Resume's resume or the start-up check can't
    /// bring the built-in back behind it; only the hold's owner switches the real one (<see cref="Real"/>). The hold is a
    /// flag file next to the sleep's own (Sleep.ControlsPower's), so a hold left by a run that crashed or was ended by
    /// an update is still there at the next start, where its owner decides whether it stays.
    /// </summary>
    internal static class ControllerPowerHold
    {
        private const string FileName = "external-controller-hold";
        private static readonly HoldFlag Flag = new(() => StateFile);

        /// <summary>The built-in controller is held off for another controller (the flag file is there).</summary>
        internal static bool Active => Flag.Active;

        /// <summary>Take the hold: the flag file is written first, so a crash from here on still finds it. False when it couldn't be.</summary>
        internal static bool Take(string why) => Flag.Take(why);

        /// <summary>Let go of the hold. The controller is the caller's to switch on first.</summary>
        internal static void Release(string why) => Flag.Release(why);

        /// <summary><paramref name="handheld"/> with its controller switch behind the hold (as it is where it has none).</summary>
        internal static IHandheld Guard(IHandheld handheld) =>
            handheld.ControllerPower is { } power ? new HoldingHandheld(handheld, new HeldControllerPower(power, () => Active)) : handheld;

        /// <summary>The device's own switch behind <paramref name="power"/>, for the hold's owner alone.</summary>
        internal static IControllerPower? Real(IControllerPower? power) => power is HeldControllerPower held ? held.Inner : power;

        private static string StateFile => Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, FileName);
    }
}
