using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Controls;
using Scarlett.Services;
using Scarlett.Surfaces.Themes;
using Scarlett.Theming;
using System;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Asks once whether the games the player starts may show on their Discord profile (DiscordPresence), the next time
    /// Home is in front with nothing over it after a game was played. Going back is a no, and once answered it isn't asked
    /// again: Settings → In game has the switch. Closed by anything but the player (Scarlett closing, a jump to another
    /// tab, a theme change), it is still unanswered and comes another time.
    /// </summary>
    internal sealed class DiscordPresenceQuestion
    {
        /// <summary>It comes up by itself: presses meant for Home under it are dropped for this long.</summary>
        private const int ReadFirstMs = 1000;

        private readonly IShellHost _host;
        private readonly ISurface _home;
        private readonly Func<bool> _busy;
        private readonly DispatcherQueueTimer _timer;
        private bool _open;

        /// <param name="home">Home, the only tab it is asked on.</param>
        /// <param name="busy">The welcome tour runs, or a game is on its way.</param>
        public DiscordPresenceQuestion(IShellHost host, ISurface home, Func<bool> busy, DispatcherQueue ui)
        {
            _host = host;
            _home = home;
            _busy = busy;
            _timer = ui.CreateTimer();
            // After what else coming to the front may open or ask (the control checks, the artwork offer).
            _timer.Interval = TimeSpan.FromSeconds(3);
            _timer.IsRepeating = false;
            _timer.Tick += (_, _) => Ask();
        }

        /// <summary>The page goes (a theme change builds another): nothing is asked on it any more.</summary>
        public void Stop() => _timer.Stop();

        /// <summary>Scarlett is in front: ask in a moment, if it is time to and Home is still free then.</summary>
        public void OfferSoon()
        {
            if (!_open && DiscordPresence.QuestionDue) _timer.Start();
        }

        private void Ask()
        {
            if (_open || !DiscordPresence.QuestionDue || !SettingsStore.Data.OnboardingCompleted || !_host.ShellVisible || !_host.LauncherIsActive
                || _host.ShowingTab != _home || _host.TopPanel != null || _host.PageOrMenuOpen || _busy()
                || ThemePreview.Active || Services.Sleep.SleepCoordinator.Active || !GameSession.IsForeground(App.MainHwnd))
                return;
            _open = true;
            var panel = new PadPanel(PanelSide.Full, L10n.Get("Discord"), L10n.Get("DiscordShowsGameQuestion"))
            {
                Extra = new TextBlock
                {
                    Text = L10n.Get("DiscordShowsGameQuestionBody"),
                    FontSize = TypeRamp.Subtitle,
                    TextWrapping = TextWrapping.WrapWholeWords,
                    Margin = new Thickness(16, 0, 16, 20),
                }
            };
            bool? answer = null;
            void Answer(bool yes)
            {
                answer = yes;
                _host.ClosePanel();
            }
            panel.Back = () => Answer(false);
            long shown = Environment.TickCount64;
            panel.ExtraInput = button =>
            {
                if (Environment.TickCount64 - shown < ReadFirstMs) return true;
                if (button is not (PadButton.Menu or PadButton.View)) return false;
                Answer(false); // they close any panel, as B does
                return true;
            };
            panel.Closed += () =>
            {
                _open = false;
                if (answer is not { } yes) return;
                SettingsStore.Data.DiscordShowsGame = yes;
                SettingsStore.Save();
                DebugLogger.Log($"[Discord] asked whether to show games: {(yes ? "yes" : "no")}");
                _host.ShowToast(L10n.Get(yes ? "DiscordShowsGameOn" : "DiscordShowsGameOff"), NoticeKind.Info);
            };
            // The cursor starts on No: a press still meant for the game that just closed must not say yes.
            panel.List.SetRows(new[]
            {
                new PadRow { Label = L10n.Get("DiscordShowsGameYes"), Glyph = "\uE73E", Invoke = () => Answer(true) },
                new PadRow { Label = L10n.Get("DiscordShowsGameNo"), Glyph = "\uE711", Invoke = () => Answer(false) },
            }, 1);
            _host.OpenPanel(panel);
        }
    }
}
