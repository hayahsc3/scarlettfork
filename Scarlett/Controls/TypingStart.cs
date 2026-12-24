using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Services;

namespace Scarlett.Controls
{
    /// <summary>
    /// A page with a text box, opened by someone at a keyboard: it starts in the box, or the first letters typed would act as
    /// Scarlett's buttons (x, y, q, e, m and v do). Esc or Tab goes to the rows. With a controller the rows have the cursor.
    /// </summary>
    internal static class TypingStart
    {
        internal static T StartsTyping<T>(this T box) where T : Control
        {
            if (!InputHints.KeysInUse) return box;
            void Loaded(object sender, RoutedEventArgs e)
            {
                box.Loaded -= Loaded;
                // After the page took the focus for its rows.
                box.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
                {
                    if (!box.IsLoaded || !box.Focus(FocusState.Programmatic)) return;
                    if (box is TextBox text) text.Select(text.Text.Length, 0);
                });
            }
            box.Loaded += Loaded;
            return box;
        }
    }
}
