namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// What Enhanced sleep can do on this PC, kept free of Windows so it can be tested (<see cref="SleepGate"/> reads the
    /// facts). Two questions that used to be one: whether Scarlett can suspend the games and put the PC to sleep, and
    /// whether it can also take over the power button.
    /// </summary>
    /// <param name="Offered">Enhanced sleep is there: its rows in Settings, Scarlett's own Sleep, Sleep when idle.</param>
    /// <param name="OwnsButton">
    /// Scarlett takes the power button from Windows, on the handhelds where that is known to work. What needs that button
    /// goes with it: download mode (a press is the way out of its dark screen), Hibernate, the one-time approval and the
    /// setup pages. Without it Windows keeps the button, and only a sleep Scarlett starts itself suspends the games.
    /// </param>
    /// <param name="Way">How this PC is put to sleep.</param>
    internal sealed record SleepAbilities(bool Offered, bool OwnsButton, SleepWay Way)
    {
        /// <param name="knownButton">A handheld whose power button Scarlett knows (IPowerButton.CanRun).</param>
        /// <param name="livingRoom">Used as a living-room PC: several screens and other people's button; not supported yet.</param>
        /// <param name="modernStandby">As Windows reports it; null when it couldn't be read.</param>
        /// <param name="s3">Windows reports S3 standby.</param>
        /// <param name="channel">
        /// A handheld Scarlett knows has Enhanced sleep on both channels, whatever Windows says about its sleep states. Any
        /// other PC only on Experimental (<see cref="ExperimentalFeature.EnhancedSleepOtherPcs"/>), and only when Windows
        /// says that it can sleep.
        /// </param>
        public static SleepAbilities For(bool knownButton, bool livingRoom, bool? modernStandby, bool s3, UpdateChannel channel)
        {
            bool owns = knownButton && !livingRoom;
            bool sleeps = modernStandby == true || (modernStandby == false && s3);
            bool other = !livingRoom && sleeps && ExperimentalFeatures.IsOn(ExperimentalFeature.EnhancedSleepOtherPcs, channel);
            return new(owns || other, owns, SleepWays.For(modernStandby, s3));
        }
    }
}
