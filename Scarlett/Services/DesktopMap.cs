using Scarlett.Models;
using Scarlett.Services.MouseControls;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services
{
    /// <summary>The kind of thing a Desktop map button does.</summary>
    internal enum DesktopFunctionKind { Nothing, Key, Mouse, Action }

    /// <summary>
    /// The Desktop map: what each button and stick does while desktop controls are on (see DesktopControls for when that
    /// is). One map for every app. A button's function is its entry in <see cref="DesktopControlsSettings.Map"/>, or
    /// <see cref="Default"/> without one. Kept free of Windows calls and of the settings store so it can be tested: every
    /// member takes the settings it reads, and the ones that change something return a new copy (the settings object in
    /// use is read by the output thread and never changed in place).
    /// </summary>
    internal static class DesktopMap
    {
        // Mouse functions.
        public const string LeftClick = "left", RightClick = "right", MiddleClick = "middle", SlowPointer = "slow";

        /// <summary>Every mouse function, in the order the settings list them.</summary>
        public static readonly string[] MouseFunctions = { LeftClick, RightClick, MiddleClick, SlowPointer };

        // Stick modes.
        public const string StickPointer = "pointer", StickScroll = "scroll", StickArrows = "arrows", StickNothing = "none";

        /// <summary>Every stick mode, in the order the settings list them.</summary>
        public static readonly string[] StickModes = { StickPointer, StickScroll, StickArrows, StickNothing };

        /// <summary>The steps of the aim assist strength setting, in percent; 0 is off.</summary>
        public static readonly int[] AimSteps = { 0, 10, 20, 30, 40, 50, 60, 70, 80, 90, 100 };

        /// <summary>
        /// The aim assist strength in use, one of AimSteps: the saved strength, or else the level earlier test builds
        /// saved, where today's scale puts it (low 10, medium 20, high 30: the old high is now near the low end).
        /// </summary>
        public static int AimStrength(DesktopControlsSettings settings) => settings.AimAssistStrength is { } strength
            ? Nearest(AimSteps, strength)
            : settings.AimAssist switch { "low" => 10, "medium" => 20, "high" => 30, _ => 0 };

        /// <summary>The next or previous aim assist step (no wrapping).</summary>
        public static int StepAim(int strength, int direction)
        {
            int i = Array.IndexOf(AimSteps, Nearest(AimSteps, strength));
            return AimSteps[Math.Clamp(i + Math.Sign(direction), 0, AimSteps.Length - 1)];
        }

        private static int Nearest(int[] steps, int value) => steps.OrderBy(step => Math.Abs(step - value)).First();

        /// <summary>The steps of the pointer and scroll speed settings, in percent.</summary>
        public static readonly int[] SpeedSteps = { 10, 20, 30, 40, 50, 60, 70, 80, 90, 100 };

        /// <summary>
        /// The buttons the map covers, in the order the layout lists them. The back paddles count only where Scarlett
        /// writes the controller chip (the caller leaves them out elsewhere).
        /// </summary>
        public static readonly GamepadInputId[] Buttons =
        {
            GamepadInputId.A, GamepadInputId.B, GamepadInputId.X, GamepadInputId.Y,
            GamepadInputId.LB, GamepadInputId.RB, GamepadInputId.LT, GamepadInputId.RT,
            GamepadInputId.LS, GamepadInputId.RS,
            GamepadInputId.DPadUp, GamepadInputId.DPadDown, GamepadInputId.DPadLeft, GamepadInputId.DPadRight,
            GamepadInputId.View, GamepadInputId.Menu,
            GamepadInputId.BackLeft, GamepadInputId.BackRight,
        };

        private const int Enter = 0x0D, Escape = 0x1B, Space = 0x20, Tab = 0x09, Left = 0x25, Up = 0x26, Right = 0x27, Down = 0x28,
            LeftCtrl = 0xA2, LeftShift = 0xA0;

        public static DesktopFunction Key(int keyCombo) => new() { Key = keyCombo };
        public static DesktopFunction Mouse(string function) => new() { Mouse = function };
        public static DesktopFunction Action(string action) => new() { Action = action };
        public static DesktopFunction Nothing => new();

        /// <summary>
        /// The default layout: the triggers click, the face buttons are Enter, Escape, the on-screen keyboard and Space,
        /// the bumpers go back and forward, the D-pad is the arrow keys, View switches windows, Menu is Tab, and the back
        /// paddles hold Ctrl and Shift.
        /// </summary>
        public static DesktopFunction Default(GamepadInputId id) => id switch
        {
            GamepadInputId.A => Key(Enter),
            GamepadInputId.B => Key(Escape),
            GamepadInputId.X => Action(HoldShortcuts.Keyboard),
            GamepadInputId.Y => Key(Space),
            GamepadInputId.LB => Key(KeyCombo.Pack(Left, alt: true)),
            GamepadInputId.RB => Key(KeyCombo.Pack(Right, alt: true)),
            GamepadInputId.LT => Mouse(RightClick),
            GamepadInputId.RT => Mouse(LeftClick),
            GamepadInputId.RS => Mouse(MiddleClick),
            GamepadInputId.DPadUp => Key(Up),
            GamepadInputId.DPadDown => Key(Down),
            GamepadInputId.DPadLeft => Key(Left),
            GamepadInputId.DPadRight => Key(Right),
            GamepadInputId.View => Action(HoldShortcuts.TaskView),
            GamepadInputId.Menu => Key(Tab),
            GamepadInputId.BackLeft => Key(LeftCtrl),
            GamepadInputId.BackRight => Key(LeftShift),
            _ => Nothing,
        };

        /// <summary>What kind of function this is. A value this version can't run (an unknown mouse function or action) is Nothing.</summary>
        public static DesktopFunctionKind KindOf(DesktopFunction? function)
        {
            if (function == null) return DesktopFunctionKind.Nothing;
            if (KeyCombo.Key(function.Key) != 0) return DesktopFunctionKind.Key;
            // The wheel functions only games' Mouse controls offer run too (MouseLayouts.Resolve hands them to the same output).
            if (function.Mouse != null && (Array.IndexOf(MouseFunctions, function.Mouse) >= 0 || MouseLayouts.IsWheel(function.Mouse))) return DesktopFunctionKind.Mouse;
            if (function.Action != null && function.Action != HoldShortcuts.Nothing && function.Action != HoldShortcuts.DesktopControls
                && Array.IndexOf(HoldShortcuts.Actions, function.Action) >= 0) return DesktopFunctionKind.Action;
            return DesktopFunctionKind.Nothing;
        }

        /// <summary>The Windows actions a Desktop map button can run (the switch for desktop controls itself is left out: it would switch off the button that switches it back on).</summary>
        public static IReadOnlyList<string> Actions { get; } =
            HoldShortcuts.Actions.Where(a => a != HoldShortcuts.Nothing && a != HoldShortcuts.DesktopControls).ToArray();

        /// <summary>A button's function: its own entry, or the default. Never null; a function with nothing set does nothing.</summary>
        public static DesktopFunction Get(DesktopControlsSettings settings, GamepadInputId id) =>
            settings.Map != null && settings.Map.TryGetValue(id, out var own) && own != null ? Tidy(own) : Default(id);

        /// <summary>The button does what the default layout says (it has no entry, or one that says the same).</summary>
        public static bool IsDefault(DesktopControlsSettings settings, GamepadInputId id) => Same(Get(settings, id), Default(id));

        /// <summary>How many buttons the map changes from the default layout.</summary>
        public static int ChangeCount(DesktopControlsSettings settings) => Buttons.Count(id => !IsDefault(settings, id));

        /// <summary>A copy of the settings with the button set to the function (null, or the default's own function: back to the default).</summary>
        public static DesktopControlsSettings With(DesktopControlsSettings settings, GamepadInputId id, DesktopFunction? function)
        {
            var copy = settings.Copy();
            if (function == null || Same(Tidy(function), Default(id))) copy.Map.Remove(id);
            else copy.Map[id] = Tidy(function);
            return copy;
        }

        /// <summary>A copy of the settings with every button back to the default layout.</summary>
        public static DesktopControlsSettings Reset(DesktopControlsSettings settings)
        {
            var copy = settings.Copy();
            copy.Map.Clear();
            return copy;
        }

        /// <summary>The function with only what counts kept: one of key, mouse and action, by <see cref="KindOf"/>.</summary>
        public static DesktopFunction Tidy(DesktopFunction function) => KindOf(function) switch
        {
            DesktopFunctionKind.Key => Key(function.Key),
            DesktopFunctionKind.Mouse => Mouse(function.Mouse!),
            DesktopFunctionKind.Action => Action(function.Action!),
            _ => Nothing,
        };

        public static bool Same(DesktopFunction a, DesktopFunction b)
        {
            var kind = KindOf(a);
            if (kind != KindOf(b)) return false;
            return kind switch
            {
                DesktopFunctionKind.Key => a.Key == b.Key,
                DesktopFunctionKind.Mouse => a.Mouse == b.Mouse,
                DesktopFunctionKind.Action => a.Action == b.Action,
                _ => true,
            };
        }

        /// <summary>
        /// A stick's mode: the saved one when this version knows it (those only games' Mouse controls offer too), otherwise its
        /// default (left scrolls, right is the pointer).
        /// </summary>
        public static string StickMode(DesktopControlsSettings settings, bool left)
        {
            string? saved = left ? settings.LeftStick : settings.RightStick;
            return saved != null && MouseLayouts.IsStickMode(saved) ? saved : left ? StickScroll : StickPointer;
        }

        /// <summary>A speed setting as one of <see cref="SpeedSteps"/>: the nearest step.</summary>
        public static int Speed(int percent) => SpeedSteps.OrderBy(step => Math.Abs(step - percent)).First();

        /// <summary>The next or previous speed step (no wrapping).</summary>
        public static int StepSpeed(int percent, int direction)
        {
            int i = Array.IndexOf(SpeedSteps, Speed(percent));
            return SpeedSteps[Math.Clamp(i + Math.Sign(direction), 0, SpeedSteps.Length - 1)];
        }

        /// <summary>An app's name as the off and on lists keep it: the program's file name in lower case ("msedge.exe"). Null for nothing usable.</summary>
        public static string? AppName(string? programPath)
        {
            if (string.IsNullOrWhiteSpace(programPath)) return null;
            int cut = programPath.LastIndexOfAny(new[] { '\\', '/' });
            string name = programPath[(cut + 1)..].Trim().ToLowerInvariant();
            return name.Length > 0 ? name : null;
        }

        /// <summary>
        /// A copy of the settings with desktop controls off (or on again) in an app. Off adds it to the off list; on takes
        /// it off that list and, when <paramref name="countsAsGame"/> (the rules alone would keep it off), adds it to the
        /// on list.
        /// </summary>
        public static DesktopControlsSettings WithApp(DesktopControlsSettings settings, string app, bool on, bool countsAsGame)
        {
            var copy = settings.Copy();
            copy.OffApps.RemoveAll(a => a == app);
            copy.OnApps.RemoveAll(a => a == app);
            if (!on) copy.OffApps.Add(app);
            else if (countsAsGame) copy.OnApps.Add(app);
            return copy;
        }

        /// <summary>
        /// A copy of the settings with desktop controls on (or off again) in a library game, by its key. A game is off
        /// unless it is on <see cref="DesktopControlsSettings.OnGames"/>, so off just takes it off that list.
        /// </summary>
        public static DesktopControlsSettings WithGame(DesktopControlsSettings settings, string gameKey, bool on)
        {
            var copy = settings.Copy();
            copy.OnGames.RemoveAll(key => key == gameKey);
            if (on) copy.OnGames.Add(gameKey);
            return copy;
        }
    }
}
