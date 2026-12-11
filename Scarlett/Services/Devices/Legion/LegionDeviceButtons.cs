namespace Scarlett.Services.Devices
{
    /// <summary>
    /// Legion L and Legion R (LegionButtons). Legion Space opens itself on them while it runs, so they are Scarlett's
    /// only once it controls the device; Legion L opens Scarlett's menu over a game. On the Go and Go 2 also the back
    /// buttons and the wheel's click (DeviceButtons.ExtrasOn); the Go S's back buttons aren't read.
    /// </summary>
    internal sealed class LegionDeviceButtons : IDeviceButtons
    {
        public DeviceButtonFamily? Family =>
            DeviceButtons.FamilyFor(ally: false, hasXboxButton: false, legion: true, livingRoom: false,
                legionGoS: Handheld.Current.Family == HandheldFamily.LegionGoS);
        public bool OemOwnsButtonsWhileOemInControl => true;
        public string MenuButtonName => "Legion L";
        public ISystemButton? SystemButton => null;
    }
}
