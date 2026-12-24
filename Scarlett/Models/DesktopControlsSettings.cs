using System.Collections.Generic;

namespace Scarlett.Models
{
    /// <summary>
    /// Desktop controls: the controller works as a mouse and keyboard while an app that isn't a game is in front (a
    /// browser, File Explorer, the Windows desktop), and in games of the library they were turned on for. Saved in <see cref="ScarlettSettingsData.DesktopControls"/>. The
    /// rules are in Services.DesktopControls, the layout and its defaults in Services.DesktopMap.
    /// An instance is never changed once it is in the settings: the output thread reads it. Change a <see cref="Copy"/>
    /// and put that in the settings.
    /// </summary>
    public sealed class DesktopControlsSettings
    {
        /// <summary>On: desktop controls can run. Off: they never do (until the toggle turns them on, which switches this on too).</summary>
        public bool Enabled { get; set; } = true;
        /// <summary>
        /// On: desktop controls switch themselves on on the desktop and in apps that don't take the controller. Off: they
        /// run only once the player turns them on with the toggle, until it turns them off again. Games turned on in
        /// <see cref="OnGames"/> keep them either way.
        /// </summary>
        public bool SwitchAutomatically { get; set; } = true;
        /// <summary>Pointer speed in percent (one of Services.DesktopMap.SpeedSteps; 50 is the middle).</summary>
        public int PointerSpeed { get; set; } = 50;
        /// <summary>Scroll speed in percent (one of Services.DesktopMap.SpeedSteps).</summary>
        public int ScrollSpeed { get; set; } = 50;
        /// <summary>What the left stick does: a Services.DesktopMap stick mode ("pointer", "scroll", "arrows", "none"). Unknown = its default.</summary>
        public string LeftStick { get; set; } = "scroll";
        /// <summary>The same for the right stick.</summary>
        public string RightStick { get; set; } = "pointer";
        /// <summary>Buttons changed from the default layout. A button without an entry does what Services.DesktopMap.Default says.</summary>
        public Dictionary<GamepadInputId, DesktopFunction> Map { get; set; } = new();
        /// <summary>Apps (program file names in lower case, "steam.exe") where desktop controls stay off.</summary>
        public List<string> OffApps { get; set; } = new();
        /// <summary>Apps (the same form) that count as full-screen games by the rules, turned on by hand.</summary>
        public List<string> OnApps { get; set; } = new();
        /// <summary>
        /// Games in the library (by Game.Key, "manual:…", "steam:1030300") where desktop controls are on instead of the
        /// game's own controller map: a browser added to the Games tab to be frozen with Quick Resume. Every other game
        /// keeps them off. Keyed by game rather than program, since a game may run as several programs, or as one not
        /// known until it has run.
        /// </summary>
        public List<string> OnGames { get; set; } = new();
        /// <summary>The layout card was shown once, the first time desktop controls switched on.</summary>
        public bool IntroShown { get; set; }
        /// <summary>
        /// Aim assist (experimental): the pointer slows over things that can be clicked and leans toward them. Its
        /// strength in percent, one of Services.DesktopMap.AimSteps; 0 is off. Null: not set by this version, so the
        /// older <see cref="AimAssist"/> level counts (Services.DesktopMap.AimStrength).
        /// </summary>
        public int? AimAssistStrength { get; set; }
        /// <summary>The aim assist level of earlier test builds ("off", "low", "medium", "high"), read only when <see cref="AimAssistStrength"/> is null.</summary>
        public string? AimAssist { get; set; }
        /// <summary>Aim assist draws an outline around the thing a click would land on.</summary>
        public bool AimAssistOutline { get; set; } = true;

        public DesktopControlsSettings Copy() => new()
        {
            Enabled = Enabled, SwitchAutomatically = SwitchAutomatically, PointerSpeed = PointerSpeed, ScrollSpeed = ScrollSpeed, LeftStick = LeftStick, RightStick = RightStick,
            Map = Copy(Map), OffApps = new List<string>(OffApps ?? new()), OnApps = new List<string>(OnApps ?? new()),
            OnGames = new List<string>(OnGames ?? new()), IntroShown = IntroShown,
            AimAssistStrength = AimAssistStrength, AimAssist = AimAssist, AimAssistOutline = AimAssistOutline,
        };

        private static Dictionary<GamepadInputId, DesktopFunction> Copy(Dictionary<GamepadInputId, DesktopFunction>? map)
        {
            var copy = new Dictionary<GamepadInputId, DesktopFunction>();
            if (map == null) return copy;
            foreach (var (id, function) in map)
                if (function != null) copy[id] = function.Copy();
            return copy;
        }
    }

    /// <summary>
    /// What one button does in the Desktop map. At most one of the three is set: a keyboard key or combination (a
    /// KeyCombo value), a mouse function (a Services.DesktopMap mouse id: "left", "right", "middle", "slow"), or a
    /// Windows action (a HoldShortcuts action id, run once when the button goes down). None set: the button does nothing.
    /// </summary>
    public sealed class DesktopFunction
    {
        /// <summary>KeyCombo value, 0 = none. Held for as long as the button.</summary>
        public int Key { get; set; }
        /// <summary>Mouse function id, null = none.</summary>
        public string? Mouse { get; set; }
        /// <summary>HoldShortcuts action id ("keyboard", "taskview"…), null = none.</summary>
        public string? Action { get; set; }

        public DesktopFunction Copy() => new() { Key = Key, Mouse = Mouse, Action = Action };
    }
}
