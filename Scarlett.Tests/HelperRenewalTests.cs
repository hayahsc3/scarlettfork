using Scarlett.Services;
using Scarlett.Services.Devices;
using Scarlett.Services.Power;
using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Renewing Scarlett's helper on a Legion Go: choosing Scarlett again under Performance control has to start the handoff
    /// when the helper is an older one, and the line that says power limits don't boost yet shows only while that is why, and
    /// starts the same handoff with one press. The rules are run here; what needs Windows is checked in the source.
    /// </summary>
    public sealed class HelperRenewalTests
    {
        private const string Sid = "S-1-5-21-1004336348-1177238915-682003330-1001";
        private const string Rows = "Scarlett/Surfaces/Settings/Rows/PerformanceSettingsRows.cs";
        private const string Flow = "Scarlett/Surfaces/ControlSwitch/ControlSwitchFlow.cs";
        private const string Service = "Scarlett/Services/Power/PowerService.cs";
        private const string Menu = "Scarlett/Surfaces/GameMenu/GameMenuSurface.cs";
        private const string Card = "Scarlett/Surfaces/GameMenu/GameMenuSurface.CommandCenter.cs";

        private static string Source(string file) => File.ReadAllText(Path.Combine(LayoutCatalogTests.RepoRoot(), file));

        /// <summary>The source from <paramref name="start"/> up to the next <paramref name="end"/>.</summary>
        private static string Part(string file, string start, string end)
        {
            string text = Source(file);
            int at = text.IndexOf(start, StringComparison.Ordinal);
            Assert.True(at >= 0, $"{file}: no {start}");
            int to = text.IndexOf(end, at + start.Length, StringComparison.Ordinal);
            Assert.True(to > at, $"{file}: no {end} after {start}");
            return text[at..to];
        }

        private static ControlAppState LegionSpace(bool running) =>
            new(ControlSoftware.LegionSpace, "Legion Space", Installed: true, running, Scripted: true, Maker: true);

        /// <summary>
        /// The Go 2 of 24 December 2026: helper protocol 5, Scarlett already in control. Every step between the
        /// press on Scarlett and the file the handoff writes goes ahead, and afterwards the helper is no longer an older one.
        /// </summary>
        [Fact]
        public void ChoosingScarlettAgainRenewsAnOlderHelper()
        {
            int? installed = LegionHelperProtocol.VersionOf(LegionHelperProtocol.Marker + "5");
            Assert.Equal(5, installed);
            bool renew = HelperRenewal.Behind(installed);
            Assert.True(renew);

            // The list calls its Choose for the option already in use only when this says so.
            Assert.True(HelperRenewal.ChooseAgain(option: 0, othersToTurnOff: false, renew));
            // The switch goes ahead although Scarlett has the device already, with Legion Space off or running beside it.
            Assert.False(HelperRenewal.NothingToDo(force: false, toScarlett: true, scarlettControls: true, ownerIsTarget: false, othersToTurnOff: false, renew));
            foreach (bool running in new[] { false, true })
            {
                var apps = new[] { LegionSpace(running) };
                Assert.Null(ControlSoftware.Blocking(apps, target: null));
                Assert.Equal(ControlSwitchStep.Approve, ControlSoftware.Steps(apps, target: null, allyControls: false).First());
            }

            // The handoff ends the old helper and writes the current one in its place.
            string helper = LegionScripts.HelperScript(new LegionScripts.HelperSettings(LegionHelperProtocol.PipeName, Sid, LegionModel.MinWatts, 35, null));
            string change = LegionScripts.ChangeScript(false, "HANDHELD\\Player", @"C:\Program Files\Scarlett\helper.ps1", helper, "");
            Assert.Contains("Stop-ScheduledTask", change);
            Assert.Contains(helper, change);
            int? renewed = LegionHelperProtocol.VersionOf(helper.Split('\n')[0]);
            Assert.False(HelperRenewal.Behind(renewed));
            Assert.True(renewed >= LegionHelperProtocol.LimitsVersion);
        }

        [Fact]
        public void ChoosingScarlettAgainDoesNothingWithACurrentHelper()
        {
            Assert.False(HelperRenewal.Behind(LegionHelperProtocol.Version));
            Assert.False(HelperRenewal.ChooseAgain(option: 0, othersToTurnOff: false, needsRenewal: false));
            Assert.True(HelperRenewal.NothingToDo(force: false, toScarlett: true, scarlettControls: true, ownerIsTarget: false, othersToTurnOff: false, needsRenewal: false));
        }

        /// <summary>No helper at all is not an older one that serves: that is told apart elsewhere (LegionPower.HelperOutdated).</summary>
        [Fact]
        public void AMissingHelperIsNotAnOlderOne() => Assert.False(HelperRenewal.Behind(null));

        [Theory]
        // Going to another app is never held up or set off by Scarlett's helper.
        [InlineData(false, false, false, true, false, true, true)]
        [InlineData(false, false, false, true, true, false, false)]
        [InlineData(false, false, false, false, false, false, false)]
        // Between Scarlett and another app there is always something to do; so there is when control didn't hold.
        [InlineData(false, true, false, false, false, false, false)]
        [InlineData(false, false, true, false, false, false, false)]
        [InlineData(true, true, true, false, false, false, false)]
        public void OtherSwitchesGoAsBefore(bool force, bool toScarlett, bool scarlettControls, bool ownerIsTarget, bool others, bool renew, bool nothing) =>
            Assert.Equal(nothing, HelperRenewal.NothingToDo(force, toScarlett, scarlettControls, ownerIsTarget, others, renew));

        [Theory]
        [InlineData(0, true, false, true)]
        [InlineData(1, true, false, true)]
        [InlineData(1, false, true, false)]
        public void OnlyScarlettIsChosenAgainForItsHelper(int option, bool others, bool renew, bool again) =>
            Assert.Equal(again, HelperRenewal.ChooseAgain(option, others, renew));

        [Theory]
        [InlineData(true, false, true)]
        [InlineData(false, false, false)]
        [InlineData(true, true, false)]
        public void TheLineShowsOnlyWhileBoostingWaitsForTheHelper(bool renew, bool stopBoosting, bool shows) =>
            Assert.Equal(shows, HelperRenewal.BoostWaits(renew, stopBoosting));

        /// <summary>0.2.8 installed helper 6, on either channel: it goes on working, and the player is offered the one that boosts.</summary>
        [Fact]
        public void TheHelperOf028IsAnOlderOne()
        {
            Assert.True(HelperRenewal.Behind(6));
            Assert.False(HelperRenewal.Behind(7));
            Assert.Equal(LegionHelperProtocol.Version, LegionHelperProtocol.Needed);
        }

        /// <summary>The list, the switch and the service go by the rules above, and the list's Scarlett is the switch to Scarlett.</summary>
        [Fact]
        public void PerformanceControlGoesByTheseRules()
        {
            Assert.Contains("HelperRenewal.ChooseAgain(i, ToTurnOff(i).Count > 0, PowerService.HelperNeedsRenewal)", Source(Rows));
            Assert.Contains("_controlSwitch.SwitchControl(i == 0 ? null", Source(Rows));

            string prepare = Part(Service, "PrepareSwitchAsync(string? target, bool force, bool again = false)", "private static IReadOnlyList<ControlSwitchStep> StepsFor");
            Assert.Contains("bool renew = scarlett && HelperNeedsRenewal;", prepare);
            Assert.Contains("HelperRenewal.NothingToDo(force, scarlett, ScarlettControl, owner.Id == target, othersToTurnOff, renew)", prepare);
            Assert.Contains("PowerService.SwitchControlAsync(target, progress, again)", Part(Flow, "void SwitchControl(string? target)", "private async Task RunSwitchAsync"));
            Assert.Contains("HelperRenewal.Behind(_helperVersion)", Source("Scarlett/Services/Devices/Legion/LegionLink.cs"));
            Assert.Contains("LegionLink.HelperBehind", Part("Scarlett/Services/Power/LegionPower.cs", "public bool HelperOutdated", ";"));
        }

        /// <summary>
        /// The line is at the power levels in Settings, on Command Center and in the menu's Power card, only while boosting waits,
        /// and its press is the switch to Scarlett. That switch is started nowhere else for the helper's sake.
        /// </summary>
        [Fact]
        public void TheLineStartsTheSameSwitchWithOnePress()
        {
            Assert.Contains("if (PowerService.BoostWaitsForHelper) rows.Add(BoostWaitsRow());", Source(Rows));
            Assert.Contains("Invoke = () => _controlSwitch.SwitchControl(null)", Part(Rows, "private PadRow BoostWaitsRow()", "};"));
            Assert.Contains("if (PowerService.BoostWaitsForHelper && !_model.Editing && !_tourMenuShowing) column.Children.Add(NewBoostWaitsRow());", Source(Card));
            Assert.Contains("AddItem(el, 0, 0, UpdatePowerHelper)", Part(Card, "private Border NewBoostWaitsRow()", "return el;"));
            Assert.Contains("if (!PowerService.BoostWaitsForHelper || _tourMenuShowing) return;", Source(Menu));
            Assert.Contains("void IShellHost.UpdatePowerHelper() => _controlSwitchFlow.SwitchControl(null);", Source("Scarlett/Pages/ShellPage.Surfaces.cs"));

            // Never by itself: the menu has the call through to the host (named twice there) and the two rows that make it when pressed.
            static int Count(string text, string what) => text.Split(what).Length - 1;
            Assert.Equal(3, Count(Source(Menu), "UpdatePowerHelper"));
            Assert.Equal(1, Count(Source(Card), "UpdatePowerHelper"));
        }

        /// <summary>Over a game the progress window can't be seen, so notifications tell it; and either way the end says that limits boost.</summary>
        [Fact]
        public void TheEndSaysThatLimitsBoostNow()
        {
            string run = Part(Flow, "private async Task RunSwitchAsync", "private bool SayLimitsBoost");
            Assert.Contains("bool boostWaited = PowerService.BoostWaitsForHelper;", run);
            Assert.Contains("if (!switched) _host.ShowToast(NotChanged(), NoticeKind.Error);", run);
            Assert.Contains("else if (!SayLimitsBoost(boostWaited)) _host.ShowToast(success);", run);
            Assert.Contains("if (ok) SayLimitsBoost(boostWaited);", run);
            Assert.Contains("if (!waited || !PowerService.CanBoost) return false;", Part(Flow, "private bool SayLimitsBoost", "return true;"));
            Assert.Contains("the helper is renewed: power limits can boost now", Source(Service));
        }
    }
}
