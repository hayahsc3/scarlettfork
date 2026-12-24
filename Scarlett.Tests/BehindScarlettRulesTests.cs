using System;
using Scarlett.Services;
using Xunit;
using static Scarlett.Services.BehindScarlettChoice;

namespace Scarlett.Tests
{
    public class BehindScarlettRulesTests
    {
        [Theory]
        [InlineData(@"C:\Program Files\Moonlight Game Streaming\Moonlight.exe", true)]
        [InlineData(@"C:\Program Files\chiaki-ng\CHIAKI.EXE", true)]
        [InlineData(@"C:\Program Files\PXPlay\PXPlay.exe", true)]
        [InlineData("Moonlight.exe", true)]
        [InlineData(@"C:\Games\Moonlighter\Moonlighter.exe", false)]
        [InlineData(@"C:\Games\Moonlight.exe\Game.exe", false)]
        [InlineData(@"C:\Games\chiaki.exe.bak", false)]
        public void AStreamingAppIsKnownByItsExactFileName(string program, bool streaming)
        {
            Assert.Equal(streaming, BehindScarlettRules.IsStreaming(new[] { @"C:\Other\launcher.exe", program }));
        }

        [Fact]
        public void ATitleWithNoKnownProgramIsNotAStreamingApp()
        {
            Assert.False(BehindScarlettRules.IsStreaming(Array.Empty<string>()));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void EveryChoiceComesBackAsItWasSaved(bool streaming)
        {
            foreach (var choice in Enum.GetValues<BehindScarlettChoice>())
                Assert.Equal(choice, BehindScarlettRules.Read(BehindScarlettRules.Write(choice), streaming));
        }

        [Fact]
        public void AChoiceStaysWhenTheTitleIsLaterSeenToBeAStreamingApp()
        {
            Assert.Equal(Normal, BehindScarlettRules.Read(BehindScarlettRules.Write(Normal), streaming: true));
            Assert.Equal(KeepRunning, BehindScarlettRules.Read(BehindScarlettRules.Write(KeepRunning), streaming: false));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("something newer")]
        public void NothingUsableSavedIsTheDefault(string? saved)
        {
            Assert.Equal(Normal, BehindScarlettRules.Read(saved, streaming: false));
            Assert.Equal(KeepRunning, BehindScarlettRules.Read(saved, streaming: true));
        }

        [Theory]
        // As before there was a choice: the pause setting decides.
        [InlineData((int)Normal, true, true, false, (int)MenuPause.Freeze)]
        [InlineData((int)Normal, true, false, false, (int)MenuPause.Esc)]
        [InlineData((int)Normal, true, false, true, (int)MenuPause.None)]
        [InlineData((int)Normal, false, true, false, (int)MenuPause.None)]
        [InlineData((int)Normal, false, false, false, (int)MenuPause.None)]
        // Freeze: with the setting off too; a game that can't be frozen is as normal.
        [InlineData((int)Freeze, false, true, false, (int)MenuPause.Freeze)]
        [InlineData((int)Freeze, true, true, true, (int)MenuPause.Freeze)]
        [InlineData((int)Freeze, true, false, false, (int)MenuPause.Esc)]
        [InlineData((int)Freeze, true, false, true, (int)MenuPause.None)]
        [InlineData((int)Freeze, false, false, false, (int)MenuPause.None)]
        // Esc and Keep running: whatever the setting says.
        [InlineData((int)PressEsc, true, true, false, (int)MenuPause.Esc)]
        [InlineData((int)PressEsc, false, true, false, (int)MenuPause.Esc)]
        [InlineData((int)PressEsc, false, false, true, (int)MenuPause.Esc)]
        [InlineData((int)KeepRunning, true, true, false, (int)MenuPause.None)]
        [InlineData((int)KeepRunning, true, false, false, (int)MenuPause.None)]
        [InlineData((int)KeepRunning, false, false, true, (int)MenuPause.None)]
        public void WhatTheMenuDoesToTheGame(int choice, bool pauseOn, bool canFreeze, bool desktopControls, int expected)
        {
            Assert.Equal((MenuPause)expected, BehindScarlettRules.OnMenu((BehindScarlettChoice)choice, pauseOn, canFreeze, desktopControls));
        }

        [Theory]
        [InlineData((int)Normal, true, true)]
        [InlineData((int)Normal, false, false)]
        [InlineData((int)Freeze, true, true)]
        [InlineData((int)Freeze, false, true)]
        [InlineData((int)PressEsc, true, false)]
        [InlineData((int)KeepRunning, true, false)]
        public void WhichGamesAreHeldBehindScarlett(int choice, bool pauseOn, bool held)
        {
            Assert.Equal(held, BehindScarlettRules.Holds((BehindScarlettChoice)choice, pauseOn));
        }

        [Fact]
        public void OnlyAGameToKeepRunningIsNotSuspendedForAnother()
        {
            foreach (var choice in Enum.GetValues<BehindScarlettChoice>())
                Assert.Equal(choice != KeepRunning, BehindScarlettRules.SuspendsOnSwitch(choice));
        }
    }
}
