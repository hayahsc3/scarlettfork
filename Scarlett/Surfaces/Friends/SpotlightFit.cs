using System;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// How the picked friend's banner fits the panel it is in, whose width a theme decides: with the blades beside the page
    /// at a larger Interface size it is under half of what Scarlett Default gives it. The friend's name always has room; the
    /// buttons go under it, and their words get shorter, before it does. XAML-free, so the tests can hold it.
    /// </summary>
    /// <param name="Stacked">The buttons are on a line of their own, under the friend.</param>
    /// <param name="ShortWords">The play button says "Play", without the game (which is under the friend's name as well).</param>
    /// <param name="WideShade">The words reach across to the bright side of the game's art: the shade does too.</param>
    /// <param name="StatusLines">How many lines what the friend is doing may take: the strip has room for one.</param>
    /// <param name="Face">The size of the friend's picture.</param>
    internal readonly record struct SpotlightFit(bool Stacked, bool ShortWords, bool WideShade, int StatusLines, double Face, double Height)
    {
        /// <summary>The space beside the banner's words, on each side; between the picture, the name and the buttons; and between the buttons.</summary>
        public const double Side = 20, Gap = 14, ButtonGap = 8;
        /// <summary>The longest words on a button; more is cut with "…".</summary>
        public const double ButtonWords = 170;

        private const double StackBelow = 500, ShortWordsBelow = 640, ShortHintsBelow = 900;

        /// <param name="chatting">The conversation has the controller: the banner is a strip without buttons.</param>
        public static SpotlightFit For(double width, double height, bool chatting)
        {
            bool stacked = width < StackBelow && !chatting;
            double banner = Math.Floor(chatting ? Math.Clamp(height * 0.2, 76, 108) : Math.Clamp(height * 0.38, stacked ? 150 : 116, 210));
            // Under the friend there is the line of buttons as well: 40 and the space over it.
            double face = banner < (stacked ? 190 : 150) ? 48 : 72;
            return new(stacked, width < ShortWordsBelow, width < StackBelow, chatting ? 1 : 2, face, banner);
        }

        /// <summary>The width left for the friend's name beside <paramref name="buttons"/>, their width together.</summary>
        public double NameRoom(double width, double buttons) => width - 2 * Side - Face - Gap - (Stacked ? 0 : Gap + buttons);

        /// <summary>The page is too narrow for a line of hints that names the game.</summary>
        public static bool ShortHints(double pageWidth) => pageWidth > 0 && pageWidth < ShortHintsBelow;
    }
}
