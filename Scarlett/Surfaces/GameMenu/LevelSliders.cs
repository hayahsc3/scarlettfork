using System;
using System.Collections.Generic;

namespace Scarlett.Surfaces
{
    /// <summary>One of the menu's sliders: the screen's brightness or the volume.</summary>
    internal enum LevelSlider { Brightness, Volume }

    /// <summary>
    /// The brightness and volume sliders down the left of Quick access and of the in-game menu: which show, whether the
    /// menu's cursor is on one of them, and whether that one is held to be adjusted (A), as a slider tile is. Free of
    /// XAML, so it is tested; GameMenuSurface.Levels draws it and sends the values.
    /// </summary>
    internal sealed class LevelSliders
    {
        private IReadOnlyList<LevelSlider> _shown;

        /// <summary><paramref name="shown"/> until the menu's state says otherwise (<see cref="Show"/>).</summary>
        public LevelSliders(IReadOnlyList<LevelSlider> shown) => _shown = shown;

        /// <summary>The sliders that show, top to bottom.</summary>
        public IReadOnlyList<LevelSlider> Shown => _shown;

        /// <summary>The slider the cursor is on; null while it is in the menu.</summary>
        public LevelSlider? At { get; private set; }

        /// <summary>The cursor is on a slider; the menu's own cursor waits where it was.</summary>
        public bool Focused => At != null;

        /// <summary>The slider under the cursor is held: up and down change its level instead of moving.</summary>
        public bool Held { get; private set; }

        /// <summary>
        /// Brightness and Volume, or Volume alone: on a living-room PC, whose screen has no brightness to set, and while
        /// <paramref name="brightness"/> says the screen reports none.
        /// </summary>
        public static IReadOnlyList<LevelSlider> For(bool livingRoom, bool brightness) =>
            livingRoom || !brightness ? new[] { LevelSlider.Volume } : new[] { LevelSlider.Brightness, LevelSlider.Volume };

        /// <summary>Show these. A cursor on one that goes moves to the first left, letting go. False when nothing changed.</summary>
        public bool Show(IReadOnlyList<LevelSlider> sliders)
        {
            bool same = sliders.Count == _shown.Count;
            for (int i = 0; same && i < sliders.Count; i++) same = sliders[i] == _shown[i];
            if (same) return false;
            _shown = sliders;
            if (At is { } at && IndexOf(at) < 0)
            {
                At = sliders[0];
                Held = false;
            }
            return true;
        }

        /// <summary>The cursor comes onto this slider from the menu.</summary>
        public void Enter(LevelSlider slider)
        {
            if (IndexOf(slider) < 0) return;
            At = slider;
            Held = false;
        }

        /// <summary>The cursor is back in the menu.</summary>
        public void Leave()
        {
            At = null;
            Held = false;
        }

        /// <summary>The cursor goes to the slider under this one (negative: the one over it). False when there is none, or this one is held.</summary>
        public bool Move(int dir)
        {
            if (At is not { } at || Held || dir == 0) return false;
            int to = IndexOf(at) + Math.Sign(dir);
            if (to < 0 || to >= _shown.Count) return false;
            At = _shown[to];
            return true;
        }

        /// <summary>The slider under the cursor is held, to be adjusted.</summary>
        public void Hold() => Held = At != null;

        /// <summary>It is let go; the cursor stays on it.</summary>
        public void LetGo() => Held = false;

        private int IndexOf(LevelSlider slider)
        {
            for (int i = 0; i < _shown.Count; i++)
                if (_shown[i] == slider) return i;
            return -1;
        }

        /// <summary>
        /// The level (0–100) a finger <paramref name="y"/> down a track <paramref name="height"/> tall points at. The fill
        /// is never shorter than the track is <paramref name="width"/> wide (<see cref="FillHeight"/>), so 0 and 100 sit
        /// half that in from the ends.
        /// </summary>
        public static int LevelAt(double y, double height, double width)
        {
            double room = height - width;
            if (!(room > 0)) return 0;
            return (int)Math.Round(Math.Clamp((height - width / 2 - y) / room, 0, 1) * 100);
        }

        /// <summary>How tall the fill is for a level: a dot as wide as the track at 0, the whole track at 100.</summary>
        public static double FillHeight(double level, double height, double width) =>
            Math.Min(height, width) + Math.Clamp(level, 0, 100) / 100 * Math.Max(0, height - width);
    }
}
