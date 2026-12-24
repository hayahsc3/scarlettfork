using Scarlett.Models;
using Scarlett.Services;
using System;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// What the menu shows for the player's own Lossless Scaling, one wording for both places it is shown: the full menu's
    /// Lossless Scaling card (ShellPage.LosslessScaling.cs) and the card's Command Center tile (GameMenuSurface.LosslessTile.cs).
    /// </summary>
    internal static class LosslessMenuText
    {
        /// <summary>A frame generation choice: Off, or the multiplier ("2×").</summary>
        public static string FrameGenLabel(int multiplier) => multiplier > 0 ? $"{multiplier}×" : L10n.Get("Off");

        /// <summary>An LSFG version by its name ("LSFG 4").</summary>
        public static string LsfgLabel(int lsfg) => $"LSFG {lsfg}";

        /// <summary>A choice on the tile: with an LSFG version to tell apart, "LSFG 4 · 2×"; Off stays Off.</summary>
        public static string FrameGenLabel(int multiplier, int? lsfg) =>
            multiplier > 0 && lsfg is int v ? $"{LsfgLabel(v)} · {FrameGenLabel(multiplier)}" : FrameGenLabel(multiplier);

        /// <summary>The choice the row or tile stands on: the one Scarlett is switching to while it works, else what it has on for the game.</summary>
        public static int ShownFrameGen(Game game, IntPtr window) =>
            LosslessScaling.FrameGenStatusFor(game) is { Busy: true } busy ? busy.Target : LosslessScaling.ActiveFrameGen(game, window);

        /// <summary>
        /// The choice picked with ‹ ›, else the one Scarlett is switching to (shown as the value while it works), else how
        /// the last switch failed (for a minute), else what Scarlett has on for the game.
        /// </summary>
        /// <param name="lsfg">The LSFG version to name with it, or null to leave it out (the card has a row of its own for it).</param>
        public static string FrameGenValue(Game game, IntPtr window, int? pick, int? lsfg = null)
        {
            if (pick is int p) return FrameGenLabel(p, lsfg);
            var status = LosslessScaling.FrameGenStatusFor(game);
            if (status is { Busy: true }) return FrameGenLabel(status.Target, lsfg);
            int active = LosslessScaling.ActiveFrameGen(game, window);
            if (status != null)
                return status.Problem switch
                {
                    LosslessFrameGenProblem.CouldNotClose => L10n.Get("LosslessCouldNotClose"),
                    LosslessFrameGenProblem.SettingsUnchanged => L10n.Get("LosslessSettingsUnchanged"),
                    LosslessFrameGenProblem.DidNotStart => L10n.Get("LosslessDidNotStart"),
                    LosslessFrameGenProblem.NotInFront => L10n.Get("LosslessGameNotInFront"),
                    LosslessFrameGenProblem.NoShortcut => L10n.Get("LosslessCantPressShortcut"),
                    _ => FrameGenLabel(active, lsfg),
                };
            return FrameGenLabel(active, lsfg);
        }

        /// <summary>What Scarlett last did for the game in front ("" for nothing yet): it can't see whether Lossless Scaling is scaling.</summary>
        public static string ScaleValue(Game game, IntPtr window)
        {
            var (outcome, toScale) = LosslessScaling.LastFor(game, window);
            return outcome switch
            {
                LosslessOutcome.Asked => L10n.Get(toScale ? "LosslessAskedToScale" : "LosslessAskedToStop"),
                LosslessOutcome.DidNotStart => L10n.Get("LosslessDidNotStart"),
                LosslessOutcome.NotInFront => L10n.Get("LosslessGameNotInFront"),
                LosslessOutcome.NoShortcut => L10n.Get("LosslessCantPressShortcut"),
                LosslessOutcome.AlreadyScaling => L10n.Get("LosslessLooksScaled"),
                _ => "",
            };
        }
    }
}
