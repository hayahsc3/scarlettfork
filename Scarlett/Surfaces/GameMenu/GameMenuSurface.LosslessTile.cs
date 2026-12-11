using Scarlett.Models;
using Scarlett.Services;
using System;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The Command Center board's Lossless Scaling tile (GameMenuViewModel.LosslessTile), beside a library game where the
    /// player's own Lossless Scaling is installed. Where Scarlett can change its settings the tile is its frame generation,
    /// as the full menu's Lossless Scaling card has it: A holds the tile, ‹ › picks Off, 2×, 3× or 4×, and A lets go and
    /// applies it (back to the game; Lossless Scaling restarts with it); A and A again with nothing picked turns Off to 2×
    /// and any multiplier off. Wide it is a stepped slider, Normal its value over a thin bar. Where Scarlett can't change its
    /// settings, A presses its scale shortcut for the game, as the card's Scale this game row does.
    /// </summary>
    internal sealed partial class GameMenuSurface
    {
        /// <summary>The frame generation picked with ‹ › on the tile, applied as A lets go; null: none picked (each board build starts afresh).</summary>
        private int? _lsTileChoice;

        /// <summary>The tile's name: the app's own, as its card has it.</summary>
        private const string LosslessTileName = "Lossless Scaling";

        /// <summary>The tile's spec, or null (no library game in front: it isn't drawn).</summary>
        private QuickTileSpec? LosslessTileSpec()
        {
            if (_menuGame is not { } game) return null;
            const string glyph = "";
            const string name = LosslessTileName;
            if (!LosslessScaling.SettingsEditable)
                return new(glyph, name, _ => LosslessMenuText.ScaleValue(game, GameWindow) is { Length: > 0 } said ? said : L10n.Get("LosslessScaleThisGame"),
                    (L10n.Get("LosslessScaleThisGame"), null), Toggle: () => LosslessTileScale(game));
            int top = LosslessScalingRules.FrameGenChoices.Length - 1;
            return new(glyph, name, _ => LosslessMenuText.FrameGenValue(game, GameWindow, _lsTileChoice), ("2×", 1.0 / top),
                Fraction: _ => Array.IndexOf(LosslessScalingRules.FrameGenChoices,
                    LosslessScalingRules.FrameGenChoice(_lsTileChoice ?? LosslessMenuText.ShownFrameGen(game, GameWindow))) / (double)top,
                Grab: dir => _lsTileChoice = LosslessScalingRules.SteppedFrameGen(_lsTileChoice ?? LosslessMenuText.ShownFrameGen(game, GameWindow), dir),
                Commit: () => LosslessTileApply(game));
        }

        /// <summary>
        /// A as it lets go: the choice picked with ‹ ›, else Off to 2× or any multiplier to Off. Back to the game; Lossless
        /// Scaling is restarted with it once the card has gone.
        /// </summary>
        private void LosslessTileApply(Game game)
        {
            int x = _lsTileChoice ?? LosslessScalingRules.ToggledFrameGen(LosslessMenuText.ShownFrameGen(game, GameWindow));
            _lsTileChoice = null;
            var shortcut = LosslessScaling.Shortcut;
            if (x > 0 && shortcut.Combo == 0)
            {
                ShowToast(L10n.Format("LosslessShortcutUnsupported0", shortcut.Raw ?? ""), NoticeKind.Error);
                ApplyMenuState();
                return;
            }
            var window = GameWindow;
            ResumeFromMenu();
            LosslessScaling.SetFrameGen(game, window, x, TimeSpan.Zero);
        }

        /// <summary>Back to the game, then press Lossless Scaling's shortcut once the card has gone.</summary>
        private void LosslessTileScale(Game game)
        {
            var shortcut = LosslessScaling.Shortcut;
            if (shortcut.Combo == 0)
            {
                ShowToast(L10n.Format("LosslessShortcutUnsupported0", shortcut.Raw ?? ""), NoticeKind.Error);
                return;
            }
            var window = GameWindow;
            ResumeFromMenu();
            LosslessScaling.Ask(game, window, auto: false, TimeSpan.FromMilliseconds(700));
        }
    }
}
