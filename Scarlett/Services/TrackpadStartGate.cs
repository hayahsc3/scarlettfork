using Scarlett.Models;
using Scarlett.Services.FrameLimiter;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services
{
    /// <summary>What <see cref="TrackpadStartGate"/> goes by, read at one moment. Null: not known (yet), which counts as no.</summary>
    /// <param name="Chosen">Settings → Controller → Quicker trackpad, or for counting unwanted touches the palm rejection switch.</param>
    /// <param name="Device">The handheld's id ("legion-go-2").</param>
    /// <param name="ScarlettScreen">One of Scarlett's own screens is in front (a menu over a game included).</param>
    /// <param name="DesktopControls">Desktop controls are on for what is in front.</param>
    /// <param name="FrontIsAdministrator">What is in front runs as administrator.</param>
    /// <param name="Feature">Which of the two is asked about: Quicker trackpad, or counting for palm rejection.</param>
    /// <param name="AntiCheat">A game with anti-cheat, or one that can't be told, is running or in front. One Quick Resume holds counts too.</param>
    /// <param name="AntiCheatSuspended">All anti-cheat near belongs to games Quick Resume holds, seen to be suspended (<see cref="TrackpadPlaceRules.OnlySuspended"/>).</param>
    internal readonly record struct TrackpadStartFacts(bool Chosen, UpdateChannel Channel, string? Device, bool ScarlettScreen,
        bool DesktopControls, bool? FrontIsAdministrator, bool? AntiCheat, ExperimentalFeature Feature = ExperimentalFeature.QuickerTrackpad,
        bool? AntiCheatSuspended = null);

    /// <summary>
    /// Where Quicker trackpad (<see cref="TrackpadStartRules"/>) sends movement: on a Legion Go 2, over Scarlett's own
    /// screens and while desktop controls are on. Nowhere else: no other game, nothing with anti-cheat near, and nothing
    /// run as administrator. With a game with anti-cheat suspended by Quick Resume it sends nothing either, and moves the
    /// pointer itself instead, over Scarlett's own screens only (<see cref="Places"/>). No Windows calls.
    /// </summary>
    internal static class TrackpadStartGate
    {
        /// <summary>The Go 2, the only pad this was measured on, by LegionModel's id.</summary>
        internal const string Go2 = "legion-go-2";

        /// <summary>The Go 2's controllers' trackpad: their USB numbers in each of their modes. (A first Legion Go can share them: <see cref="Offered"/> asks for the model too.)</summary>
        internal static bool IsPad(uint vendor, uint product) => vendor == 0x17EF && product is >= 0x61EB and <= 0x61EE;

        /// <summary>Whether the setting is there at all: the Experimental channel, on a Go 2.</summary>
        internal static bool Offered(UpdateChannel channel, string? device, ExperimentalFeature feature = ExperimentalFeature.QuickerTrackpad) =>
            device == Go2 && ExperimentalFeatures.IsOn(feature, channel);

        /// <summary>The part that is known at once; only then are the last two facts worth finding out.</summary>
        internal static bool Here(TrackpadStartFacts facts) =>
            facts.Chosen && Offered(facts.Channel, facts.Device, facts.Feature) && (facts.ScarlettScreen || facts.DesktopControls);

        /// <summary>Whether movement may be sent now.</summary>
        internal static bool On(TrackpadStartFacts facts) => Why(facts) == null;

        /// <summary>
        /// Whether Scarlett may put the pointer in its new place itself, without sending any movement: over its own screens,
        /// while the only games with anti-cheat are suspended. Never together with <see cref="On"/>, and not for counting.
        /// </summary>
        internal static bool Places(TrackpadStartFacts facts) =>
            Here(facts) && facts.Feature == ExperimentalFeature.QuickerTrackpad && facts.ScarlettScreen && !facts.DesktopControls
            && facts.FrontIsAdministrator == false && facts.AntiCheat == true && facts.AntiCheatSuspended == true;

        /// <summary>Why not, for the log; null when it may.</summary>
        internal static string? Why(TrackpadStartFacts facts) =>
            !facts.Chosen ? "switched off"
            : !Offered(facts.Channel, facts.Device, facts.Feature) ? "not offered here"
            : !Here(facts) ? "neither Scarlett nor desktop controls"
            : facts.FrontIsAdministrator != false ? "the program in front runs as administrator, or can't be told"
            : facts.AntiCheat != false ? "a game with anti-cheat is running, or can't be told"
            : null;

        /// <summary>
        /// A game with anti-cheat, or one whose files can't be looked at, is among the games running, or an anti-cheat or a
        /// protected game Scarlett doesn't have in the library is among the programs.
        /// </summary>
        internal static bool AntiCheatNear(IEnumerable<AntiCheatFacts> games, IReadOnlyCollection<string> programs) =>
            games.Any(game => AntiCheatCheck.Decide(game with { Processes = programs }).Refuse)
            || programs.Any(program => AntiCheatCheck.MatchProcess(program, riotGame: false) != null
                || AntiCheatCheck.ListEntry(GameSource.Manual, "", program + ".exe") != null);
    }
}
