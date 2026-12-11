namespace Scarlett.Services.Devices
{
    /// <summary>The rings around an Ally's sticks: <see cref="AllyLighting"/>, which knows the models it can set.</summary>
    internal sealed class AllyStickLighting : IStickLighting
    {
        public bool Supported => AllyLighting.Supported;
        public void SetDark(bool dark) => AllyLighting.SetDark(dark);
        public string? UnsupportedReasonKey => null;
        public IControllerLights? Controller => AllyAuraLights.Instance;
        public string? NoteKey => null;
    }
}
