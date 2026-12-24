using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Scarlett.Controls;
using Scarlett.Services;
using Scarlett.Surfaces;
using Scarlett.Surfaces.Recovery;
using System;
using Windows.System;
using Windows.UI.Core;

namespace Scarlett.Pages
{
    // Keys that are not one of the controller's buttons (PadKeyboard has those): Page Up, Page Down, Home and End in a list,
    // Ctrl+F for search, Esc out of a text box, and the keyboard's way to the recovery panel.
    public sealed partial class ShellPage
    {
        private const int PageRows = 8;

        private static bool KeyDownNow(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

        /// <summary>From a text box back to the page: its rows have the keys again.</summary>
        private void LeaveTextBox()
        {
            if (SearchEditing) { LeaveSearch(false); return; }
            OnScreenKeyboard.Hide();
            Focus(FocusState.Programmatic);
        }

        /// <summary>
        /// Page Up, Page Down, Home and End in the panel or Settings page on top, and Home and End in the Library. Page Up and
        /// Page Down are LT and RT too: a page that uses those keeps them. False: the key isn't for a list here.
        /// </summary>
        private bool JumpKey(VirtualKey key)
        {
            int rows = key switch
            {
                VirtualKey.PageUp => -PageRows,
                VirtualKey.PageDown => PageRows,
                VirtualKey.Home => -int.MaxValue,
                VirtualKey.End => int.MaxValue,
                _ => 0,
            };
            if (rows == 0 || _inputHeld || Services.Sleep.SleepCoordinator.Active || _recoveryCard?.IsOpen == true || _tour.TourActive
                || _surfaces.Modal != null) return false;
            var settings = ActiveSettings;
            var panel = settings?.ActivePage ?? (_panels.Count > 0 ? _panels[^1] : null);
            if (panel == null)
                return !_surfaces.Covered && ShowingTab == _librarySurface && Math.Abs((long)rows) > PageRows && _librarySurface.JumpToEnd(rows > 0);
            if (_surfaces.PanelsCovered) return false;
            if (key is VirtualKey.PageUp or VirtualKey.PageDown
                && panel.ExtraInput?.Invoke(key == VirtualKey.PageUp ? PadButton.LT : PadButton.RT) == true) return true;
            _ = settings != null ? settings.Jump(rows) : panel.List.Jump(rows);
            return true;
        }

        /// <summary>Ctrl+F: the search box of the page that shows; from a page without one, the Library's.</summary>
        private void SearchKey()
        {
            if (_inputHeld || Services.Sleep.SleepCoordinator.Active || _surfaces.Covered || _surfaces.Modal != null || _tour.TourActive
                || _recoveryCard?.IsOpen == true || SearchEditing) return;
            InputHints.Key();
            if (ShowingTab is not ISearchable) GoTo(ShellTabs.Library);
            if (ShowingTab is ISearchable) BeginSearch();
        }

        // ── V and M held: the recovery panel ───────────────────────────

        private readonly RecoveryHold _recoveryKeys = new();
        private DispatcherTimer? _recoveryKeysTimer;

        /// <summary>V and M are View and ≡, so holding both opens the recovery panel as it does on the controller. Looked at only from
        /// one of them being pressed until it is let go.</summary>
        private void WatchRecoveryKeys(VirtualKey key)
        {
            if (key is not (VirtualKey.V or VirtualKey.M) || !KeyDownNow(VirtualKey.V) || !KeyDownNow(VirtualKey.M)) return;
            if (_recoveryKeysTimer == null)
            {
                _recoveryKeysTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
                var timer = _recoveryKeysTimer;
                Lifetime.Defer(timer.Stop, "the recovery keys' timer");
                timer.Tick += (_, _) =>
                {
                    bool both = KeyDownNow(VirtualKey.V) && KeyDownNow(VirtualKey.M);
                    if (_recoveryKeys.Update(both, both && RecoveryHoldAllowed(), Environment.TickCount64)) OpenRecoveryPanel();
                    if (!both) timer.Stop();
                };
            }
            _recoveryKeysTimer.Start();
        }
    }
}
