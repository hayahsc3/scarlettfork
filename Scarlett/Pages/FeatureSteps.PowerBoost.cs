using Microsoft.UI.Xaml;
using Scarlett.HostApi;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Power;
using Scarlett.Surfaces;
using Scarlett.Theming;

namespace Scarlett.Pages
{
    // 0.2.9's page: power levels boost for a while, based on the maker's own software, where Scarlett held them exactly
    // before. Everyone who updates gets it, so everyone is told once, with the way back beside it.
    internal sealed partial class FeatureSteps
    {
        /// <summary>The answer: true to stop boosting. Null until answered.</summary>
        private bool? _stopBoosting;

        /// <summary>
        /// Scarlett controls the power on a device whose limits can boost, or will once its helper is renewed (a Legion Go right
        /// after the update): the page comes only once, so it comes now.
        /// </summary>
        internal bool PowerBoostCanRun(bool livingRoom) =>
            !livingRoom && (_preview || (PowerService.Supported && PowerService.ScarlettControl && (PowerService.CanBoost || PowerService.HelperNeedsRenewal)));

        private UIElement RenderPowerBoost()
        {
            var page = Heading(L10n.Get("UpdateBoostTitle"), L10n.Format("UpdateBoostBody0", PowerService.MakersSoftware));
            page.Children.Add(OnboardingPage.Benefit(L10n.Get("UpdateBoostFaster"), L10n.Get("UpdateBoostFasterDescription")));
            page.Children.Add(OnboardingPage.Benefit(L10n.Get("UpdateBoostCost"), L10n.Get("UpdateBoostCostDescription")));
            page.Children.Add(OnboardingPage.Benefit(L10n.Get("UpdateBoostWatts"), L10n.Get("UpdateBoostWattsDescription")));
            if (IsLegion)
                page.Children.Add(OnboardingPage.Text(L10n.Get("UpdateBoostPluggedIn"), TypeRamp.Body, OnboardingPage.Muted));
            if (PowerService.HelperNeedsRenewal)
                page.Children.Add(OnboardingPage.Text(L10n.Get("UpdateBoostHelper"), TypeRamp.Body, OnboardingPage.Muted));
            bool stopped = _stopBoosting ?? SettingsStore.Data.StopBoosting;
            var keep = _host.AddAction(L10n.Get("UpdateBoostKeep"), () => Answer(false), primary: !stopped);
            var stop = _host.AddAction(L10n.Get("StopBoosting"), () => Answer(true), primary: stopped);
            _host.InitialFocus = stopped ? stop : keep;
            _host.AddBack();
            _host.SetHint(L10n.Format("UpdateBoostLater0", SettingsPlaces.Path(PerformanceSettingsPlace(), L10n.Get("StopBoosting"))));
            return page;

            void Answer(bool stopBoosting)
            {
                _stopBoosting = stopBoosting;
                DebugLogger.Log($"{_log} Stop boosting: {(stopBoosting ? "on" : "off")}");
                _host.Next();
            }
        }

        private void ApplyPowerBoost()
        {
            if (_stopBoosting is not { } stop) return;
            if (_preview) { DebugLogger.Log($"{_log} dev preview: Stop boosting left as it was ({(stop ? "on" : "off")} picked)"); return; }
            if (PowerService.SetStopBoosting(stop) is { } error) DebugLogger.Log($"{_log} Stop boosting not changed: {error}");
            else HostEvents.SettingChanged(nameof(ScarlettSettingsData.StopBoosting));
        }
    }
}
