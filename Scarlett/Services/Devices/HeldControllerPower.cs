using System;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// A device's controller switch as everyone but the hold's owner gets it: the device's own while there is no hold;
    /// while there is (<see cref="ControllerPowerHold.Active"/>), the controller counts as off, switching it off does
    /// nothing more and says it went, and nothing switches it on or restarts it.
    /// </summary>
    internal sealed class HeldControllerPower : IControllerPower
    {
        private readonly Func<bool> _held;

        /// <param name="held">The hold is on (ControllerPowerHold.Active).</param>
        internal HeldControllerPower(IControllerPower inner, Func<bool> held)
        {
            Inner = inner;
            _held = held;
        }

        /// <summary>The device's own switch.</summary>
        internal IControllerPower Inner { get; }

        public bool Present => Inner.Present;
        public bool IsOff => _held() || Inner.IsOff;

        public bool TurnOff()
        {
            if (_held()) return true;
            return Inner.TurnOff();
        }

        public void TurnOn(Action<Action>? post)
        {
            if (_held())
            {
                DebugLogger.Log("[ExternalController] built-in controls left off: held for another controller");
                return;
            }
            Inner.TurnOn(post);
        }

        public bool RestartTasksAvailable => Inner.RestartTasksAvailable;
        public bool RestartTasksInstalled => Inner.RestartTasksInstalled;

        public bool StartRestart()
        {
            if (_held())
            {
                DebugLogger.Log("[ExternalController] built-in gamepad not restarted: held off for another controller");
                return false;
            }
            return Inner.StartRestart();
        }

        public IWindowsGamepad? WindowsGamepad => Inner.WindowsGamepad;
        public string? RestartNoteKey => Inner.RestartNoteKey;
        public bool OffersGamepadOnly => Inner.OffersGamepadOnly;
        public bool OffersModeSwitch => Inner.OffersModeSwitch;
        public bool ModeSwitchChosen => Inner.ModeSwitchChosen;
        public void ChooseModeSwitch(bool on) => Inner.ChooseModeSwitch(on);

        public bool TurnOffForFreeze()
        {
            if (_held()) return true;
            return Inner.TurnOffForFreeze();
        }

        public void TurnOnBeforeExit(Action<Action>? post)
        {
            if (_held())
            {
                DebugLogger.Log("[ExternalController] built-in controls left off: held for another controller");
                return;
            }
            Inner.TurnOnBeforeExit(post);
        }
        public bool HasWholeSwitch => Inner.HasWholeSwitch;

        public bool ReconnectWhole()
        {
            if (_held())
            {
                DebugLogger.Log("[ExternalController] built-in controller not reconnected: held off for another controller");
                return false;
            }
            return Inner.ReconnectWhole();
        }

        /// <summary>Nothing while the hold is on: the device's own follow-up (a Legion's switch-on retry) would bring the built-in back.</summary>
        public void DevicesChanged()
        {
            if (_held()) return;
            Inner.DevicesChanged();
        }

        /// <summary>Passed on while held too: the device decides what a hold allows (an Ally's lights, never a switch-on).</summary>
        public void Woke() => Inner.Woke();
    }

    /// <summary>A handheld as it is, but for its controller switch, which goes through the hold (<see cref="HeldControllerPower"/>).</summary>
    internal sealed class HoldingHandheld : IHandheld
    {
        private readonly IHandheld _inner;

        internal HoldingHandheld(IHandheld inner, IControllerPower power)
        {
            _inner = inner;
            ControllerPower = power;
        }

        public string Name => _inner.Name;
        public HandheldFamily Family => _inner.Family;
        public bool Experimental => _inner.Experimental;
        public string? OemSoftware => _inner.OemSoftware;
        public IThermalControl? Thermal => _inner.Thermal;
        public IChargeLimit? ChargeLimit => _inner.ChargeLimit;
        public IGraphicsMemory? GraphicsMemory => _inner.GraphicsMemory;
        public ISensorReadings? Sensors => _inner.Sensors;
        public IControllerPower? ControllerPower { get; }
        public IPowerButton? PowerButton => _inner.PowerButton;
        public IStickLighting? Lighting => _inner.Lighting;
        public IPowerLight? PowerLight => _inner.PowerLight;
        public IControllerConfig? ControllerConfig => _inner.ControllerConfig;
        public IDeviceButtons? DeviceButtons => _inner.DeviceButtons;
        public IPowerLevels? PowerLevels => _inner.PowerLevels;
    }
}
