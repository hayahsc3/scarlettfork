namespace Scarlett.Services
{
    /// <summary>What a click on a button hint presses. A hint of two buttons ("LB / RB", "←→") has a left and a right half.</summary>
    internal static class HintPress
    {
        /// <returns>The buttons of the hint's left and right half (the same for one button); null: nothing one click could mean ("↑↓").</returns>
        internal static (PadButton Left, PadButton Right)? Of(string glyph) => glyph switch
        {
            "A" or "A / B" => Both(PadButton.A),
            "B" or "← / B" => Both(PadButton.B),
            "X" => Both(PadButton.X),
            "Y" => Both(PadButton.Y),
            "≡" => Both(PadButton.Menu),
            "⧉" => Both(PadButton.View),
            "LB" => Both(PadButton.LB),
            "RB" => Both(PadButton.RB),
            "LT" => Both(PadButton.LT),
            "RT" => Both(PadButton.RT),
            "LB / RB" => (PadButton.LB, PadButton.RB),
            "LT / RT" => (PadButton.LT, PadButton.RT),
            "←→" => (PadButton.Left, PadButton.Right),
            _ => null,
        };

        private static (PadButton, PadButton) Both(PadButton button) => (button, button);
    }
}
