using Scarlett.Models;
using Scarlett.Services;
using System.Collections.Generic;
using Xunit;
using Pads = System.Collections.Generic.Dictionary<Scarlett.Models.GamepadInputId, Scarlett.Models.GamepadInputId>;
using Keys = System.Collections.Generic.Dictionary<Scarlett.Models.GamepadInputId, int>;

namespace Scarlett.Tests
{
    /// <summary>
    /// What setting a button does to the maps in the settings file (ButtonMaps): the Global map, each game's own over
    /// it, and a game back on the Global map. Checked on the stored values, since those are what the next start reads.
    /// </summary>
    public sealed class ButtonMapsTests
    {
        private const string Hades = "steam:1145360", Portal = "steam:620";
        private const int KeyH = 0x48, KeyJ = 0x4A;

        private readonly Pads _pads = new();
        private readonly Dictionary<string, Pads> _gamePads = new();
        private readonly Keys _keys = new();
        private readonly Dictionary<string, Keys> _gameKeys = new();

        private ButtonMaps Maps => new(_pads, _gamePads, _keys, _gameKeys);

        private bool Global(GamepadInputId id, ButtonFunction function) => Maps.Set(null, id, function, globalIsDefault: false, chip: true);
        private bool InHades(GamepadInputId id, ButtonFunction function, bool globalIsDefault, bool chip = true) =>
            Maps.Set(Hades, id, function, globalIsDefault, chip);

        [Fact]
        public void AButtonChangedInTheGlobalMapIsKeptAndSetToDefaultLeavesNothingBehind()
        {
            Assert.True(Global(GamepadInputId.A, ButtonFunction.Controller(GamepadInputId.B)));
            Assert.Equal(new Pads { [GamepadInputId.A] = GamepadInputId.B }, _pads);
            Assert.True(Global(GamepadInputId.A, ButtonFunction.Default));
            Assert.Empty(_pads);
            Assert.Empty(_keys);
        }

        [Fact]
        public void AGamesButtonChangesNeitherTheGlobalMapNorAnotherGame()
        {
            Global(GamepadInputId.A, ButtonFunction.Controller(GamepadInputId.B));
            Maps.Set(Portal, GamepadInputId.A, ButtonFunction.Controller(GamepadInputId.Y), globalIsDefault: false, chip: true);
            InHades(GamepadInputId.A, ButtonFunction.Controller(GamepadInputId.X), globalIsDefault: false);

            Assert.Equal(GamepadInputId.B, _pads[GamepadInputId.A]);
            Assert.Equal(GamepadInputId.Y, _gamePads[Portal][GamepadInputId.A]);
            Assert.Equal(GamepadInputId.X, _gamePads[Hades][GamepadInputId.A]);
        }

        [Fact]
        public void ANewControllerButtonDropsTheKeyTheButtonHad()
        {
            Global(GamepadInputId.A, ButtonFunction.Keyboard(KeyH));
            Global(GamepadInputId.A, ButtonFunction.Controller(GamepadInputId.B));
            Assert.Empty(_keys);
            // In a game the Global map's key would come through, so the game says "no key" itself.
            InHades(GamepadInputId.A, ButtonFunction.Controller(GamepadInputId.X), globalIsDefault: false);
            Assert.Equal(new Keys { [GamepadInputId.A] = 0 }, _gameKeys[Hades]);
        }

        [Fact]
        public void DefaultInAGameUndoesWhatTheGlobalMapChanged()
        {
            // Global sends B and types H for A. "A" picked for A in this game has to win over both.
            Assert.True(InHades(GamepadInputId.A, ButtonFunction.Default, globalIsDefault: false));
            Assert.Equal(new Pads { [GamepadInputId.A] = GamepadInputId.A }, _gamePads[Hades]);
            Assert.Equal(new Keys { [GamepadInputId.A] = 0 }, _gameKeys[Hades]);
        }

        [Fact]
        public void DefaultForABackPaddleInAGameIsNothing()
        {
            InHades(GamepadInputId.BackLeft, ButtonFunction.Default, globalIsDefault: false);
            Assert.Equal(new Pads { [GamepadInputId.BackLeft] = GamepadInputId.Nothing }, _gamePads[Hades]);
        }

        [Fact]
        public void DefaultInAGameNeedsNoSettingWhenTheGlobalMapLeavesTheButtonAlone()
        {
            InHades(GamepadInputId.A, ButtonFunction.Controller(GamepadInputId.X), globalIsDefault: true);
            InHades(GamepadInputId.A, ButtonFunction.Default, globalIsDefault: true);
            Assert.Empty(_gamePads); // an empty map left behind lists the game as having its own map
            Assert.Empty(_gameKeys);
        }

