using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services.MouseControls
{
    /// <summary>A starting layout for Mouse controls. <see cref="Map"/> null: the player's own Desktop map.</summary>
    internal sealed record MouseLayout(string Id, string LeftStick, string RightStick, IReadOnlyDictionary<GamepadInputId, DesktopFunction>? Map);

    /// <summary>
    /// The starting layouts of Mouse controls (the controller as mouse and keyboard in one game) and how a game's own
    /// changes lie over them. <see cref="Resolve"/> turns the two into the settings the desktop controls' output runs on,
    /// so a game needs no output of its own. Free of Windows calls and of the settings store so it can be tested; what
    /// changes something returns a new copy.
    /// </summary>
    internal static class MouseLayouts
    {
        public const string SameAsDesktop = "desktop", CityBuilder = "city", TopDown = "topdown";

        /// <summary>Stick modes only games use, beside DesktopMap's own: the W A S D keys, and aiming around the character (<see cref="StickAim"/>).</summary>
        public const string StickWasd = "wasd", StickAimMode = "aim";

        /// <summary>Mouse functions only games use, beside DesktopMap's own: one notch of the wheel, repeated while held.</summary>
        public const string WheelUp = "wheelup", WheelDown = "wheeldown";

        public static bool IsWheel(string? function) => function is WheelUp or WheelDown;

        /// <summary>Every mouse function and stick mode a game's Mouse controls offer, in the order the settings list them.</summary>
        public static readonly string[] MouseFunctions = { DesktopMap.LeftClick, DesktopMap.RightClick, DesktopMap.MiddleClick, WheelUp, WheelDown, DesktopMap.SlowPointer };
        public static readonly string[] StickModes = { StickWasd, DesktopMap.StickArrows, DesktopMap.StickPointer, StickAimMode, DesktopMap.StickScroll, DesktopMap.StickNothing };

        private const int Escape = 0x1B, Space = 0x20, Tab = 0x09, Delete = 0x2E, LeftCtrl = 0xA2, LeftShift = 0xA0;

        /// <summary>
        /// The layouts in the order the settings list them. Every button of DesktopMap.Buttons that a layout leaves out
        /// does nothing in it.
        /// </summary>
        public static IReadOnlyList<MouseLayout> All { get; } = new[]
        {
            // The left stick moves the map, the right one points; the shoulders zoom; the right stick's click held drags the map.
            new MouseLayout(CityBuilder, StickWasd, DesktopMap.StickPointer, new Dictionary<GamepadInputId, DesktopFunction>
            {
                [GamepadInputId.RT] = DesktopMap.Mouse(DesktopMap.LeftClick),
                [GamepadInputId.LT] = DesktopMap.Mouse(DesktopMap.RightClick),
                [GamepadInputId.RS] = DesktopMap.Mouse(DesktopMap.MiddleClick),
                [GamepadInputId.LB] = DesktopMap.Mouse(WheelDown),
                [GamepadInputId.RB] = DesktopMap.Mouse(WheelUp),
                [GamepadInputId.A] = DesktopMap.Key(Space),
                [GamepadInputId.B] = DesktopMap.Key(Escape),
                [GamepadInputId.X] = DesktopMap.Key('B'),
                [GamepadInputId.Y] = DesktopMap.Key(Delete),
                [GamepadInputId.DPadUp] = DesktopMap.Key('1'),
                [GamepadInputId.DPadRight] = DesktopMap.Key('2'),
                [GamepadInputId.DPadDown] = DesktopMap.Key('3'),
                [GamepadInputId.DPadLeft] = DesktopMap.Key('4'),
                [GamepadInputId.View] = DesktopMap.Key(Tab),
                [GamepadInputId.Menu] = DesktopMap.Key(Escape),
                [GamepadInputId.BackLeft] = DesktopMap.Key(LeftCtrl),
                [GamepadInputId.BackRight] = DesktopMap.Key(LeftShift),
            }),
            // The left stick walks, the right one aims around the character.
            new MouseLayout(TopDown, StickWasd, StickAimMode, new Dictionary<GamepadInputId, DesktopFunction>
            {
                [GamepadInputId.RT] = DesktopMap.Mouse(DesktopMap.LeftClick),
                [GamepadInputId.LT] = DesktopMap.Mouse(DesktopMap.RightClick),
                [GamepadInputId.RS] = DesktopMap.Mouse(DesktopMap.MiddleClick),
                [GamepadInputId.LS] = DesktopMap.Key(LeftShift),
                [GamepadInputId.LB] = DesktopMap.Key('Q'),
                [GamepadInputId.RB] = DesktopMap.Key('E'),
                [GamepadInputId.A] = DesktopMap.Key(Space),
                [GamepadInputId.B] = DesktopMap.Key(Escape),
                [GamepadInputId.X] = DesktopMap.Key('R'),
                [GamepadInputId.Y] = DesktopMap.Key('F'),
                [GamepadInputId.DPadUp] = DesktopMap.Key('1'),
                [GamepadInputId.DPadRight] = DesktopMap.Key('2'),
                [GamepadInputId.DPadDown] = DesktopMap.Key('3'),
                [GamepadInputId.DPadLeft] = DesktopMap.Key('4'),
                [GamepadInputId.View] = DesktopMap.Key(Tab),
                [GamepadInputId.Menu] = DesktopMap.Key(Escape),
                [GamepadInputId.BackLeft] = DesktopMap.Key(LeftCtrl),
                [GamepadInputId.BackRight] = DesktopMap.Key(LeftShift),
            }),
            // The sticks here are placeholders: LayoutStick reads the desktop's own.
            new MouseLayout(SameAsDesktop, DesktopMap.StickScroll, DesktopMap.StickPointer, null),
        };

        /// <summary>The layout with this id; "Same as desktop" for none or one this version doesn't know.</summary>
        public static MouseLayout Get(string? id) =>
            All.FirstOrDefault(layout => layout.Id == id) ?? All.First(layout => layout.Id == SameAsDesktop);

        /// <summary>What the layout alone has on a button (never null).</summary>
        public static DesktopFunction LayoutFunction(MouseLayout layout, DesktopControlsSettings desktop, GamepadInputId id) =>
            layout.Map == null ? DesktopMap.Get(desktop, id)
            : layout.Map.TryGetValue(id, out var function) ? function : DesktopMap.Nothing;

        /// <summary>What the layout alone has on a stick.</summary>
        public static string LayoutStick(MouseLayout layout, DesktopControlsSettings desktop, bool left) =>
            layout.Map == null ? DesktopMap.StickMode(desktop, left) : left ? layout.LeftStick : layout.RightStick;

        /// <summary>A button's function in the game: its own change, or the layout's.</summary>
        public static DesktopFunction Get(GameMouseControls? game, DesktopControlsSettings desktop, GamepadInputId id) =>
            game?.Map != null && game.Map.TryGetValue(id, out var own) && own != null ? own : LayoutFunction(Get(game?.Layout), desktop, id);

        /// <summary>A stick's mode in the game: its own when this version knows it, or the layout's.</summary>
        public static string Stick(GameMouseControls? game, DesktopControlsSettings desktop, bool left)
        {
            string? own = left ? game?.LeftStick : game?.RightStick;
            return own != null && IsStickMode(own) ? own : LayoutStick(Get(game?.Layout), desktop, left);
        }

        public static bool IsStickMode(string mode) =>
            mode is StickWasd or StickAimMode || Array.IndexOf(DesktopMap.StickModes, mode) >= 0;

        /// <summary>
        /// The desktop controls settings as they run in the game: every button filled in, so none falls back to the
        /// Desktop map's defaults, both sticks, and the speeds. In a layout made for games aim assist is off: it looks for
        /// buttons and links to lean toward, which games don't have, and it must never become an aiming aid. "Same as
        /// desktop" keeps it, for a browser in the Games tab. The lists of apps and games stay as they are.
        /// </summary>
        public static DesktopControlsSettings Resolve(GameMouseControls? game, DesktopControlsSettings desktop)
        {
            var settings = desktop.Copy();
            settings.Map.Clear();
            foreach (var id in DesktopMap.Buttons) settings.Map[id] = Get(game, desktop, id).Copy();
            settings.LeftStick = Stick(game, desktop, left: true);
            settings.RightStick = Stick(game, desktop, left: false);
            settings.PointerSpeed = game?.PointerSpeed ?? desktop.PointerSpeed;
            settings.ScrollSpeed = game?.ScrollSpeed ?? desktop.ScrollSpeed;
            if (Get(game?.Layout).Map != null)
            {
                settings.AimAssistStrength = 0;
                settings.AimAssist = null;
                settings.AimAssistOutline = false;
            }
            return settings;
        }

        /// <summary>How many buttons and sticks the game changes from its layout.</summary>
        public static int ChangeCount(GameMouseControls game, DesktopControlsSettings desktop)
        {
            var layout = Get(game.Layout);
            int count = DesktopMap.Buttons.Count(id => !Same(Get(game, desktop, id), LayoutFunction(layout, desktop, id)));
            foreach (bool left in new[] { true, false })
                if (Stick(game, desktop, left) != LayoutStick(layout, desktop, left)) count++;
            return count;
        }

        /// <summary>A copy with the button set to the function (null, or what the layout has anyway: back to the layout).</summary>
        public static GameMouseControls With(GameMouseControls game, DesktopControlsSettings desktop, GamepadInputId id, DesktopFunction? function)
        {
            var copy = game.Copy();
            if (function == null || Same(function, LayoutFunction(Get(game.Layout), desktop, id))) copy.Map.Remove(id);
            else copy.Map[id] = function.Copy();
            return copy;
        }

        /// <summary>A copy on another layout. Changed buttons and sticks belong to the old layout and go; speeds and aim settings stay.</summary>
        public static GameMouseControls WithLayout(GameMouseControls game, string layout)
        {
            var copy = game.Copy();
            if (Get(layout).Id == Get(game.Layout).Id) return copy;
            copy.Layout = Get(layout).Id;
            return Reset(copy);
        }

        /// <summary>A copy with every button and stick back to the layout.</summary>
        public static GameMouseControls Reset(GameMouseControls game)
        {
            var copy = game.Copy();
            copy.Map.Clear();
            copy.LeftStick = copy.RightStick = null;
            return copy;
        }

        /// <summary>The same function. Compared as stored, so one a later version saved still counts as a change.</summary>
        internal static bool Same(DesktopFunction a, DesktopFunction b) => a.Key == b.Key && a.Mouse == b.Mouse && a.Action == b.Action;

        /// <summary>
        /// The key a direction of a <see cref="StickWasd"/> stick holds, as a scan code: the place on the keyboard, not the
        /// letter. Games mean the places, and on a French layout the letters sit elsewhere. 0 for anything but one direction.
        /// </summary>
        public static ushort WasdScanCode(StickArrows direction) => direction switch
        {
            StickArrows.Up => 0x11,
            StickArrows.Left => 0x1E,
            StickArrows.Down => 0x1F,
            StickArrows.Right => 0x20,
            _ => 0,
        };
    }
}
