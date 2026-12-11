using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Theming;
using System;

namespace Scarlett.Controls
{
    /// <summary>
    /// Sleep when idle's warning, "Going to sleep in 30 s" counting down over everything (a game or Scarlett itself),
    /// at the top of the screen. A non-activating, click-through <see cref="GameSurfaceWindow"/>, as the achievement
    /// pop-ups use: it never takes focus or input from the game. UI thread only.
    /// </summary>
    internal sealed class IdleSleepNotice
    {
        // Design units (the Interface size scales them), and the achievement pop-ups' distance from the edges.
        private const double NoticeWidth = 400, NoticeHeight = 76;
        private static double Edge => Metrics.AchievementPopup.Edge;
        private static double Side => Metrics.AchievementPopup.Side;

        /// <summary>
        /// The countdown came up (true) or went (false). Scarlett's other notifications (<see cref="ShellNotice"/>) share
        /// its spot and wait hidden under it.
        /// </summary>
        public static event Action<bool>? CoverChanged;

        private GameSurfaceWindow? _window;
        private TextBlock? _title;
        private int _shownSeconds = -1;

        public bool Showing { get; private set; }

        /// <summary>Show the notice (or update it) with this many seconds left. False when it couldn't be shown (logged).</summary>
        public bool Show(int seconds)
        {
            if (Showing && _title != null)
            {
                if (seconds != _shownSeconds) _title.Text = L10n.Format("IdleSleepNotice0", seconds);
                _shownSeconds = seconds;
                return true;
            }
            try
            {
                _window ??= new GameSurfaceWindow(clickThrough: true);
                _window.Content = Build(seconds);
                _shownSeconds = seconds;
                // Over whatever is in front, on its display; Scarlett's own window when nothing is.
                var front = LaunchMonitor.Foreground;
                _window.ShowPopup(front != IntPtr.Zero ? front : App.MainHwnd, NoticeWidth, NoticeHeight, AchievementPopupLook.Top, Edge, Side);
                Showing = true;
                CoverChanged?.Invoke(true);
                return true;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Sleep] idle sleep notice unavailable: {ex.Message}");
                return false;
            }
        }

        public void Hide()
        {
            if (!Showing) return;
            Showing = false;
            CoverChanged?.Invoke(false);
            _shownSeconds = -1;
            try
            {
                _window?.Hide();
                if (_window != null) _window.Content = null;
            }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] hiding the idle sleep notice failed: {ex.Message}"); }
            _title = null;
        }

        private UIElement Build(int seconds)
        {
            _title = NoticeCard.Title(L10n.Format("IdleSleepNotice0", seconds), NoticeKind.Info);
            _title.TextWrapping = TextWrapping.NoWrap;
            _title.MaxLines = 1;
            var lines = new StackPanel { Spacing = 2, Children = { _title, NoticeCard.Hint(L10n.Get("IdleSleepNoticeHint")) } };
            var body = NoticeCard.Build(NoticeKind.Info, lines, "\uE708"); // a moon
            body.Width = NoticeWidth;
            body.Height = NoticeHeight;
            // On a transparent ground, so only its own shape shows.
            var strip = new Grid { Background = new SolidColorBrush(Colors.Transparent) };
            strip.Children.Add(body);
            return strip;
        }
    }
}
