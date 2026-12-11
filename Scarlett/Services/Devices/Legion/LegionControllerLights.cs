using System;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// A Legion's stick lights set on the controller itself, with the MCU commands <see cref="LegionControllerReports"/>
    /// builds (experimental: from the open-source projects' documented protocols; on a Legion Go 2 the controller
    /// answered the reads, no write has been confirmed yet). AllyLighting calls it under its own lock.
    /// <para>The Legion Go 2's controller is also a Windows Dynamic Lighting device (a HID LampArray on USB interface 3,
    /// usage page 0x59, seen on 17EF:61EB 2026-12-11, with Windows' Dynamic Lighting on for it). Whether the MCU's own
    /// lighting shows while Windows drives that LampArray is not known, so on a Legion the lights go through Windows
    /// Dynamic Lighting until the user picks "On the controller" (<see cref="DefaultMode"/>): that way is Windows' own
    /// documented one, and needs no change to Windows' settings.</para>
    /// </summary>
    internal sealed class LegionControllerLights : IControllerLights
    {
        private LegionLook? _lastLook;
        private long _lastAt;

        /// <summary>Every Legion Go model: the protocol follows the controller found (<see cref="LegionControllerReports.ProtocolFor"/>).</summary>
        public bool Supported => true;

        public bool IsOwnLampArray(string deviceId) => LegionControllerReports.IsControllerLampArray(deviceId);

        public StickLightingMode DefaultMode => StickLightingMode.Windows;

        /// <summary>The controller's brightness byte dims every effect (the kernel driver offers it on all of them).</summary>
        public bool BrightnessDims(string? effect) => true;

        public void Forget() => _lastLook = null;

        public void Send(StickLighting lighting, bool dark, string why, bool user)
        {
            var look = LegionControllerReports.LookFor(lighting, dark);
            if (!user && _lastLook == look && Environment.TickCount64 - _lastAt < 3000) return;
            if (!LegionController.SetLights(look, why)) return;
            _lastLook = look;
            _lastAt = Environment.TickCount64;
        }
    }
}
