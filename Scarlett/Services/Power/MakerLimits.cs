using System.Collections.Generic;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// The limits Armoury Crate uses on each ROG Ally (steady / slow / fast, W), one row per model and power source, so that
    /// a new reading changes one line. Allys only: Scarlett can't read them back there, while a Legion Go carries its own
    /// table (<see cref="LenovoWmi"/>). A model or power source without a row runs without boost, as every device did
    /// before: nothing here is a guess.
    ///
    /// Where the rows come from (facts only, no code from any of these projects):
    ///   the modes   ROG Xbox Ally X   https://www.notebookcheck.net/Full-screen-Xbox-experience-for-gaming-handhelds-Asus-ROG-Xbox-Ally-X-review.1139045.0.html
    ///               ROG Xbox Ally X20 https://notebookcheck.net/A-stunning-OLED-screen-Asus-ROG-Xbox-Ally-X20-Gaming-Handheld-Review.1425337.0.html
    ///               ROG Ally X        https://www.notebookcheck.net/Asus-ROG-Ally-X-Review-The-best-gaming-handheld-thanks-to-faster-RAM-and-a-huge-80-Wh-battery.865721.0.html
    ///               ROG Ally          https://www.notebookcheck.net/Asus-ROG-Ally-Z1-Extreme-Review-Gaming-handheld-with-120-Hz-display-and-AMD-Zen4.716680.0.html
    ///   the sliders of Armoury Crate's Manual mode (the most, and the bottom)
    ///               https://gitlab.com/asus-linux/asusctl/-/issues/564 and the Linux kernel's asus-armoury table
    /// None of them has been read by Scarlett's maintainer yet.
    ///
    /// Left out on purpose, until someone reads them on the device:
    ///   ROG Xbox Ally (RC73Y): only the steady watts were published, and ASUS says it settles at its slow limit instead.
    ///   ROG Xbox Ally X20: its slow limits. Each stands at its steady watts below, so only the fast boost is in use.
    ///   ROG Ally X: Silent. The review gives two numbers for it, not three, so it stands level.
    /// </summary>
    internal static class MakerLimits
    {
        private const PowerSource Battery = PowerSource.Battery, Plugged = PowerSource.Plugged;
        private const LimitBasis Published = LimitBasis.Published;

        private static BoostLimits W(int steady, int slow, int fast) => new(steady, slow, fast);

        private static readonly Dictionary<(string Board, PowerSource Source), BoostTable> Allys = new()
        {
            //                                                 Silent         Performance    Turbo          The most       The bottom
            [("RC73X", Battery)] = new(Published, W(13, 19, 23), W(17, 24, 30), W(25, 30, 35), W(35, 45, 55), W(7, 13, 19)),
            [("RC73X", Plugged)] = new(Published, W(13, 19, 23), W(17, 24, 30), W(35, 45, 55), W(35, 45, 55), W(7, 14, 19)),
            [("RC74X", Battery)] = new(Published, W(13, 13, 23), W(17, 17, 30), W(25, 25, 35), W(35, 35, 55)),
            [("RC74X", Plugged)] = new(Published, W(13, 13, 23), W(17, 17, 30), W(35, 35, 55), W(35, 35, 55)),
            [("RC72L", Battery)] = new(Published, W(13, 13, 13), W(17, 24, 29), W(25, 30, 35), W(25, 30, 35)),
            [("RC72L", Plugged)] = new(Published, W(13, 13, 13), W(17, 24, 29), W(30, 43, 53), W(30, 43, 53)),
            [("RC71L", Battery)] = new(Published, W(10, 14, 17), W(15, 20, 25), W(25, 30, 35), W(25, 30, 35), W(7, 15, 15)),
            [("RC71L", Plugged)] = new(Published, W(10, 14, 17), W(15, 20, 25), W(30, 43, 53), W(30, 43, 53), W(7, 15, 15)),
        };

        /// <summary>The limits Armoury Crate uses on this Ally (<see cref="AllyModel.BoardPrefix"/>), or null where they aren't known.</summary>
        internal static BoostTable? Ally(string board, PowerSource source) => Allys.TryGetValue((board, source), out var table) ? table : null;
    }
}
