using Scarlett.Services.Devices;

// Pure: no settings, no firmware, so the tests can check every rule (Scarlett.Tests/HelperRenewalTests.cs).
namespace Scarlett.Services.Power
{
    /// <summary>
    /// Scarlett's helper on a Legion Go is only replaced by the handoff (one administrator prompt), which the player starts:
    /// by choosing Scarlett again under Performance control, or from the line that says power limits don't boost yet, at the
    /// power levels in Settings and in Scarlett's menu. Nothing here ever starts it by itself.
    /// </summary>
    internal static class HelperRenewal
    {
        /// <summary>The installed helper serves Scarlett, but is older than Scarlett needs.</summary>
        internal static bool Behind(int? version) => version < LegionHelperProtocol.Needed;

        /// <summary>
        /// Power limits would boost here if the helper were renewed: said where the player looks for it. Not to someone
        /// who turned boosting off.
        /// </summary>
        internal static bool BoostWaits(bool needsRenewal, bool stopBoosting) => needsRenewal && !stopBoosting;

        /// <summary>
        /// Performance control's list, the option in use chosen again: it runs the switch when that turns other apps off, and
        /// for Scarlett (the first option) when its helper has to be renewed.
        /// </summary>
        internal static bool ChooseAgain(int option, bool othersToTurnOff, bool needsRenewal) =>
            othersToTurnOff || (option == 0 && needsRenewal);

        /// <summary>
        /// A switch has nothing to do: the device is already where it should go, no app has to be turned off for it, and the
        /// helper the handoff installs is a current one. <paramref name="force"/>: go ahead even so (control didn't hold).
        /// </summary>
        internal static bool NothingToDo(bool force, bool toScarlett, bool scarlettControls, bool ownerIsTarget, bool othersToTurnOff, bool needsRenewal) =>
            !force && toScarlett == scarlettControls && (toScarlett || ownerIsTarget) && !othersToTurnOff && !(toScarlett && needsRenewal);
    }
}
