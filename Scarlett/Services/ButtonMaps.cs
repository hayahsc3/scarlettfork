using Scarlett.Models;
using System.Collections.Generic;

namespace Scarlett.Services
{
    /// <summary>What a slot holds, as people choose it.</summary>
    internal enum FunctionKind
    {
        /// <summary>Untouched: the button itself (primary) or nothing (secondary).</summary>
        Default,
        /// <summary>The button sends nothing.</summary>
        Nothing,
        /// <summary>Another controller button (primary only, written to the controller chip).</summary>
        ControllerButton,
        /// <summary>A keyboard key or combination (a KeyCombo value).</summary>
        Keyboard,
        /// <summary>A Windows action (a HoldShortcuts action id; secondary only).</summary>
        WindowsAction,
        /// <summary>The mouse wheel, up or down (secondary only).</summary>
        MouseWheel,
        /// <summary>Back paddles' primary only: the paddle switches the other buttons to their secondary function while held.</summary>
        SecondaryFunction,
    }

    /// <summary>One function a slot can hold. Make them with the static members (ButtonFunction.Keyboard(…) etc.).</summary>
    internal readonly record struct ButtonFunction(FunctionKind Kind, GamepadInputId Button = GamepadInputId.Nothing, int Key = 0, string? Action = null)
    {
        public static ButtonFunction Default => new(FunctionKind.Default);
        public static ButtonFunction None => new(FunctionKind.Nothing);
        public static ButtonFunction Secondary => new(FunctionKind.SecondaryFunction);
        public static ButtonFunction Controller(GamepadInputId button) => new(FunctionKind.ControllerButton, button);
        /// <summary>keyCombo: a virtual-key code, with KeyCombo modifier flags for a combination (what KeyPicker.Picked gives).</summary>
        public static ButtonFunction Keyboard(int keyCombo) => new(FunctionKind.Keyboard, Key: keyCombo);
        /// <summary>action: one of <see cref="ControllerMap.WindowsActions"/>.</summary>
        public static ButtonFunction Windows(string action) => new(FunctionKind.WindowsAction, Action: action);
        /// <summary>function: MouseLayouts.WheelUp or WheelDown.</summary>
        public static ButtonFunction Wheel(string function) => new(FunctionKind.MouseWheel, Action: function);
    }

    /// <summary>
    /// The buttons' primaries as the settings keep them, for the Global map and each game's own: the controller button
    /// each sends (<c>DefaultPadRemap</c>, <c>GamePadRemaps</c>) and the key it types (<c>DefaultControllerMap</c>,
    /// <c>GameControllerMaps</c>). A game's map holds only what differs, and follows the Global map for the rest. A
    /// game's map is named by its key, null being the Global map. Changes the settings' own dictionaries and never saves:
    /// <see cref="ControllerMap"/> does, and says what a device can take. Free of Windows calls, so the tests can check it.
    /// </summary>
    internal sealed class ButtonMaps
    {
        private readonly Dictionary<GamepadInputId, GamepadInputId> _pads;
        private readonly Dictionary<string, Dictionary<GamepadInputId, GamepadInputId>> _gamePads;
        private readonly Dictionary<GamepadInputId, int> _keys;
        private readonly Dictionary<string, Dictionary<GamepadInputId, int>> _gameKeys;

        internal ButtonMaps(Dictionary<GamepadInputId, GamepadInputId> pads, Dictionary<string, Dictionary<GamepadInputId, GamepadInputId>> gamePads,
            Dictionary<GamepadInputId, int> keys, Dictionary<string, Dictionary<GamepadInputId, int>> gameKeys)
        {
            _pads = pads;
            _gamePads = gamePads;
            _keys = keys;
            _gameKeys = gameKeys;
        }

        /// <summary>What a button sends untouched: itself, and nothing for a back paddle.</summary>
        private static GamepadInputId Self(GamepadInputId id) => SecondaryLayer.IsPaddle(id) ? GamepadInputId.Nothing : id;

