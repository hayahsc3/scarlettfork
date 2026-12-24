using Microsoft.Win32;
using Scarlett.Services.Devices;
using Scarlett.Services.Power;
using System;
using System.Threading.Tasks;

namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// The app's side of <see cref="PowerButtonAccess"/>: whether this device needs it, where this sign-in stands (read
    /// without admin rights), and the one-time setup Enhanced sleep offers. The setup is the frame counter's script
    /// (<see cref="FpsService.RunAccessSetupAsync"/>), with the power button permission, so one prompt covers both.
    /// </summary>
    internal static class PowerButtonAccessService
    {
        /// <summary>A setup run from Enhanced sleep finished (any thread): what it did and where things stand now.</summary>
        public static event Action<PowerButtonAccessResult, PowerButtonAccessState>? Finished;

        private static bool TraceOverride =>
            string.Equals(Environment.GetEnvironmentVariable(PowerButtonProtocol.SourceOverrideVariable)?.Trim(), "trace", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// This device's power button is only seen through Windows' power events (an Ally without an Xbox button, a
        /// newer Ally Scarlett doesn't know yet, a Legion Go, or the developer override), so setups ask for the permission too.
        /// </summary>
        public static bool GrantWanted
        {
            get
            {
                try
                {
                    var button = Handheld.Current.PowerButton;
                    return PowerButtonAccess.NeedsTrace(traceFamily: button?.NeedsTraceFamily == true, button?.HasXboxButton, TraceOverride);
                }
                catch { return false; }
            }
        }

        /// <summary>Scarlett can take the power button here and needs the permission (the Settings rows are shown only then).</summary>
        public static bool NeedsTrace => PowerButtonService.CanOwnButton && GrantWanted;

        private static bool _loggedUnreadable;

        /// <summary>Whether Windows' rule lets "Performance Log Users" read its power events; null when it can't be read.</summary>
        public static bool? Allows()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(PowerButtonAccess.SecurityKey);
                object? value = key?.GetValue(PowerButtonAccess.ProviderValue);
                if (key == null) return null;
                return PowerButtonAccess.Allows(value as byte[], exists: value != null);
            }
            catch (Exception ex)
            {
                if (!_loggedUnreadable) PowerButtonLog.Log($"couldn't read the power events' access rule: {ex.Message}");
                _loggedUnreadable = true;
                return null;
            }
        }

        /// <summary>Where this sign-in stands (<see cref="PowerButtonAccess.State"/>). Reads the registry and the group: not for every frame.</summary>
        public static PowerButtonAccessState State => !NeedsTrace ? PowerButtonAccessState.NotNeeded
            : PowerButtonAccess.State(true, PowerButtonService.DaemonState, Allows(), FpsService.Ready, FpsService.MemberNow, SettingsStore.Data.FpsSetupDone);

        /// <summary>Whether a setup (Enhanced sleep's or the frame counter's, one script) is waiting on its prompt or running.</summary>
        public static bool SetupRunning => FpsService.SetupRunning;

        /// <summary>
        /// What the device-control handoff adds when Scarlett takes the device (<see cref="PowerButtonAccess.HandoffScript"/>):
        /// the player, by the identifier read here unelevated, and the permission where this device needs it.
        /// </summary>
        /// <param name="run">Marks this handoff's report, for <see cref="FpsService.HandoffEnded"/>.</param>
        public static string HandoffScript(string run)
        {
            try
            {
                bool grant = GrantWanted;
                string script = PowerButtonAccess.HandoffScript(ControlApps.UserSid, grant, run);
                if (script.Length > 0) DebugLogger.Log($"[Power] the handoff also lets this account read the graphics events and adds it to Performance Log Users{(grant ? " and lets it follow the power button" : "")}");
                return script;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Power] leaving the frame counter's access out of the handoff: {ex.Message}");
                return "";
            }
        }

        /// <summary>
        /// The access may have changed (a setup or a handoff ran): the group is read again, and a daemon that was refused
        /// Windows' power events is restarted when this sign-in is in the group. Not decided from <see cref="State"/>:
        /// the rule can't be read without admin rights, so the state still says "needs setup" from the refusal the
        /// daemon met before the change (seen on the Ally: the setup worked and the daemon only tried again a minute
        /// later). A restart that is refused again costs nothing: Windows keeps the button either way.
        /// </summary>
        /// <returns>Whether a refused daemon is being restarted.</returns>
        public static bool AccessChanged(string why)
        {
            try
            {
                FpsService.ForgetMembership();
                return NeedsTrace && FpsService.Ready && PowerButtonService.RetryTrace(why);
            }
            catch (Exception ex) { PowerButtonLog.Log($"after the access changed: {ex.Message}"); return false; }
        }

        /// <summary>
        /// Enhanced sleep's one-time setup: one admin prompt adds the player to "Performance Log Users" and gives the
        /// power button permission. Null when a setup is already running. <paramref name="announce"/>: raise
        /// <see cref="Finished"/> (the launcher says how it went).
        /// </summary>
        public static async Task<(PowerButtonAccessResult Result, PowerButtonAccessState State)?> SetupAsync(bool announce = true)
        {
            if (await FpsService.RunAccessSetupAsync(grant: true) is not { } run) return null;
            var result = PowerButtonAccess.Result(run.StartError, run.ExitCode);
            // The app's own reading wins over the script's word.
            if (result == PowerButtonAccessResult.Done && FpsService.MemberNow == false) result = PowerButtonAccessResult.MembershipFailed;
            else if (result == PowerButtonAccessResult.Done && Allows() == false) result = PowerButtonAccessResult.GrantFailed;
            // Before reading the state: the daemon that was refused is restarted, and until the new one reports,
            // its old refusal says nothing about the access just given.
            bool restarting = result == PowerButtonAccessResult.Done && AccessChanged("Windows now lets this sign-in follow the power button");
            var state = restarting ? PowerButtonAccessState.Ready : State;
            PowerButtonLog.Log($"Enhanced sleep setup: {result}; now {state}{(restarting ? " (restarting the daemon)" : "")}");
            if (announce) Announce(result, state);
            return (result, state);
        }

        /// <summary>Raise <see cref="Finished"/> for a setup whose caller didn't.</summary>
        public static void Announce(PowerButtonAccessResult result, PowerButtonAccessState state)
        {
            try { Finished?.Invoke(result, state); }
            catch (Exception ex) { PowerButtonLog.Log($"announcing the setup failed: {ex.Message}"); }
        }

        /// <summary>What the player is told after a setup: done (sign out, or the first press), declined, or what failed.</summary>
        public static string Message(PowerButtonAccessResult result, PowerButtonAccessState state) => result switch
        {
            PowerButtonAccessResult.Done => L10n.Get(state == PowerButtonAccessState.NeedsSignOut ? "EnhancedSleepSetUpSignOut" : "EnhancedSleepSetUpReady"),
            PowerButtonAccessResult.Declined => L10n.Get("EnhancedSleepSetupDeclined"),
            PowerButtonAccessResult.MembershipFailed => L10n.Get("EnhancedSleepSetupMembershipFailed"),
            PowerButtonAccessResult.GrantFailed => L10n.Get("EnhancedSleepSetupGrantFailed"),
            _ => L10n.Get("EnhancedSleepSetupFailed"),
        };
    }
}
