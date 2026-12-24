using System;

namespace Scarlett.Services
{
    /// <summary>What <see cref="AmdSoftwareStart"/> does next.</summary>
    internal enum AmdStartStep
    {
        /// <summary>Start AMD Software now.</summary>
        Start,
        /// <summary>Look once more after <see cref="AmdSoftwareRules.Again"/>.</summary>
        LookAgain,
        /// <summary>Nothing until the running game ends.</summary>
        WhenGameEnds,
    }

    /// <summary>
    /// When AMD Software's background is started without the player asking, and how a graphics change the driver turned
    /// down is tried again. Kept free of Windows calls for the tests.
    /// </summary>
    internal static class AmdSoftwareRules
    {
        /// <summary>After Scarlett starts or the screen comes on: the rest of both goes first.</summary>
        internal static readonly TimeSpan First = TimeSpan.FromSeconds(15);

        /// <summary>A game is left alone this long after it came up: it is still loading.</summary>
        internal static readonly TimeSpan GameSettle = TimeSpan.FromSeconds(30);

        /// <summary>Between two looks while a game is on its way.</summary>
        internal static readonly TimeSpan Again = TimeSpan.FromSeconds(30);

        /// <summary>The waits before each new try of a change turned down with AMD Software's service running.</summary>
        internal static readonly TimeSpan[] Retries = { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4) };

        /// <summary>
        /// Never while a game is loading. With a game running only for a change its preset asked for and the driver turned
        /// down (<paramref name="changeWaits"/>): a start just to have RSR ready waits until the game has ended.
        /// </summary>
        internal static AmdStartStep Next(bool changeWaits, bool launching, bool gameRunning, TimeSpan sinceGameChanged)
        {
            if (launching) return AmdStartStep.LookAgain;
            if (!gameRunning) return AmdStartStep.Start;
            if (!changeWaits) return AmdStartStep.WhenGameEnds;
            return sinceGameChanged < GameSettle ? AmdStartStep.LookAgain : AmdStartStep.Start;
        }

        /// <summary>
        /// Writes the driver's frame rate limit; true when it took what was asked. The number goes first, so a driver that
        /// takes it (the Ally's) never applies its earlier one. The Legion Go 2's turns the number down while the limit is
        /// off, and takes it once it is on, the order of AMD's own sample: then the number is written again.
        /// </summary>
        internal static bool WriteLimit(bool? on, int? fps, Func<int, bool> number, Func<bool, bool> turn)
        {
            bool numberTaken = fps is not int f || number(f);
            if (on is not bool o) return numberTaken;
            bool turned = turn(o);
            if (!o) return turned; // off: a number kept for the next time isn't worth a refusal
            if (!numberTaken && turned && fps is int again) numberTaken = number(again);
            return turned && numberTaken;
        }
    }
}