        /// <summary>A button's primary from the controller button and the key it has in a map.</summary>
        internal static (ButtonFunction Function, bool IsDefault, int Alongside) Read(GamepadInputId id, GamepadInputId output, int key)
        {
            if (KeyCombo.Key(key) == 0) key = 0;
            var self = Self(id);
            if (output != self) return output == GamepadInputId.Nothing
                ? (ButtonFunction.None, false, 0)
                : (ButtonFunction.Controller(output), false, key);
            if (key != 0) return (ButtonFunction.Keyboard(key), false, 0);
            return (SecondaryLayer.IsPaddle(id) ? ButtonFunction.None : ButtonFunction.Default, true, 0);
        }

        /// <summary>The game's map has a setting of its own for the button.</summary>
        internal bool IsOwn(string game, GamepadInputId id) =>
            (_gamePads.TryGetValue(game, out var pads) && pads.ContainsKey(id)) || (_gameKeys.TryGetValue(game, out var keys) && keys.ContainsKey(id));

        /// <summary>A game's map: drop its own setting for the button, so it follows the Global map.</summary>
        internal void Follow(string game, GamepadInputId id)
        {
            WritePad(game, id, null);
            WriteKey(game, id, null);
        }

        /// <summary>
        /// Set a button's primary (Default, Nothing, ControllerButton or Keyboard). False, with nothing changed, for a
        /// keyboard function without a key and for the other kinds. <paramref name="globalIsDefault"/>: the Global map
        /// leaves the button as it is. <paramref name="chip"/>: Scarlett writes the controller chip here.
        /// </summary>
        internal bool Set(string? game, GamepadInputId id, ButtonFunction function, bool globalIsDefault, bool chip)
        {
            bool paddle = SecondaryLayer.IsPaddle(id);
            var self = Self(id);
            switch (function.Kind)
            {
                case FunctionKind.Default:
                    // A game's map only needs its own setting when the default map changes the button.
                    if (game == null || globalIsDefault) { WritePad(game, id, null); WriteKey(game, id, null); }
                    else { if (chip) WritePad(game, id, self); WriteKey(game, id, 0); }
                    return true;
                case FunctionKind.Nothing:
                    WritePad(game, id, GamepadInputId.Nothing);
                    WriteKey(game, id, game == null ? null : 0);
                    return true;
                case FunctionKind.ControllerButton:
                    WritePad(game, id, function.Button);
                    WriteKey(game, id, game == null ? null : 0);
                    return true;
                case FunctionKind.Keyboard:
                    if (KeyCombo.Key(function.Key) == 0) return false;
                    // A paddle types only the key (the chip types it, or F13 / F14 that Scarlett turns into it); a front
                    // button stays itself and the key is typed alongside it in games.
                    if (paddle || game == null || chip) WritePad(game, id, paddle ? GamepadInputId.Nothing : self);
                    WriteKey(game, id, function.Key);
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>value: an output; null = remove (follow the default, or the button itself in the default map).</summary>
        private void WritePad(string? game, GamepadInputId id, GamepadInputId? value)
        {
            Dictionary<GamepadInputId, GamepadInputId> pads;
            if (game == null) pads = _pads;
            else if (!_gamePads.TryGetValue(game, out pads!))
                _gamePads[game] = pads = new Dictionary<GamepadInputId, GamepadInputId>();
            if (value is { } v && !(game == null && v == Self(id))) pads[id] = v;
            else pads.Remove(id);
            if (game != null && pads.Count == 0) _gamePads.Remove(game);
        }

        /// <summary>key: a KeyCombo value; 0 = nothing in this game's map; null = remove (follow the default).</summary>
        private void WriteKey(string? game, GamepadInputId id, int? key)
        {
            var keys = _keys;
            if (game != null && !_gameKeys.TryGetValue(game, out keys!))
                _gameKeys[game] = keys = new Dictionary<GamepadInputId, int>();
            if (key is int value && (value != 0 || game != null)) keys[id] = value;
            else keys.Remove(id);
            if (game != null && keys.Count == 0) _gameKeys.Remove(game);
        }
    }
}
