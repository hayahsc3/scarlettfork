using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Sleep;
using Scarlett.Surfaces;
using Scarlett.Theming;
using System;
using System.Threading.Tasks;

namespace Scarlett.Pages
{
    // The device couldn't come back from hibernate: said once, at the next start (Hibernation, HibernateWatch).
    public sealed partial class ShellPage
    {
        private bool _tellingFailedHibernate;

        /// <summary>
        /// When Scarlett comes to the front after a failed resume: why the suspended games are gone, and that Hibernate is
        /// off now, with a way to turn it on again as it was. With something else open it waits for the next time.
        /// </summary>
        private async Task TellFailedHibernateAsync()
        {
            if (_tellingFailedHibernate || !SettingsStore.Data.OnboardingCompleted) return;
            _tellingFailedHibernate = true;
            try
            {
                if (!await Hibernation.FailedResumeToTellAsync()) return;
                IShellHost host = this;
                if (!_shellActive || _tour.TourActive || host.TopPanel != null || _gameMenu.IsOpen || _gamePage.IsOpen || _controlSwitch.Window != null) return;
                string mode = Hibernation.FailedResumeTold();
                bool canTurnOn = mode != HibernatePlanner.Off && Hibernation.Available;

                var p = new PadPanel(PanelSide.Right, L10n.Get("Sleep"), L10n.Get("HibernateFailedTitle"), 480)
                {
                    // Not a row's detail: a row that can't be chosen shows only its first line.
                    Extra = new TextBlock
                    {
                        Text = L10n.Get("HibernateFailedDescription"), FontSize = TypeRamp.BodyLarge, TextWrapping = TextWrapping.WrapWholeWords,
                        Foreground = new SolidColorBrush(Palette.Text), Margin = new Thickness(16, 0, 16, 16),
                    },
                };
                var rows = new System.Collections.Generic.List<PadRow>
                {
                    new() { Label = L10n.Get("HibernateFailedKeepOff"), Glyph = "\uE711", Invoke = host.ClosePanel },
                };
                if (canTurnOn)
                    rows.Add(new PadRow
                    {
                        Label = L10n.Get("HibernateFailedTurnOn"), Glyph = "\uE708", Detail = L10n.Get("HibernateFailedTurnOnDescription"),
                        Invoke = () =>
                        {
                            SettingsStore.Data.Hibernate = mode;
                            SettingsStore.Save();
                            Hibernation.Apply();
                            host.ClosePanel();
                        },
                    });
                p.List.SetRows(rows, 0);
                p.SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("HibernateFailedKeepOff")));
                host.OpenPanel(p);
            }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] hibernate: telling about the failed resume failed: {ex.Message}"); }
            finally { _tellingFailedHibernate = false; }
        }
    }
}
