using Microsoft.UI.Xaml;
using System;

namespace Scarlett.Controls
{
    /// <summary>
    /// Two quick clicks on what takes one click to select and another to open (rows, tiles), or a step for every click (the
    /// arrows of a number). Windows reports the second of two quick clicks as DoubleTapped and not as Tapped, so with Tapped
    /// alone it was lost: a double click only selected, and an arrow clicked fast stepped half as often.
    /// </summary>
    internal static class QuickTaps
    {
        /// <param name="tap">
        /// What a click does; true when a quick second one is to count too. False where the first already opened or switched
        /// something, so a double click by habit doesn't do it twice.
        /// </param>
        /// <param name="take">The click is this element's alone: what it is in doesn't get it.</param>
        internal static void OnTaps(this UIElement element, Func<bool> tap, bool take = false) => element.OnTaps(_ => tap(), take);

        /// <param name="tap">As above; told whether one click opens (<see cref="MouseChoice.Opens"/>).</param>
        internal static void OnTaps(this UIElement element, Func<bool, bool> tap, bool take = false)
        {
            bool again = false;
            element.Tapped += (_, e) =>
            {
                if (take) e.Handled = true;
                again = tap(MouseChoice.Opens(e.PointerDeviceType));
            };
            element.DoubleTapped += (_, e) =>
            {
                if (take) e.Handled = true;
                if (again) again = tap(MouseChoice.Opens(e.PointerDeviceType));
            };
        }
    }
}
