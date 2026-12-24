using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Scarlett.Services.Devices
{
    /// <summary>What Scarlett's record says it last did to HidHide's settings.</summary>
    internal enum HidHideChange
    {
        /// <summary>No change recorded (a set-up that failed after installing HidHide leaves only the installed version).</summary>
        None,
        SetUp,
        Removed,
    }

    /// <summary>
    /// Scarlett's record of its HidHide set-up (HKLM\SOFTWARE\Scarlett\HidHide): written only by the elevated set-up and
    /// removal, read by the app without admin rights. It is what lets Scarlett take out exactly what it put in, and never
    /// anyone else's entries. In HKLM rather than the app's own folder because the start-up clean-up task needs it after
    /// Scarlett's package has gone.
    /// </summary>
    /// <param name="AddedDevices">Instance paths Scarlett hid that weren't hidden before.</param>
    /// <param name="AddedApps">Programs Scarlett listed that weren't listed before.</param>
    /// <param name="InstalledVersion">
    /// HidHide's version when Scarlett installed it; null when HidHide was there already, even when Scarlett's installer
    /// ran over an older one (that one was someone else's, so a removal never uninstalls it).
    /// </param>
    /// <param name="TurnedOnInverse">Scarlett turned inverse mode on (it was off).</param>
    /// <param name="TurnedOnCloak">Scarlett turned hiding on (it was off).</param>
    /// <param name="ChangedAtUtc">When the set-up or removal ran, compared with when Windows' shell started to tell whether it is in effect yet.</param>
    /// <param name="Change">What ran last.</param>
    /// <param name="PackageName">Scarlett's package name at set-up time, which the clean-up task looks for.</param>
    /// <param name="WasInEffect">
    /// For a removal: the set-up it took out was in effect (Windows had restarted since it was made), so Windows' shell
    /// can't hear the button until the next restart. A set-up removed before it ever took effect leaves the shell
    /// holding the controller, so the button isn't free then.
    /// </param>
    /// <param name="InstalledAtUtc">
    /// When Scarlett last ran HidHide's installer (also over an older HidHide). Written the moment the installer finishes:
    /// HidHide's filter only joins the controller's device stack when Windows builds that stack again, which signing out
    /// doesn't do, so a set-up that installed HidHide isn't in effect until the filter is seen there.
    /// </param>
    internal sealed record HidHideRecord(
        IReadOnlyList<string> AddedDevices,
        IReadOnlyList<string> AddedApps,
        string? InstalledVersion,
        bool TurnedOnInverse,
        bool TurnedOnCloak,
        DateTime? ChangedAtUtc,
        HidHideChange Change,
        string? PackageName,
        bool WasInEffect,
        DateTime? InstalledAtUtc = null)
    {
        public const string AddedDevicesValue = "AddedDevices", AddedAppsValue = "AddedApps", InstalledVersionValue = "InstalledVersion";
        public const string TurnedOnInverseValue = "TurnedOnInverse", TurnedOnCloakValue = "TurnedOnCloak";
        public const string ChangedAtValue = "ChangedAt", ChangeValue = "Change", PackageNameValue = "PackageName", WasInEffectValue = "WasInEffect";
        public const string InstalledAtValue = "InstalledAt";
        public const string SetUpWord = "SetUp", RemovedWord = "Removed";

        /// <summary>
        /// The record from its registry values (<paramref name="value"/> gives a value by name, as RegistryKey.GetValue
        /// does: string[] for a multi-string, string, int for a DWORD, null when missing). Anything unexpected reads as
        /// missing.
        /// </summary>
        internal static HidHideRecord FromValues(Func<string, object?> value)
        {
            static IReadOnlyList<string> List(object? v) =>
                v is string[] items ? items.Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToArray() : Array.Empty<string>();
            static bool Flag(object? v) => v is int i && i != 0;
            static string? Text(object? v) => v is string s && s.Trim().Length > 0 ? s.Trim() : null;

            static DateTime? Time(object? v) => Text(v) is { } at
                && DateTime.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)
                ? parsed : null;
            var change = Text(value(ChangeValue)) switch
            {
                { } word when word.Equals(SetUpWord, StringComparison.OrdinalIgnoreCase) => HidHideChange.SetUp,
                { } word when word.Equals(RemovedWord, StringComparison.OrdinalIgnoreCase) => HidHideChange.Removed,
                _ => HidHideChange.None,
            };
            return new HidHideRecord(List(value(AddedDevicesValue)), List(value(AddedAppsValue)), Text(value(InstalledVersionValue)),
                Flag(value(TurnedOnInverseValue)), Flag(value(TurnedOnCloakValue)), Time(value(ChangedAtValue)), change, Text(value(PackageNameValue)),
                Flag(value(WasInEffectValue)), Time(value(InstalledAtValue)));
        }
    }

    /// <summary>One run of HidHide's command line tool: an option and, for the list options, its value.</summary>
    internal readonly record struct HidHideCall(string Option, string? Value)
    {
        public const string InverseOn = "--inv-on", InverseOff = "--inv-off", CloakOn = "--cloak-on", CloakOff = "--cloak-off";
        public const string Hide = "--dev-hide", Unhide = "--dev-unhide", Register = "--app-reg", Unregister = "--app-unreg";

        public override string ToString() => Value == null ? Option : $"{Option} \"{Value}\"";
    }

    /// <summary>
    /// What a set-up runs (<see cref="Calls"/>, in order) and what it records: the entries it adds, together with what an
    /// earlier set-up of Scarlett's recorded and is still there (a set-up run again keeps its earlier record). Pad paths
    /// an earlier set-up hid that are no longer the controller's (<see cref="StaleDevices"/>) are unhidden and dropped
    /// from the record.
    /// </summary>
    internal sealed record HidHideSetUpPlan(
        IReadOnlyList<HidHideCall> Calls,
        IReadOnlyList<string> KeptDevices,
        IReadOnlyList<string> KeptApps,
        bool KeptInverse,
        bool KeptCloak,
        string? KeptInstalledVersion,
        bool HadSetUp,
        DateTime? KeptInstalledAt = null)
    {
        public IEnumerable<string> AddedDevices => Calls.Where(c => c.Option == HidHideCall.Hide).Select(c => c.Value!);
        public IEnumerable<string> StaleDevices => Calls.Where(c => c.Option == HidHideCall.Unhide).Select(c => c.Value!);
        public IEnumerable<string> AddedApps => Calls.Where(c => c.Option == HidHideCall.Register).Select(c => c.Value!);
        public bool TurnedOnInverse => Calls.Any(c => c.Option == HidHideCall.InverseOn);
        public bool TurnedOnCloak => Calls.Any(c => c.Option == HidHideCall.CloakOn);
    }

    /// <summary>What a removal runs (<see cref="Calls"/>, in order), and whether HidHide itself goes afterwards.</summary>
    internal sealed record HidHideRemovePlan(IReadOnlyList<HidHideCall> Calls, bool Uninstall);

    /// <summary>
    /// What tells whether a change of HidHide's lists has reached Windows' shell, read by <see cref="HidHideSetup"/>: a
    /// program only takes in HidHide's lists when it opens the controller, which explorer.exe and ShellHost.exe do as they
    /// start. The boot time alone can't say: with fast startup a shutdown doesn't restart Windows' clock, and signing out
    /// restarts the shell without a boot.
    /// </summary>
    /// <param name="LastBootUtc">When Windows last started (from its tick count); the fallback when nothing else can be read.</param>
    /// <param name="ExplorerStartedUtc">When the oldest explorer.exe of this session started; null when none runs or it can't be read.</param>
    /// <param name="ShellHostStartedUtc">When the oldest ShellHost.exe of this session started; null when none runs or it can't be read.</param>
    /// <param name="FilterAttached">
    /// HidHide's filter is in the controller's device stack (DEVPKEY_Device_Stack names \Driver\HidHide); null when it
    /// can't be read. Only asked when Scarlett installed HidHide.
    /// </param>
    internal sealed record HidHideShellSigns(DateTime LastBootUtc, DateTime? ExplorerStartedUtc = null, DateTime? ShellHostStartedUtc = null, bool? FilterAttached = null);

    /// <summary>
    /// The decisions of setting up HidHide for the system button, free of Windows calls so they can be tested: where the
    /// set-up stands, what a set-up, a removal and a repair run, whether the button is free, and what a run's exit says.
    /// <para>
    /// HidHide has one global cloak flag, one global inverse flag, one device list and one program list, shared by every
    /// app that uses it. Turning inverse mode on flips the meaning of every entry another app put there, so Scarlett only
    /// ever works where it can't change anyone else's meaning: it refuses when anything but its own entries is there
    /// (inverse on), or when anything at all is there in normal mode. It never calls --app-clean (which takes out other
    /// apps' entries too) and never lists dwm.exe (hiding the controller from it took controller input from every program).
    /// </para>
    /// </summary>
    internal static class HidHideSetupRules
    {
        /// <summary>The oldest HidHide used as it is; an older one with nothing in its settings is installed over.</summary>
        public static readonly Version MinimumVersion = new(1, 5);

        /// <summary>
        /// The boot time comes from the tick count and the clock, which can be a few seconds apart: a set-up made just
        /// before a restart must not count as made after it. Kept short, because a set-up made within it after a boot
        /// counts as in effect although the shell already holds the controller.
        /// </summary>
        public static readonly TimeSpan BootSlack = TimeSpan.FromSeconds(30);

        /// <summary>The exit code Windows gives a start whose admin prompt was declined (ERROR_CANCELLED).</summary>
        public const int PromptDeclined = 1223;

        private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

        /// <summary>
        /// The two programs that turn the button into Game Bar, under <paramref name="windowsFolder"/>: explorer.exe and
        /// System32\ShellHost.exe. Never dwm.exe.
        /// </summary>
        public static IReadOnlyList<string> Programs(string windowsFolder)
        {
            string root = windowsFolder.TrimEnd('\\', '/');
            return new[] { root + @"\explorer.exe", root + @"\System32\ShellHost.exe" };
        }

        /// <summary>
        /// The record's change hasn't reached Windows' shell yet, so it takes effect at the next restart:
        /// <list type="bullet">
        /// <item>A set-up: until explorer.exe and ShellHost.exe of this session both started after it (one alone decides
        /// when the other isn't running; the boot time when neither can be read). When Scarlett installed HidHide
        /// (<see cref="HidHideRecord.InstalledAtUtc"/>), also until Windows started after the install, unless HidHide's
        /// filter is already in the controller's stack (found there ends it early; not found or unread never holds it).</item>
        /// <item>A removal: only when the set-up it removed was in effect, by the same shell rule. A set-up removed before
        /// it took effect leaves the shell as it was, so nothing waits.</item>
        /// </list>
        /// </summary>
        public static bool Pending(HidHideRecord? record, HidHideShellSigns signs)
        {
            if (record?.ChangedAtUtc is not { } changed) return false;
            DateTime at = changed.ToUniversalTime();
            switch (record.Change)
            {
                case HidHideChange.SetUp:
                    if (ShellPending(at, signs)) return true;
                    if (record.InstalledAtUtc is not { } installed) return false;
                    // Only a stack that shows HidHide's filter ends it early. One that doesn't (its names may differ from
                    // what is looked for) or can't be read falls back to the boot time, so it never stays pending past a
                    // restart.
                    return signs.FilterAttached != true && BootPending(installed.ToUniversalTime(), signs.LastBootUtc);
                case HidHideChange.Removed:
                    return record.WasInEffect && ShellPending(at, signs);
                default:
                    return false;
            }
        }

        /// <summary>
        /// Windows' shell hasn't started since <paramref name="atUtc"/>: some shell program started at or before it. The
        /// clock and the processes' start times are the same clock, so no slack is needed there.
        /// </summary>
        private static bool ShellPending(DateTime atUtc, HidHideShellSigns signs)
        {
            var starts = new[] { signs.ExplorerStartedUtc, signs.ShellHostStartedUtc }
                .Where(t => t != null).Select(t => t!.Value.ToUniversalTime()).ToArray();
            if (starts.Length == 0) return BootPending(atUtc, signs.LastBootUtc);
            return starts.Any(start => start <= atUtc);
        }

        /// <summary><paramref name="atUtc"/> was after the last boot (with <see cref="BootSlack"/>).</summary>
        private static bool BootPending(DateTime atUtc, DateTime lastBootUtc) => atUtc > lastBootUtc.ToUniversalTime() + BootSlack;

        /// <summary>
        /// Where the set-up stands.
        /// </summary>
        /// <param name="state">HidHide's settings, or null when its tool didn't answer (or it isn't installed).</param>
        /// <param name="installed">HidHide's tool is installed.</param>
        /// <param name="version">HidHide's installed version, when known.</param>
        /// <param name="padPaths">The device's own controller: its HID instance paths and their USB parents. Empty when it wasn't found.</param>
        /// <param name="record">Scarlett's record, or null.</param>
        /// <param name="signs">Whether a change has reached Windows' shell (<see cref="Pending"/>).</param>
        /// <param name="windowsFolder">Windows' folder, for the two programs (<see cref="Programs"/>).</param>
        public static SystemButtonSetupState Assess(HidHideState? state, bool installed, Version? version, IReadOnlyCollection<string> padPaths,
            HidHideRecord? record, HidHideShellSigns signs, string windowsFolder)
        {
            if (Pending(record, signs))
            {
                if (record!.Change == HidHideChange.SetUp) return SystemButtonSetupState.SetUpPendingRestart;
                if (record.Change == HidHideChange.Removed) return SystemButtonSetupState.RemovedPendingRestart;
            }
            if (padPaths.Count == 0) return SystemButtonSetupState.NoController;
            if (!installed) return SystemButtonSetupState.NotInstalled;
            if (state == null) return SystemButtonSetupState.Unknown;
            bool empty = state.Devices.Count == 0 && state.Apps.Count == 0;
            if (empty && version != null && version < MinimumVersion) return SystemButtonSetupState.NotInstalled;

            var programs = Programs(windowsFolder);
            bool scarletts = record?.Change == HidHideChange.SetUp;
            bool foreign = Foreign(state, padPaths, programs, record);
            if (state.Inverse != true)
            {
                if (empty) return SystemButtonSetupState.NotSetUp;
                // Only Scarlett's own entries, left after something switched inverse mode off (and the repair gave the
                // controller back): setting up again changes nobody else's meaning.
                return scarletts && !foreign ? SystemButtonSetupState.NotSetUp : SystemButtonSetupState.InUseByAnotherApp;
            }
            bool complete = Complete(state, padPaths, programs);
            // Another app joined after Scarlett's set-up: Scarlett's set-up is still there and its own to remove.
            if (foreign) return complete && scarletts ? SystemButtonSetupState.SetUp : SystemButtonSetupState.InUseByAnotherApp;
            if (complete) return scarletts ? SystemButtonSetupState.SetUp : SystemButtonSetupState.SetUpElsewhere;
            return SystemButtonSetupState.NotSetUp;
        }

        /// <summary>
        /// Whether the button is free for Scarlett at this start (<see cref="HidHideState.HidesFrom"/>), with the restart
        /// in mind (<see cref="Pending"/>): a set-up the shell hasn't taken in yet isn't in effect (the shell still holds
        /// the controller), and after a removal of a set-up that was in effect the shell still can't hear the button until
        /// it starts again.
        /// </summary>
        /// <param name="controllerPaths">The controller's HID instance paths only (a hidden USB parent alone doesn't keep it from the shell).</param>
        public static SystemButtonBlock Block(HidHideState? state, bool installed, IReadOnlyCollection<string> controllerPaths,
            IEnumerable<string> programs, HidHideRecord? record, HidHideShellSigns signs)
        {
            if (controllerPaths.Count == 0) return SystemButtonBlock.NoController;
            bool pending = Pending(record, signs);
            if (pending && record!.Change == HidHideChange.Removed) return SystemButtonBlock.None;
            if (!installed || state == null) return SystemButtonBlock.NoDriver;
            var block = state.HidesFrom(controllerPaths, programs);
            if (block == SystemButtonBlock.None && pending && record!.Change == HidHideChange.SetUp) return SystemButtonBlock.RestartNeeded;
            return block;
        }

        /// <summary>
        /// The tool runs of a set-up, in order: inverse mode on first (only ever with nothing of anyone else's in the
        /// lists, so it changes nobody's meaning, and nothing Scarlett adds is ever hidden in normal mode, even for a
        /// moment), then each pad path and each program not there yet, then the unhiding of pad paths an earlier set-up of
        /// Scarlett's hid that are no longer the controller's (after the new ones are hidden, so the controller is never
        /// visible to the shell in between), then hiding on last. Nothing already there is added again, and only what is
        /// added counts as Scarlett's. <paramref name="state"/> is null when HidHide isn't installed yet (then everything
        /// is added).
        /// </summary>
        public static HidHideSetUpPlan SetUpPlan(HidHideState? state, IReadOnlyCollection<string> padPaths, IReadOnlyCollection<string> programs,
            HidHideRecord? record = null)
        {
            var devices = state?.Devices ?? Array.Empty<string>();
            var apps = state?.Apps ?? Array.Empty<string>();
            var calls = new List<HidHideCall>();
            if (state?.Inverse != true) calls.Add(new(HidHideCall.InverseOn, null));
            foreach (var pad in padPaths.Distinct(Paths))
                if (!devices.Contains(pad, Paths)) calls.Add(new(HidHideCall.Hide, pad));
            foreach (var program in programs.Distinct(Paths))
                if (!IsDwm(program) && !apps.Contains(program, Paths)) calls.Add(new(HidHideCall.Register, program));
            bool earlier = record?.Change == HidHideChange.SetUp && state != null;
            var stale = earlier
                ? record!.AddedDevices.Distinct(Paths).Where(d => devices.Contains(d, Paths) && !padPaths.Contains(d, Paths)).ToArray()
                : Array.Empty<string>();
            foreach (var device in stale) calls.Add(new(HidHideCall.Unhide, device));
            if (state?.Cloak != true) calls.Add(new(HidHideCall.CloakOn, null));

            return new HidHideSetUpPlan(
                calls,
                earlier ? record!.AddedDevices.Where(d => devices.Contains(d, Paths) && !stale.Contains(d, Paths)).Distinct(Paths).ToArray() : Array.Empty<string>(),
                earlier ? record!.AddedApps.Where(a => apps.Contains(a, Paths)).Distinct(Paths).ToArray() : Array.Empty<string>(),
                earlier && record!.TurnedOnInverse && state!.Inverse == true,
                earlier && record!.TurnedOnCloak && state!.Cloak == true,
                state != null ? record?.InstalledVersion : null,
                record?.Change == HidHideChange.SetUp,
                state != null ? record?.InstalledAtUtc : null);
        }

        /// <summary>
        /// The tool runs of a removal: only the recorded entries still there come out, the unhiding first; inverse mode
        /// goes off only if Scarlett turned it on and both lists end empty, and hiding only if Scarlett turned it on and
        /// the device list ends empty (hiding off before inverse mode, so nothing is ever hidden in normal mode). HidHide
        /// itself goes only if Scarlett installed it and both lists end empty: another app's entries mean it is that app's too.
        /// </summary>
        public static HidHideRemovePlan RemovePlan(HidHideState? state, HidHideRecord? record)
        {
            if (state == null || record == null) return new HidHideRemovePlan(Array.Empty<HidHideCall>(), false);
            var devices = new List<string>(state.Devices);
            var apps = new List<string>(state.Apps);
            var calls = new List<HidHideCall>();
            foreach (var device in record.AddedDevices.Distinct(Paths))
                if (devices.RemoveAll(d => Paths.Equals(d, device)) > 0) calls.Add(new(HidHideCall.Unhide, device));
            foreach (var app in record.AddedApps.Distinct(Paths))
                if (apps.RemoveAll(a => Paths.Equals(a, app)) > 0) calls.Add(new(HidHideCall.Unregister, app));
            bool noDevices = devices.Count == 0, bothEmpty = noDevices && apps.Count == 0;
            if (record.TurnedOnCloak && state.Cloak == true && noDevices) calls.Add(new(HidHideCall.CloakOff, null));
            if (record.TurnedOnInverse && state.Inverse == true && bothEmpty) calls.Add(new(HidHideCall.InverseOff, null));
            return new HidHideRemovePlan(calls, record.InstalledVersion != null && bothEmpty);
        }

        /// <summary>
        /// The danger case: hiding on, inverse mode OFF (something switched it), and a pad path of Scarlett's record
        /// hidden. Then the controller is hidden from every program but the two listed, so games, Steam and Scarlett are
        /// blind to it. The repair unhides Scarlett's recorded pad paths only, which needs no admin rights. Empty in every
        /// other case.
        /// </summary>
        public static IReadOnlyList<HidHideCall> RepairPlan(HidHideState? state, HidHideRecord? record)
        {
            if (state == null || record is not { Change: HidHideChange.SetUp } || state.Cloak != true || state.Inverse != false)
                return Array.Empty<HidHideCall>();
            return record.AddedDevices.Distinct(Paths)
                .Where(device => state.Devices.Contains(device, Paths))
                .Select(device => new HidHideCall(HidHideCall.Unhide, device))
                .ToArray();
        }

        /// <summary>
        /// Whether a repair took, from a reading after it: every pad path it unhid is gone from the device list. False when
        /// the reading failed; true for an empty plan (there was nothing to take out).
        /// </summary>
        public static bool RepairTook(HidHideState? after, IReadOnlyList<HidHideCall> repair) =>
            after != null && repair.All(call => !after.Devices.Contains(call.Value ?? "", Paths));

        /// <summary>
        /// Whether a removal has anything of Scarlett's to take out: its set-up is in effect or pending, or its record is
        /// a set-up whose entries (or modes it turned on) are still in HidHide's settings, whatever the state says (after
        /// a failed repair, or something switching inverse mode off). Never while HidHide is installed
        /// (<paramref name="installed"/>) and its tool doesn't answer: the plan would be empty, and the run would take the
        /// record away with Scarlett's entries still in HidHide's settings.
        /// </summary>
        public static bool Removable(SystemButtonSetupState state, bool installed, HidHideState? hidHide, HidHideRecord? record) =>
            !(installed && hidHide == null)
            && (state is SystemButtonSetupState.SetUp or SystemButtonSetupState.SetUpPendingRestart
            || (record?.Change == HidHideChange.SetUp && RemovePlan(hidHide, record).Calls.Count > 0));

        /// <summary>What a set-up's run says: the Win32 error of a start that failed (null when it started), and the script's exit code.</summary>
        public static SystemButtonSetupResult SetUpResult(int? startError, int? exitCode)
        {
            if (startError == PromptDeclined) return SystemButtonSetupResult.Declined;
            if (startError != null || exitCode == null) return SystemButtonSetupResult.Failed;
            return exitCode switch
            {
                0 => SystemButtonSetupResult.Done,
                (int)HidHideSetupStep.InUse => SystemButtonSetupResult.InUseByAnotherApp,
                (int)HidHideSetupStep.Verify => SystemButtonSetupResult.FileCheckFailed,
                (int)HidHideSetupStep.Install or (int)HidHideSetupStep.Tool => SystemButtonSetupResult.InstallerFailed,
                (int)HidHideSetupStep.NotReady => SystemButtonSetupResult.InstalledNotReady,
                (int)HidHideSetupStep.Busy => SystemButtonSetupResult.AlreadyRunning,
                _ => SystemButtonSetupResult.Failed,
            };
        }

        /// <summary>
        /// What a removal's run says. <see cref="SystemButtonSetupResult.InstallerFailed"/>: Scarlett's entries are out
        /// and recorded as removed, but HidHide's uninstaller didn't finish, so HidHide stays installed.
        /// </summary>
        public static SystemButtonSetupResult RemoveResult(int? startError, int? exitCode)
        {
            if (startError == PromptDeclined) return SystemButtonSetupResult.Declined;
            if (startError != null || exitCode == null) return SystemButtonSetupResult.Failed;
            return exitCode switch
            {
                0 => SystemButtonSetupResult.Done,
                (int)HidHideRemoveStep.Uninstall => SystemButtonSetupResult.InstallerFailed,
                (int)HidHideRemoveStep.Busy => SystemButtonSetupResult.AlreadyRunning,
                _ => SystemButtonSetupResult.Failed,
            };
        }

        /// <summary>
        /// Scarlett offers the set-up (its row, update screen page, prompts and installer) on this channel: Experimental
        /// only (<see cref="ExperimentalFeature.XboxButtonSetup"/>). Off, a set-up already made is left as it is.
        /// </summary>
        public static bool SetupOffered(UpdateChannel channel) => ExperimentalFeatures.IsOn(ExperimentalFeature.XboxButtonSetup, channel);

        /// <summary>
        /// A device stack (DEVPKEY_Device_Stack: its driver objects, such as "\Driver\HidHide") with HidHide's filter in it.
        /// </summary>
        public static bool StackHasFilter(IEnumerable<string> stack) =>
            stack.Any(name => name.Trim().Equals("HidHide", StringComparison.OrdinalIgnoreCase)
                || name.Trim().EndsWith(@"\HidHide", StringComparison.OrdinalIgnoreCase));

        /// <summary>A device name that is Windows' "XBOX Synthetic Gamepad Bus" (which HidHide is reported to stop from starting).</summary>
        public static bool IsSyntheticBus(string? name) =>
            name != null && name.Contains("Synthetic Gamepad Bus", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// The dev preview's file (dev-hidhide): one state word (notinstalled, notsetup, pending, setup, elsewhere,
        /// removed, inuse, nocontroller), then optionally "bus" (the Synthetic Gamepad Bus is present), "repaired" (the
        /// repair ran this session) and "repairfailed" (it ran and didn't take). Null when the state word isn't one of those.
        /// </summary>
        public static (SystemButtonSetupState State, bool Bus, bool Repaired, bool RepairFailed)? ParsePreview(string? text)
        {
            var words = (text ?? "").Trim().ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return null;
            SystemButtonSetupState? state = words[0] switch
            {
                "notinstalled" => SystemButtonSetupState.NotInstalled,
                "notsetup" => SystemButtonSetupState.NotSetUp,
                "pending" => SystemButtonSetupState.SetUpPendingRestart,
                "setup" => SystemButtonSetupState.SetUp,
                "elsewhere" => SystemButtonSetupState.SetUpElsewhere,
                "removed" => SystemButtonSetupState.RemovedPendingRestart,
                "inuse" => SystemButtonSetupState.InUseByAnotherApp,
                "nocontroller" => SystemButtonSetupState.NoController,
                _ => null,
            };
            return state is { } s ? (s, words.Contains("bus"), words.Contains("repaired"), words.Contains("repairfailed")) : null;
        }

        /// <summary>
        /// Where the dev preview moves on to after a removal: a set-up in effect waits for the restart, one still pending
        /// (never in effect) is simply gone.
        /// </summary>
        public static SystemButtonSetupState PreviewAfterRemoval(SystemButtonSetupState state) =>
            state == SystemButtonSetupState.SetUp ? SystemButtonSetupState.RemovedPendingRestart : SystemButtonSetupState.NotSetUp;

        /// <summary>The button's block that goes with a previewed state (the dev preview reads no driver).</summary>
        public static SystemButtonBlock PreviewBlock(SystemButtonSetupState state) => state switch
        {
            SystemButtonSetupState.SetUp or SystemButtonSetupState.SetUpElsewhere or SystemButtonSetupState.RemovedPendingRestart => SystemButtonBlock.None,
            SystemButtonSetupState.SetUpPendingRestart => SystemButtonBlock.RestartNeeded,
            SystemButtonSetupState.NoController => SystemButtonBlock.NoController,
            SystemButtonSetupState.NotInstalled => SystemButtonBlock.NoDriver,
            _ => SystemButtonBlock.NotSetUp,
        };

        /// <summary>
        /// The set-up as <see cref="HidHideState.HidesFrom"/> counts it: hiding on, inverse mode on, one of the controller's HID
        /// paths hidden (a USB parent alone doesn't keep it from the shell) and both programs listed.
        /// </summary>
        private static bool Complete(HidHideState state, IReadOnlyCollection<string> padPaths, IReadOnlyCollection<string> programs)
        {
            var hid = padPaths.Where(p => p.StartsWith(@"HID\", StringComparison.OrdinalIgnoreCase)).ToArray();
            return state.HidesFrom(hid.Length > 0 ? hid : padPaths.ToArray(), programs) == SystemButtonBlock.None;
        }

        /// <summary>
        /// Any entry that isn't Scarlett's: a device that isn't the pad (or a path of it Scarlett recorded earlier, before
        /// the pad was found under a new path), or a program that isn't one of the two.
        /// </summary>
        private static bool Foreign(HidHideState state, IReadOnlyCollection<string> padPaths, IReadOnlyCollection<string> programs, HidHideRecord? record)
        {
            var recorded = record is { Change: HidHideChange.SetUp } ? record.AddedDevices : Array.Empty<string>();
            return state.Devices.Any(d => !padPaths.Contains(d, Paths) && !recorded.Contains(d, Paths))
                || state.Apps.Any(a => !programs.Contains(a, Paths));
        }

        private static bool IsDwm(string program)
        {
            int slash = program.LastIndexOfAny(new[] { '\\', '/' });
            return program[(slash + 1)..].Equals("dwm.exe", StringComparison.OrdinalIgnoreCase);
        }
    }
}
