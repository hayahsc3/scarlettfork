namespace Scarlett.Models
{
    /// <summary>
    /// A saved look of the screen (Settings → Display): four sliders from -100 to 100, 0 leaving the picture as it is.
    /// The profile with an empty name is the original picture and is never saved here (<see cref="Services.DisplayColor"/>).
    /// </summary>
    public sealed class DisplayProfile
    {
        public string Name { get; set; } = "";
        public int Brightness { get; set; }
        public int Contrast { get; set; }
        public int Saturation { get; set; }
        /// <summary>Negative: cooler (bluer); positive: warmer (redder).</summary>
        public int Temperature { get; set; }

        public DisplayProfile Copy(string name) =>
            new() { Name = name, Brightness = Brightness, Contrast = Contrast, Saturation = Saturation, Temperature = Temperature };

        public bool IsNeutral => Brightness == 0 && Contrast == 0 && Saturation == 0 && Temperature == 0;
    }
}