        [Fact]
        public void AGameFollowsTheGlobalMapAgainForThatButtonOnly()
        {
            InHades(GamepadInputId.A, ButtonFunction.Controller(GamepadInputId.X), globalIsDefault: true);
            InHades(GamepadInputId.B, ButtonFunction.Keyboard(KeyH), globalIsDefault: true);
            Assert.True(Maps.IsOwn(Hades, GamepadInputId.A));

            Maps.Follow(Hades, GamepadInputId.A);
            Assert.False(Maps.IsOwn(Hades, GamepadInputId.A));
            Assert.True(Maps.IsOwn(Hades, GamepadInputId.B));
            Assert.Equal(KeyH, _gameKeys[Hades][GamepadInputId.B]);

            Maps.Follow(Hades, GamepadInputId.B);
            Assert.Empty(_gamePads);
            Assert.Empty(_gameKeys);
        }

        [Fact]
        public void AKeyAloneMakesTheButtonTheGamesOwn()
        {
            // Without the chip a game's map can hold keys only.
            InHades(GamepadInputId.A, ButtonFunction.Keyboard(KeyH), globalIsDefault: true, chip: false);
            Assert.Empty(_gamePads);
            Assert.True(Maps.IsOwn(Hades, GamepadInputId.A));
        }

        [Fact]
        public void AFrontButtonWithAKeyStaysItselfInAGame()
        {
            // Global sends B for A: with a key picked for A in this game, A is A again and types the key.
            InHades(GamepadInputId.A, ButtonFunction.Keyboard(KeyH), globalIsDefault: false);
            Assert.Equal(new Pads { [GamepadInputId.A] = GamepadInputId.A }, _gamePads[Hades]);
            Assert.Equal(new Keys { [GamepadInputId.A] = KeyH }, _gameKeys[Hades]);
        }

        [Fact]
        public void ABackPaddleWithAKeySendsOnlyTheKey()
        {
            _pads[GamepadInputId.BackLeft] = GamepadInputId.DPadLeft; // what setup gives it
            Global(GamepadInputId.BackLeft, ButtonFunction.Keyboard(KeyH));
            Assert.Empty(_pads);
            Assert.Equal(KeyH, _keys[GamepadInputId.BackLeft]);

            InHades(GamepadInputId.BackLeft, ButtonFunction.Keyboard(KeyJ), globalIsDefault: false);
            Assert.Equal(GamepadInputId.Nothing, _gamePads[Hades][GamepadInputId.BackLeft]);
            Assert.Equal(KeyJ, _gameKeys[Hades][GamepadInputId.BackLeft]);
        }

        [Fact]
        public void NothingSilencesTheButtonAndItsKey()
        {
            _keys[GamepadInputId.Y] = KeyH;
            InHades(GamepadInputId.Y, ButtonFunction.None, globalIsDefault: false);
            Assert.Equal(GamepadInputId.Nothing, _gamePads[Hades][GamepadInputId.Y]);
            Assert.Equal(0, _gameKeys[Hades][GamepadInputId.Y]);

            Global(GamepadInputId.Y, ButtonFunction.None);
            Assert.Equal(GamepadInputId.Nothing, _pads[GamepadInputId.Y]);
            Assert.Empty(_keys);
        }

        [Fact]
        public void AKeyboardFunctionWithoutAKeyIsRefusedAndChangesNothing()
        {
            Global(GamepadInputId.A, ButtonFunction.Controller(GamepadInputId.B));
            Assert.False(Global(GamepadInputId.A, ButtonFunction.Keyboard(0)));
            Assert.False(Global(GamepadInputId.A, ButtonFunction.Windows(HoldShortcuts.TaskView)));
            Assert.Equal(new Pads { [GamepadInputId.A] = GamepadInputId.B }, _pads);
            Assert.Empty(_keys);
        }

        // ------------------------------------------------------------------ reading a button back

        [Fact]
        public void AnUntouchedButtonReadsAsDefault()
        {
            Assert.Equal((ButtonFunction.Default, true, 0), ButtonMaps.Read(GamepadInputId.A, GamepadInputId.A, 0));
            Assert.Equal((ButtonFunction.None, true, 0), ButtonMaps.Read(GamepadInputId.BackLeft, GamepadInputId.Nothing, 0));
        }

        [Fact]
        public void AChangedButtonReadsAsWhatWasPicked()
        {
            Assert.Equal((ButtonFunction.Controller(GamepadInputId.B), false, 0), ButtonMaps.Read(GamepadInputId.A, GamepadInputId.B, 0));
            Assert.Equal((ButtonFunction.None, false, 0), ButtonMaps.Read(GamepadInputId.A, GamepadInputId.Nothing, 0));
            Assert.Equal((ButtonFunction.Keyboard(KeyH), false, 0), ButtonMaps.Read(GamepadInputId.A, GamepadInputId.A, KeyH));
            Assert.Equal((ButtonFunction.Keyboard(KeyH), false, 0), ButtonMaps.Read(GamepadInputId.BackLeft, GamepadInputId.Nothing, KeyH));
        }

        [Fact]
        public void AKeyFromTheOldPageShowsBesideTheControllerButton() =>
            Assert.Equal((ButtonFunction.Controller(GamepadInputId.B), false, KeyH), ButtonMaps.Read(GamepadInputId.A, GamepadInputId.B, KeyH));
    }
}
