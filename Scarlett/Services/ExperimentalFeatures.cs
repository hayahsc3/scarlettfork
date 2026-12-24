using System;
using System.Collections.Generic;

namespace Scarlett.Services
{
    /// <summary>Which releases Scarlett updates to (Settings → Updates and about → Update channel).</summary>
    public enum UpdateChannel
    {
        /// <summary>The default: releases whose features have been tried. Only GitHub's latest full release.</summary>
        Stable,
        /// <summary>New features early, which may break: pre-releases as well as full releases, the newest of them.</summary>
        Experimental,
    }

    /// <summary>
    /// Features that are only on in the Experimental update channel. On Stable each one is hidden and does nothing, but
    /// its saved settings are kept, so it comes back as it was when it graduates (its entry leaves this list) or the
    /// player switches channel. Anything that shipped in 0.2.7 or earlier is never on this list.
    /// Each feature is checked where it starts: the row, tile, menu item or button that would show or use it.
    /// </summary>
    public enum ExperimentalFeature
    {
        /// <summary>A Steam game's own Steam account (its Options, the switch at Play) and Settings → Library → Steam signs in as.</summary>
        SteamAccountPerGame,
        /// <summary>Quick access's Discord tiles and Settings → In game → Discord keys.</summary>
        DiscordTiles,
        /// <summary>The running game on the player's Discord profile: Settings → In game → Show what you play on Discord, and its question.</summary>
        DiscordPresence,
        /// <summary>Living-room PC: the controller's Xbox button opens Quick access when it replaces Game Bar.</summary>
        PcXboxButtonQuickAccess,
        /// <summary>
        /// Xbox Allys: setting up HidHide from Scarlett to keep the Xbox button from Windows (Settings → In game → Use the
        /// Xbox button for Scarlett, its update screen page, the prompts and the installer). Off, a set-up already made
        /// stays as it is: nothing is offered, removed or uninstalled.
        /// </summary>
        XboxButtonSetup,
        /// <summary>Settings → In game → Rest while playing. Off, Scarlett never rests behind a game, whatever was chosen.</summary>
        RestWhilePlaying,
        /// <summary>
        /// Legion Go 2: Settings → Updates and about → Drivers → Repair the graphics driver. Off, none can be started; one
        /// already under way is still seen to its end. Driver updates are on both channels.
        /// </summary>
        GraphicsDriverRepair,
        /// <summary>
        /// Controls per game: Mouse controls with their layouts and the offer on the loading screen.
        /// Off, a game's options have the Desktop controls switch instead, as in 0.2.8, and only that counts.
        /// </summary>
        MouseControls,
        /// <summary>
        /// Steam messages on the Friends page: Settings → Accounts → Steam chat, the page that offers it beside a Steam
        /// friend, and its connection. Off, Steam friends stay in the list.
        /// </summary>
        SteamChat,
        /// <summary>
        /// Epic messages on the Friends page: Settings → Accounts → Epic chat, the page that offers it beside an Epic
        /// friend, its connection and its signing key. Off, the key is deleted from this device; Epic friends stay in the list.
        /// </summary>
        EpicChat,
        /// <summary>
        /// Legion Go 2: Settings → Controller → Quicker trackpad, the start of a stroke that Windows leaves out
        /// (TrackpadStart). Off, the trackpad is read by nobody and nothing is sent, whatever was chosen.
        /// </summary>
        QuickerTrackpad,
        /// <summary>
        /// Settings → Performance → Quick launch: the Turbo level and CPU boost while a game starts. Putting CPU boost back
        /// after a crash is not held back (CpuBoost.TakeBackAfterCrash).
        /// </summary>
        QuickLaunch,
        /// <summary>Settings → Library → Preload game launchers: Steam and others started quietly after Scarlett.</summary>
        PreloadLaunchers,
        /// <summary>
        /// Games' updates that start by themselves on the charger (Settings → Library → Update games automatically, and a
        /// game's own choice in its Options). Updating by hand isn't part of it.
        /// </summary>
        AutomaticGameUpdates,
        /// <summary>
        /// Legion Go 2: Settings → Controller → Palm rejection: Windows' own off while Scarlett runs, and Scarlett's own
        /// counting in the log what it would ignore (PalmWatch). Off, Windows' setting is given back and nothing is counted.
        /// </summary>
        TrackpadPalmRejection,
        /// <summary>
        /// The mouse wheel as a button's secondary function (Wheel up, Wheel down), and on the ROG Allys the triggers kept
        /// from the game while a Secondary-function paddle is held. Off, a saved wheel does nothing and isn't shown, and the
        /// triggers' mapping on the controller is never written, other than to put it back.
        /// </summary>
        MouseWheelSecondary,
        /// <summary>
        /// Enhanced sleep on a PC whose power button Scarlett doesn't know (Sleep.SleepAbilities): Settings → Sleep, and
        /// games suspended before a sleep Scarlett starts. Off, nothing of it runs there. The Allys and the Legion Go
        /// line-up have Enhanced sleep on both channels.
        /// </summary>
        EnhancedSleepOtherPcs,
        /// <summary>
        /// Windows' own power mode and its EPP as a CPU / GPU balance (Power.WindowsPower): Settings → Performance → Windows
        /// power, the menu's card, two Quick access tiles and the Command Center widget's. Off, neither is read, shown or
        /// written, also not as Scarlett takes control or a power plan changes. What was chosen stays in Windows.
        /// </summary>
        WindowsPower,
    }

    internal static partial class ExperimentalFeatures
    {
        /// <summary>Every feature on the Experimental channel only, in the order the list above gives them.</summary>
        internal static IReadOnlyList<ExperimentalFeature> All { get; } = Enum.GetValues<ExperimentalFeature>();

        /// <summary>Whether the feature is on for a player on this channel: only on Experimental.</summary>
        internal static bool IsOn(ExperimentalFeature feature, UpdateChannel channel) =>
            channel == UpdateChannel.Experimental && Enum.IsDefined(feature);

        /// <summary>The channel a saved setting names: "experimental" or anything else (nothing saved: Stable).</summary>
        internal static UpdateChannel ChannelFrom(string? saved) =>
            string.Equals(saved?.Trim(), SavedExperimental, StringComparison.OrdinalIgnoreCase) ? UpdateChannel.Experimental : UpdateChannel.Stable;

        /// <summary>How a channel is saved: null for Stable (the default), "experimental".</summary>
        internal static string? Saved(UpdateChannel channel) => channel == UpdateChannel.Experimental ? SavedExperimental : null;

        private const string SavedExperimental = "experimental";
    }
}
