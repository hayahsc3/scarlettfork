using Scarlett.Models;
using Scarlett.Services;
using System;
using System.Collections.Generic;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The Command Center board's Lossless Scaling tile (GameMenuViewModel.LosslessTile), beside a library game where the
    /// player's own Lossless Scaling is installed. Where Scarlett can change its settings the tile is its frame generation,
    /// as the full menu's Lossless Scaling card has it: A holds the tile, ‹ › picks Off, 2×, 3× or 4×, and A lets go and
    /// applies it (back to the game; Lossless Scaling restarts with it); A and A again with nothing picked turns Off to 2×
    /// and any multiplier off. Where Lossless Scaling has LSFG 4 the value names the version ("LSFG 4 · 2×"), and the steps go
    /// on past 4× with the other version (LosslessScalingRules.TileChoices). Wide it is a stepped slider, Normal its value over a thin bar. Where Scarlett can't change its
    /// settings, A presses its scale shortcut for the game, as the card's Scale this game row does.
    /// </summary>
    internal sealed partial class GameMenuSurface
    {
        /// <summary>The frame generation picked with ‹ › on the tile, applied as A lets go; null: none picked (each board build starts afresh).</summary>
        private (int Lsfg, int Multiplier)? _lsTileChoice;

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
            return new(glyph, name, _ => LosslessMenuText.FrameGenValue(game, GameWindow, _lsTileChoice?.Multiplier,
                    LosslessScaling.CanChooseLsfg(GameWindow) ? _lsTileChoice?.Lsfg ?? LosslessScaling.ShownLsfg(game, GameWindow) : null),
                ("2×", 1.0 / (LosslessScalingRules.FrameGenChoices.Length - 1)),
                Fraction: _ => { var (steps, at) = LosslessTileSteps(game); return at / (double)(steps.Count - 1); },
                Grab: dir => { var (steps, at) = LosslessTileSteps(game); _lsTileChoice = steps[Math.Clamp(at + Math.Sign(dir), 0, steps.Count - 1)]; },
                Commit: () => LosslessTileApply(game));
        }

        /// <summary>The tile's steps, and the one it stands on: the choice picked, else what it shows for the game.</summary>
        private (IReadOnlyList<(int Lsfg, int Multiplier)> Steps, int At) LosslessTileSteps(Game game)
        {
            int lsfg = LosslessScaling.ShownLsfg(game, GameWindow);
            var steps = LosslessScalingRules.TileChoices(lsfg, LosslessScaling.CanChooseLsfg(GameWindow));
            var (version, multiplier) = _lsTileChoice ?? (lsfg, LosslessMenuText.ShownFrameGen(game, GameWindow));
            return (steps, LosslessScalingRules.TileChoiceAt(steps, version, multiplier));
        }

        /// <summary>
        /// A as it lets go: the choice picked with ‹ ›, else Off to 2× or any multiplier to Off. Back to the game; Lossless
        /// Scaling is restarted with it once the card has gone.
        /// </summary>
        private void LosslessTileApply(Game game)
        {
            int x = _lsTileChoice?.Multiplier ?? LosslessScalingRules.ToggledFrameGen(LosslessMenuText.ShownFrameGen(game, GameWindow));
            // The version goes along only when it was picked: a multiplier alone keeps the one the game's profile has.
            int? lsfg = x > 0 && _lsTileChoice is { } pick && LosslessScaling.IsNewLsfg(game, GameWindow, pick.Lsfg) ? pick.Lsfg : null;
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
            LosslessScaling.SetFrameGen(game, window, x, TimeSpan.Zero, lsfg);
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
