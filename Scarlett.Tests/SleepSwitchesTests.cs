using Scarlett.Services.Devices;
using Scarlett.Services.Sleep;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// What a sleep or download mode switches off comes back, also in the run after a crash: the screen's brightness, the
    /// built-in controller, and the controller held off for another one.
    /// </summary>
    public sealed class SleepSwitchesTests : IDisposable
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "scarlett-switches-" + Guid.NewGuid().ToString("N"));

        public SleepSwitchesTests() => Directory.CreateDirectory(_folder);

        public void Dispose() => Directory.Delete(_folder, recursive: true);

        private string FilePath => Path.Combine(_folder, "state");
        private string NoFolder => Path.Combine(_folder, "missing", "state");

        // ── The screen ──────────────────────────────────────────────

        private int? _brightness = 70;

        // A new one each time: a crash leaves only the file and the display.
        private DimmedScreen Screen => new(() => FilePath, () => _brightness, value => _brightness = value);

        [Fact]
        public void TheScreenComesBackAtThePlayersBrightnessAlsoAfterACrash()
        {
            Screen.TurnOff();
            Assert.Equal(0, _brightness);
            Screen.TurnOff(); // download mode dark again before anything came back: 0 isn't the player's
            Screen.TurnOn();
            Assert.Equal(70, _brightness);
            Assert.False(File.Exists(FilePath));
        }

        [Fact]
        public void WhileTheScreenIsOffItsZeroIsKnownNotToBeThePlayers()
        {
            // A power plan switched meanwhile must not keep that 0 (PlanBrightness).
            Assert.False(Screen.IsOff);
            Screen.TurnOff();
            Assert.True(Screen.IsOff);
            Screen.TurnOn();
            Assert.False(Screen.IsOff);
        }

        [Fact]
        public void AScreenThatWasNotTurnedOffIsLeftAlone()
        {
            Screen.TurnOff();
            Screen.TurnOn();
            _brightness = 35; // the player's change after the wake
            Screen.TurnOn();
            Assert.Equal(35, _brightness);
        }

        [Fact]
        public void TheScreenStaysOnWhenItsBrightnessCouldNotBePutBack()
        {
            new DimmedScreen(() => NoFolder, () => _brightness, value => _brightness = value).TurnOff();
            Assert.Equal(70, _brightness);
            int written = 0;
            new DimmedScreen(() => FilePath, () => null, _ => written++).TurnOff();
            Assert.Equal(0, written);
            Assert.False(File.Exists(FilePath));
        }

        [Fact]
        public void TheBrightnessIsOnDiskBeforeTheScreenGoesDark()
        {
            string? saved = null;
            new DimmedScreen(() => FilePath, () => 55, _ => saved = File.Exists(FilePath) ? File.ReadAllText(FilePath) : null).TurnOff();
            Assert.Equal("55", saved);
        }

        // What a power cut can leave of the file: nothing, zeros, or text that is no number.
        [Theory]
        [InlineData("", 0)]
        [InlineData("\0\0", 0)]
        [InlineData("x", 0)]
        [InlineData("", 3)] // set to 0, some displays say a little more
        public void ADarkScreenComesBackEvenWhenItsBrightnessWasLost(string left, int reads)
        {
            File.WriteAllText(FilePath, left);
            _brightness = reads;
            Screen.TurnOn();
            Assert.Equal(50, _brightness);
            Assert.False(File.Exists(FilePath)); // so the next start leaves the player's own change alone
        }

        [Fact]
        public void ADarkScreenComesBackWhenTheFileCannotBeRead()
        {
            File.WriteAllText(FilePath, "70");
            _brightness = 0;
            using (new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.None)) Screen.TurnOn();
            Assert.Equal(50, _brightness);
        }

        [Fact]
        public void ABrightnessHeldByAnotherProgramForAMomentIsNotLost()
        {
            File.WriteAllText(FilePath, "70");
            _brightness = 0;
            var held = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.None);
            // Threads of its own: a busy pool would let go too late.
            var turnOn = new Thread(() => Screen.TurnOn());
            turnOn.Start();
            Thread.Sleep(50);
            held.Dispose();
            turnOn.Join();
            Assert.Equal(70, _brightness);
        }

        [Theory]
        [InlineData("70")]
        [InlineData("")]
        public void TheFileIsKeptUntilTheScreenIsLit(string saved)
        {
            // Ended between the two, the next start still has something to go by.
            File.WriteAllText(FilePath, saved);
            bool? there = null;
            new DimmedScreen(() => FilePath, () => 0, _ => there = File.Exists(FilePath)).TurnOn();
            Assert.True(there);
        }

        [Fact]
        public void ALitScreenKeepsItsBrightnessWhenTheSavedOneWasLost()
        {
            File.WriteAllText(FilePath, ""); // the power went while it was being saved, before the screen went dark
            _brightness = 80;
            Screen.TurnOn();
            Assert.Equal(80, _brightness);
            Assert.False(File.Exists(FilePath));
        }

        // ── The built-in controller ─────────────────────────────────

        /// <summary>The Ally's controller: the gamepad's switch in Windows, and the chip's. It works only with both on.</summary>
        private sealed class Pad : IControllerSwitches, IGamepadArrival
        {
            public bool Gamepad = true, Chip = true, Mapped = true, GamepadStuck, ChipStuck;
            public readonly List<string> Did = new();
            public Action? OnSwitch;

            public bool Works => Gamepad && Chip && Mapped;
            public bool GamepadInstalled { get; set; }

            public bool GamepadOff() { Did.Add("gamepad off"); OnSwitch?.Invoke(); if (GamepadStuck) return false; Gamepad = false; return true; }
            public bool GamepadOn() { Did.Add("gamepad on"); if (GamepadStuck) return false; Gamepad = true; return true; }

            public bool SetChip(bool on)
            {
                Did.Add(on ? "chip on" : "chip off");
                OnSwitch?.Invoke();
                if (ChipStuck) return false;
                if (on && !Chip) { Mapped = false; Gamepad = true; } // it connects afresh, without its mapping
                Chip = on;
                return true;
            }

            public bool LeftOff() => !Gamepad || !Chip;
            public IGamepadArrival WatchArrival() { Did.Add("watch"); return this; }
            public void Wait() => Did.Add("wait");
            public void Dispose() => Did.Add("stop watching");
            public void Rewrite() { Did.Add("mapping"); Mapped = true; }
        }

        private readonly Pad _pad = new();

        private ControllerOffSwitch Controller => new(() => FilePath, _pad);

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TheControllerWorksAgainAfterASleepAlsoOneThatCrashed(bool gamepadOnly)
        {
            _pad.GamepadInstalled = gamepadOnly;
            Assert.True(Controller.TurnOff());
            Assert.False(_pad.Works);
            Assert.True(Controller.IsOff);
            Controller.TurnOn(null);
            Assert.True(_pad.Works, "the controller is dead, or without its mapping, after the sleep: " + string.Join(", ", _pad.Did));
            Assert.False(Controller.IsOff);
        }

        [Fact]
        public void WithGamepadOnlyTheChipIsNeverTouched()
        {
            _pad.GamepadInstalled = true;
            Controller.TurnOff();
            Controller.TurnOn(null);
            Assert.Equal(new[] { "gamepad off", "gamepad on" }, _pad.Did); // one disconnect, one connect: a game takes no more
        }

        [Fact]
        public void TheChipsMappingIsWrittenAfterTheGamepadIsBack()
        {
            Controller.TurnOff();
            _pad.Did.Clear();
            Controller.TurnOn(null);
            Assert.Equal(new[] { "watch", "chip on", "wait", "stop watching", "mapping" }, _pad.Did);
        }

        [Fact]
        public void TheMappingGoesThroughThePostWhenThereIsOne()
        {
            Controller.TurnOff();
            Action? posted = null;
            Controller.TurnOn(work => posted = work);
            Assert.False(_pad.Mapped);
            posted!();
            Assert.True(_pad.Works);
        }

        [Fact]
        public void TheWayBackIsTheSwitchThatWasUsedNotTheOneSetUpNow()
        {
            _pad.GamepadInstalled = true;
            Controller.TurnOff();
            _pad.GamepadInstalled = false; // switched back in Settings, or not checked yet as Scarlett starts
            Controller.TurnOn(null);
            Assert.True(_pad.Works);
            Assert.DoesNotContain("chip on", _pad.Did);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TheFlagIsOnDiskBeforeTheControllerGoesOff(bool gamepadOnly)
        {
            _pad.GamepadInstalled = gamepadOnly;
            bool flagged = false;
            _pad.OnSwitch = () => flagged = File.Exists(FilePath);
            Controller.TurnOff();
            Assert.True(flagged, "a crash during the switch would leave the controller off for good");
            _pad.OnSwitch = null;
            _pad.Did.Clear();
            Assert.False(new ControllerOffSwitch(() => NoFolder, _pad).TurnOff());
            Assert.Empty(_pad.Did); // no flag, no switch
        }

        [Fact]
        public void ARefusedSwitchLeavesAWorkingControllerAndNoFlag()
        {
            _pad.ChipStuck = true;
            Assert.False(Controller.TurnOff());
            Assert.Equal(new[] { "chip off", "mapping" }, _pad.Did);
            Assert.False(Controller.IsOff);
            _pad.Did.Clear();
            _pad.GamepadInstalled = _pad.GamepadStuck = true;
            Assert.False(Controller.TurnOff());
            Assert.Equal(new[] { "gamepad off", "gamepad on" }, _pad.Did);
            Assert.False(Controller.IsOff);
        }

        [Fact]
        public void AControllerThatDidNotComeBackIsTriedAgainAtTheNextStart()
        {
            Controller.TurnOff();
            _pad.ChipStuck = true;
            Controller.TurnOn(null);
            Assert.True(Controller.IsOff, "the flag is gone while the controller is still off");
            Assert.DoesNotContain("mapping", _pad.Did);
            _pad.ChipStuck = false;
            Controller.TurnOn(null);
            Assert.True(_pad.Works);
        }

        [Fact]
        public void AGamepadThatStaysOffIsBroughtBackThroughTheChip()
        {
            _pad.GamepadInstalled = true;
            Controller.TurnOff();
            _pad.GamepadStuck = true;
            Controller.TurnOn(null);
            Assert.True(_pad.Works);
            Assert.False(Controller.IsOff);
        }

        [Fact]
        public void AControllerLeftOffWithoutAFlagComesBackAndAWorkingOneIsLeftAlone()
        {
            Controller.TurnOn(null); // every start
            Assert.Empty(_pad.Did);
            _pad.Gamepad = false; // off in Windows
            Controller.TurnOn(null);
            Assert.Equal(new[] { "gamepad on" }, _pad.Did);
            _pad.Chip = false;
            Controller.TurnOn(null);
            Assert.True(_pad.Works);
        }

        // ── Held off for another controller ─────────────────────────

        [Fact]
        public void AHoldOutlivesTheRunThatTookIt()
        {
            var flag = new HoldFlag(() => FilePath);
            Assert.False(flag.Active);
            Assert.True(flag.Take("test"));
            Assert.True(flag.Active);
            var next = new HoldFlag(() => FilePath);
            Assert.True(next.Active, "after a crash nobody knows the built-in controller is held off");
            next.Release("test");
            Assert.False(next.Active);
            Assert.False(new HoldFlag(() => FilePath).Active);
        }

        [Fact]
        public void ALeftHoldIsReleasedAlsoBeforeAnyoneAskedForIt()
        {
            new HoldFlag(() => FilePath).Take("test");
            new HoldFlag(() => FilePath).Release("test");
            Assert.False(new HoldFlag(() => FilePath).Active);
        }

        [Fact]
        public void WithoutItsFlagThereIsNoHold()
        {
            var flag = new HoldFlag(() => NoFolder);
            Assert.False(flag.Take("test"));
            Assert.False(flag.Active);
        }

        /// <summary>The device's own switch: counts what reaches it.</summary>
        private sealed class DeviceSwitch : IControllerPower
        {
            public readonly List<string> Did = new();
            public bool Present => true;
            public bool IsOff { get; set; }
            public bool TurnOff() { Did.Add(nameof(TurnOff)); return true; }
            public void TurnOn(Action<Action>? post) => Did.Add(nameof(TurnOn));
            public bool RestartTasksAvailable => true;
            public bool RestartTasksInstalled => true;
            public bool StartRestart() { Did.Add(nameof(StartRestart)); return true; }
            public IWindowsGamepad? WindowsGamepad => null;
            public bool TurnOffForFreeze() { Did.Add(nameof(TurnOffForFreeze)); return true; }
            public void TurnOnBeforeExit(Action<Action>? post) => Did.Add(nameof(TurnOnBeforeExit));
            public bool ReconnectWhole() { Did.Add(nameof(ReconnectWhole)); return true; }
            public void DevicesChanged() => Did.Add(nameof(DevicesChanged));
            public void Woke() => Did.Add(nameof(Woke));
        }

        private static (bool Off, bool FreezeOff, bool Restarted, bool Reconnected) AllOf(IControllerPower power)
        {
            bool off = power.TurnOff(), freeze = power.TurnOffForFreeze();
            power.TurnOn(null);
            power.TurnOnBeforeExit(null);
            bool restarted = power.StartRestart(), reconnected = power.ReconnectWhole();
            power.DevicesChanged();
            power.Woke();
            return (off, freeze, restarted, reconnected);
        }

        [Fact]
        public void WhileHeldNothingBringsTheBuiltInControllerBack()
        {
            var device = new DeviceSwitch();
            var power = new HeldControllerPower(device, () => true);
            Assert.True(power.IsOff);
            // It counts as gone, so a sleep goes on; nothing restarted.
            Assert.Equal((true, true, false, false), AllOf(power));
            Assert.Equal(new[] { "Woke" }, device.Did);
        }

        [Fact]
        public void WithoutAHoldTheDevicesOwnSwitchDoesEverything()
        {
            var device = new DeviceSwitch();
            bool held = true;
            var power = new HeldControllerPower(device, () => held);
            held = false; // let go: asked every time
            Assert.False(power.IsOff);
            Assert.Equal((true, true, true, true), AllOf(power));
            Assert.Equal(new[] { "TurnOff", "TurnOffForFreeze", "TurnOn", "TurnOnBeforeExit", "StartRestart", "ReconnectWhole", "DevicesChanged", "Woke" }, device.Did);
            device.IsOff = true;
            Assert.True(power.IsOff);
        }

        [Fact]
        public void TheHoldPassesOnEverythingADeviceCanSay()
        {
            // A member with a default in the interface compiles without being passed on, and the device's own answer is lost.
            foreach (var (guard, type) in new[] { (typeof(HeldControllerPower), typeof(IControllerPower)), (typeof(HoldingHandheld), typeof(IHandheld)) })
            {
                var map = guard.GetInterfaceMap(type);
                var lost = map.InterfaceMethods.Zip(map.TargetMethods).Where(m => m.Second?.DeclaringType != guard).Select(m => m.First.Name);
                Assert.True(!lost.Any(), $"{guard.Name} doesn't pass on: {string.Join(", ", lost)}");
            }
        }
    }
}
