using System;
using System.Threading.Tasks;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// How one family of handhelds sets its power limits, and how its maker's own software is switched off so the
    /// two don't fight. <see cref="PowerService"/> decides the limit; the backend writes it.
    /// </summary>
    internal interface IPowerBackend
    {
        string DeviceName { get; }
        /// <summary>The maker's control software, as shown to the user ("Armoury Crate", "Legion Space").</summary>
        string OemSoftware { get; }
        /// <summary>Highest limit (W) this model supports.</summary>
        int MaxWatts { get; }
        /// <summary>Lowest limit (W) this model takes in normal use, on the power source in use now.</summary>
        int MinWatts { get; }
        /// <summary>The maker's own modes and the limit each stands for, lowest first.</summary>
        (string Name, int Watts)[] Presets { get; }
        /// <summary>How often an unchanged limit is checked or written again.</summary>
        TimeSpan Enforce { get; }
        /// <summary>True while a change is still being applied: nothing new is started meanwhile.</summary>
        bool Busy { get; }

        /// <summary>Why limits can't be written on this device (shown to the user), or null when they can. Asked once, at start.</summary>
        string? Unavailable();

        /// <summary>
        /// Whether download mode's dark override may go below <see cref="PowerService.StandardMinWatts"/> here (down to
        /// Sleep.DarkLimit.Lowest). Only where Scarlett writes the firmware's limits itself and lower values are known to be taken.
        /// </summary>
        bool LowerDarkLimit { get; }

        /// <summary>The maker's own limits on this device and power source, or null where they aren't known: every limit is then level.</summary>
        BoostTable? MakersLimits(PowerSource source) => null;

        /// <summary>Limits can boost here, on one power source at least: whether Stop boosting is offered at all.</summary>
        bool CanBoost => false;

        /// <summary>
        /// The limit in force is a power level that runs in the maker's own mode, on a power source where it isn't known what
        /// that mode holds (a plugged-in Legion Go): the level's watts are then no limit to hold the chip to. Any thread.
        /// </summary>
        bool InUnmeasuredMode => false;

        /// <summary>
        /// Make the device run at these limits (worked out by <see cref="PowerBoost"/>, never here). <paramref name="changed"/> is false for the periodic re-check of the same limit.
        /// <paramref name="floor"/> is the lowest limit that may be written: this model's <see cref="MinWatts"/>, lower only
        /// for the dark override on a backend with <see cref="LowerDarkLimit"/>. <paramref name="level"/> is the power level the
        /// limit stands for ("silent", "perf" or "turbo"; null for Manual, a limit of its own, the idle limit or download
        /// mode's, and for a level the player changed the boost of: <see cref="BoostSettings.LevelAsMade"/>), for a
        /// device that runs a level differently.
        /// </summary>
        void Apply(BoostLimits limits, PowerSource source, bool changed, int floor, string? level);

        /// <summary>
        /// A limit chosen by a way of control (Dynamic, Battery life: DynamicPowerControl), which moves it every few seconds.
        /// <paramref name="entering"/> is true for the first write in a way (or after a change of power source or a
        /// Reapply), when whatever the backend needs once can be done; after that only the limit moves. Always level: a boost
        /// would make a limit look better than it is for as long as it lasts. By default the same as <see cref="Apply"/>.
        /// </summary>
        void ApplyDynamic(int watts, PowerSource source, bool entering, bool changed, int floor) => Apply(BoostLimits.Level(watts), source, changed, floor, level: null);

        /// <summary>
        /// True while a limit that was asked for is not in force yet (a write on its way through a helper that answers
        /// with a read-back). A way of control judges the frame rate only after it (PowerService.DynamicLimitStands), so
        /// its moves follow one another as fast as the device confirms them. False where a write takes a few milliseconds.
        /// </summary>
        bool WritePending => false;

        /// <summary>
        /// False while the last limit asked for was not read back as written (no answer from the helper, or a read-back
        /// that differs and is tried again at the next check). A way of control judges nothing then: the frame rate read
        /// may be another limit's. True where the backend can't tell.
        /// </summary>
        bool LimitConfirmed => true;

        /// <summary>
        /// How long after Dynamic asks for a limit the frame rate shows it (DynamicPower.ResponseSeconds): readings
        /// before then still show the old limit. 1.25 s where a write takes a few milliseconds (a second of frames
        /// after it, and the half-second sample).
        /// </summary>
        double FrameResponseSeconds => 1.25;

        /// <summary>
        /// The write of the limit last handed to <see cref="Apply"/>: done once it is written
        /// or given up on, and already done when none is under way. Scarlett waits on it for a moment as it closes
        /// (<see cref="PowerService.WaitForWrite"/>), so a limit asked for on the way out isn't lost to the exit.
        /// </summary>
        Task PendingWrite => Task.CompletedTask;

        /// <summary>
        /// Scarlett closes: the limit it leaves in force no longer boosts. Nothing by default; on a Legion Go the helper does
        /// it by itself, seconds after Scarlett is gone (LegionHelperProtocol.LevelAfterSeconds).
        /// </summary>
        Task TakeBoostOff() => Task.CompletedTask;

        /// <summary>Give the limits back to the firmware or the maker's software.</summary>
        void Restore();

        /// <summary>Control just moved between Scarlett and the maker's software: forget what was remembered for the old owner.</summary>
        void ControlChanged();

        /// <summary>
        /// The device woke from sleep or hibernate (any thread): what the firmware may have dropped is written again with the
        /// next limits. Nothing by default; the Legion Go finds a wake by the gap in its checks (LegionPower).
        /// </summary>
        void Woke() { }

        /// <summary>
        /// The handoff, one admin prompt: switch the maker's software off or back on. <paramref name="scarlett"/>: the
        /// device goes to Scarlett; when both are false it goes to a third-party app. <paramref name="others"/> is the
        /// PowerShell that switches the third-party apps (<see cref="ControlSoftware"/>), run in the same prompt.
        /// <paramref name="onStep"/> gets the handoff's progress markers as they are written (ArmouryCrateServices.RunElevatedAsync).
        /// </summary>
        Task<bool> SetOemSoftwareEnabledAsync(bool enabled, bool scarlett, string others, Action<string>? onStep = null);

        /// <summary>With Scarlett in control: why the maker's software is no longer switched off, or null when it still is.</summary>
        string? TakenBackReason();

        /// <summary>
        /// The counterpart of <see cref="TakenBackReason"/>: true when the maker's software is switched off the way
        /// Scarlett's handoff leaves it, whatever the setting says. False when unsure. Needs no admin rights, never throws.
        /// </summary>
        bool OemSoftwareSwitchedOff();

        /// <summary>
        /// Scarlett controls the device, but the elevated helper the handoff installs is an older version (or gone):
        /// choosing Scarlett again runs the handoff again, which renews it. Only the Legion Go has such a helper.
        /// </summary>
        bool HelperOutdated => false;

        /// <summary>The limit asked for is not what the chip runs at right now (the firmware didn't take it, or a recovery is
        /// under way): whoever steers by the limit should hold. False where the backend can't tell.</summary>
        bool LimitUncertain => false;
    }
}
