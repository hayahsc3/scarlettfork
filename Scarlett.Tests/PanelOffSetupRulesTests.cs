using Scarlett.Services.Sleep;
using Xunit;
using R = Scarlett.Services.Sleep.PanelOffSetupRules;

namespace Scarlett.Tests
{
    public sealed class PanelOffSetupRulesTests
    {
        private static PanelOffInstall Install(bool tasks = false, bool device = false, bool marker = false, string? version = null, int? layout = null) =>
            new(tasks, device, marker, version, layout);

        private static readonly PanelOffInstall Current = Install(true, true, true, R.DriverVersion, R.Layout);

        [Fact]
        public void ThisVersionsSetUpIsSetUp() =>
            Assert.Equal(PanelOffSetupState.SetUp, R.State(true, Current));

        [Fact]
        public void NothingInstalledIsNotSetUp() =>
            Assert.Equal(PanelOffSetupState.NotSetUp, R.State(true, Install()));

        [Fact]
        public void NotOfferedWinsOverEverything()
        {
            Assert.Equal(PanelOffSetupState.NotOffered, R.State(false, Current));
            Assert.Equal(PanelOffSetupState.NotOffered, R.State(false, Install()));
        }

        [Fact]
        public void SomeoneElsesDeviceIsNeverTouched()
        {
            var foreign = Install(device: true);
            Assert.True(R.Foreign(foreign));
            Assert.Equal(PanelOffSetupState.NotOffered, R.State(true, foreign));
        }

        [Fact]
        public void TheHandSetUpWorksButNeedsAnUpdate()
        {
            var byHand = Install(tasks: true, device: true);
            Assert.False(R.Foreign(byHand));
            Assert.Equal(PanelOffSetupState.NeedsUpdate, R.State(true, byHand));
            Assert.True(R.Usable(R.State(true, byHand)));
        }

        [Fact]
        public void ADeviceWithScarlettsMarkerIsScarletts()
        {
            // A run cut short after the device was created: the marker keeps it Scarlett's, and half of it is none.
            var cutShort = Install(device: true, marker: true);
            Assert.False(R.Foreign(cutShort));
            Assert.Equal(PanelOffSetupState.NotSetUp, R.State(true, cutShort));
        }

        [Theory]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public void HalfInstalledIsNotSetUp(bool tasks, bool device) =>
            Assert.Equal(PanelOffSetupState.NotSetUp, R.State(true, Install(tasks, device, marker: true, R.DriverVersion, R.Layout)));

        [Fact]
        public void AnOlderDriverOrLayoutNeedsAnUpdate()
        {
            Assert.Equal(PanelOffSetupState.NeedsUpdate, R.State(true, Current with { DriverVersion = "26.1.0.1" }));
            Assert.Equal(PanelOffSetupState.NeedsUpdate, R.State(true, Current with { Layout = R.Layout - 1 }));
            Assert.Equal(PanelOffSetupState.NeedsUpdate, R.State(true, Current with { DriverVersion = null, Layout = null }));
        }

        [Theory]
        [InlineData(PanelOffSetupState.NotOffered, false, false)]
        [InlineData(PanelOffSetupState.NotSetUp, false, true)]
        [InlineData(PanelOffSetupState.NeedsUpdate, true, true)]
        [InlineData(PanelOffSetupState.SetUp, true, false)]
        public void UsableAndWanted(object given, bool usable, bool wanted)
        {
            // The state is internal, which a public test method can't name: it comes boxed.
            var state = (PanelOffSetupState)given;
            Assert.Equal(usable, R.Usable(state));
            Assert.Equal(wanted, R.Wanted(state));
        }

        [Theory]
        [InlineData(PanelOffSetupState.NotSetUp, true, "on", true)]
        [InlineData(PanelOffSetupState.NeedsUpdate, true, "charger", true)]
        [InlineData(PanelOffSetupState.NotSetUp, true, null, true)]
        [InlineData(PanelOffSetupState.NotSetUp, true, "off", false)]
        [InlineData(PanelOffSetupState.NotSetUp, false, "on", false)]
        [InlineData(PanelOffSetupState.SetUp, true, "on", false)]
        [InlineData(PanelOffSetupState.NotOffered, true, "on", false)]
        public void TheUpdateScreenAsksPeopleWhoUseDownloadMode(object state, bool enhancedSleep, string? downloadMode, bool asks) =>
            Assert.Equal(asks, R.AskOnUpdate((PanelOffSetupState)state, enhancedSleep, downloadMode));

        [Theory]
        [InlineData(PanelOffSetupState.NotSetUp, "on", true)]
        [InlineData(PanelOffSetupState.NeedsUpdate, "charger", true)]
        [InlineData(PanelOffSetupState.NotSetUp, "off", false)]
        [InlineData(PanelOffSetupState.SetUp, "on", false)]
        [InlineData(PanelOffSetupState.NotOffered, "on", false)]
        public void RidesAlongOnlyWhenWantedAndUsed(object state, string downloadMode, bool rides) =>
            Assert.Equal(rides, R.RideAlong((PanelOffSetupState)state, downloadMode));

        [Fact]
        public void WhatARunSays()
        {
            Assert.Equal(PanelOffSetupResult.Declined, R.Result(1223, null));
            Assert.Equal(PanelOffSetupResult.CouldNotStart, R.Result(-1, null));
            Assert.Equal(PanelOffSetupResult.CouldNotStart, R.Result(2, null));
            Assert.Equal(PanelOffSetupResult.CouldNotStart, R.Result(null, null));
            Assert.Equal(PanelOffSetupResult.Done, R.Result(null, 0));
            Assert.Equal(PanelOffSetupResult.Failed, R.Result(null, (int)PanelOffSetupStep.Layout));
            Assert.Equal(PanelOffSetupResult.Failed, R.Result(null, (int)PanelOffRemoveStep.Device));
        }
    }
}
