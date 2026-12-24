using Scarlett.Services;
using static Scarlett.Surfaces.GameMenuState;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// What the developer frame-time walks (ShellPage.PerfPilot) read of the menu, and the one thing they change: the
    /// volume they adjusted on the sliders, put back as it was. Nothing here is used outside a walk.
    /// </summary>
    internal sealed partial class GameMenuSurface
    {
        /// <summary>The tab showing, by its key in the strip ("game", "system"), for a walk's segment names.</summary>
        internal string WalkTab => _model.TabKey ?? "none";

        /// <summary>The tab RB goes to from here, by its key.</summary>
        internal string WalkNextTab => ScarlettMenu.Next(_model.StripCount, _model.TabIndex, +1) is int i and >= 0 ? _model.Strip[i] : "none";

        /// <summary>How many tabs the strip has now, so a walk goes round them all once.</summary>
        internal int WalkTabCount => _model.StripCount;

        /// <summary>The cursor is on the brightness and volume sliders.</summary>
        internal bool WalkOnLevels => _levels.Focused;

        /// <summary>The slider under the cursor, and whether it is held, for the walk's log.</summary>
        internal string WalkLevelsAt => _levels.At is { } at ? $"{at}{(_levels.Held ? " held" : "")}" : "none";

        /// <summary>The sliders showing, top to bottom, for the walk's log.</summary>
        internal string WalkLevelsShown => string.Join(" + ", _levels.Shown);

        /// <summary>The volume and brightness as the menu's state has them (null: not read yet, or not reported).</summary>
        internal (double? Volume, double? Brightness, bool? Muted) WalkLevels()
        {
            if (_menuState is not { } st) return (null, null, null);
            return (MenuVolume(st), MenuBrightness(st), Bool(Obj(st, "sys"), "mute"));
        }

        /// <summary>
        /// The volume back at <paramref name="volume"/>, as a slider sends it, wherever the walk left it and whether or
        /// not the menu is still open; it goes out after any step still on its way. To the whole percent, all the menu
        /// knows of it.
        /// </summary>
        internal void WalkPutVolumeBack(double volume)
        {
            int v = (int)System.Math.Round(volume);
            Local(s => Sub(s, "sys")["vol"] = v);
            SendLevel(LevelSlider.Volume, v);
        }

        /// <summary>How the menu showing now is presented, for the walk's log.</summary>
        internal string WalkPresentation =>
            !_menuOpen ? "closed"
            : _menuHome ? "over Home, in Scarlett's window"
            : _menuInQuickWindow ? "Quick access, in its own window"
            : _menuSeeThrough ? $"its own window over the game ({(_menuTakesFocus ? "taking the focus, the game running" : "the game frozen, keeping the focus")})"
            : $"in Scarlett's window, {(_menuCapture != null ? "a copy of the game behind it" : "no copy of the game")}";
    }
}
