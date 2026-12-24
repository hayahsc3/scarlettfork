using Microsoft.UI.Dispatching;
using Scarlett.Models;
using Scarlett.Services.MouseControls;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Scarlett.Services
{
    internal sealed class GameControllerMapping : IDisposable
    {
        internal static readonly (GamepadInputId Id, string Label, uint Mask)[] Buttons =
        {
            (GamepadInputId.A, "A", 0x1000), (GamepadInputId.B, "B", 0x2000),
            (GamepadInputId.X, "X", 0x4000), (GamepadInputId.Y, "Y", 0x8000),
            (GamepadInputId.LB, "LB", 0x0100), (GamepadInputId.RB, "RB", 0x0200),
            (GamepadInputId.LT, "LT", 1 << 16), (GamepadInputId.RT, "RT", 1 << 17),
            (GamepadInputId.LS, "Left stick click", 0x0040), (GamepadInputId.RS, "Right stick click", 0x0080),
            (GamepadInputId.DPadUp, "D-pad up", 0x0001), (GamepadInputId.DPadDown, "D-pad down", 0x0002),
            (GamepadInputId.DPadLeft, "D-pad left", 0x0004), (GamepadInputId.DPadRight, "D-pad right", 0x0008),
            (GamepadInputId.BackLeft, "Left back button", 0), (GamepadInputId.BackRight, "Right back button", 0),
        };

        // The chip mapping protocol (from the Linux hid-asus Ally driver, written first for the original Ally) on the
        // Ally X and Xbox Allys' controller (0B05:1B4C) and the original ROG Ally's (0B05:1ABE). Not the X20: Scarlett
        // doesn't open its controller (see ControllerFeel.Supports).
        internal static bool HardwareRemappingAvailable => AllyModel.Current?.BoardPrefix is "RC71L" or "RC72L" or "RC73X" or "RC73Y";

        /// <summary>
        /// A button's name for people. The letters and letters-plus-number names (A, LB, LT) read the same everywhere;
        /// the ones that are words go through the resources, so they can be translated.
        /// </summary>
        internal static string LabelOf(GamepadInputId id) => id switch
        {
            GamepadInputId.LS => L10n.Get("LeftStickClick"),
            GamepadInputId.RS => L10n.Get("RightStickClick"),
            GamepadInputId.DPadUp => L10n.Get("DPadUp"),
            GamepadInputId.DPadDown => L10n.Get("DPadDown"),
            GamepadInputId.DPadLeft => L10n.Get("DPadLeft"),
            GamepadInputId.DPadRight => L10n.Get("DPadRight"),
            GamepadInputId.BackLeft => L10n.Get("LeftBackButton"),
            GamepadInputId.BackRight => L10n.Get("RightBackButton"),
            _ => Buttons.First(b => b.Id == id).Label,
        };

        /// <summary>
        /// The controller output a button produces in a map (game = null: the default map). Missing = itself. As stored:
        /// it only applies while no other app has the mapping (<see cref="PowerService.AppHasMapping"/>).
        /// </summary>
        internal static GamepadInputId OutputOf(Game? game, GamepadInputId id, bool inherit = true)
        {
            var self = AllyController.IsBackButton(id) ? GamepadInputId.Nothing : id;
            if (!HardwareRemappingAvailable) return self;
            var settings = SettingsStore.Data;
            if (game != null && settings.GamePadRemaps.TryGetValue(game.Key, out var own) && own.TryGetValue(id, out var o)) return o;
            if ((game == null || inherit) && settings.DefaultPadRemap.TryGetValue(id, out var d)) return d;
            return self;
        }

        /// <summary>On supported controllers, the chip is queried before trigger ranges are written.</summary>
        internal static bool TriggerRangesAvailable => HardwareRemappingAvailable;

        /// <summary>A map's trigger ranges (game = null: the default). A game without its own uses the default when inherit is set.</summary>
        internal static TriggerRange? TriggersOf(Game? game, bool inherit = true)
        {
            var settings = SettingsStore.Data;
            if (game != null && settings.GameTriggers.TryGetValue(game.Key, out var own)) return own;
            return game == null || inherit ? settings.DefaultTriggers : null;
        }

        /// <summary>Stick dead zones and vibration strength: on the Allys whose chip takes them (see ControllerFeel.Supports).</summary>
        internal static bool ControllerFeelAvailable => ControllerFeel.Supports(AllyModel.Current?.BoardPrefix);

        /// <summary>A map's stick dead zones as stored (game = null: the default). A game without its own uses the default when inherit is set.</summary>
        internal static StickDeadZones? DeadZonesOf(Game? game, bool inherit = true)
        {
            var settings = SettingsStore.Data;
            if (game != null && settings.GameDeadZones.TryGetValue(game.Key, out var own)) return own;
            return game == null || inherit ? settings.DefaultDeadZones : null;
        }

        /// <summary>A map's vibration strength as stored, by the same rule as <see cref="DeadZonesOf"/>.</summary>
        internal static int? VibrationOf(Game? game, bool inherit = true)
        {
            var settings = SettingsStore.Data;
            if (game != null && settings.GameVibration.TryGetValue(game.Key, out var own)) return own;
            return game == null || inherit ? settings.DefaultVibration : null;
        }

        /// <summary>
        /// What to write to the chip for a map: nothing on other hardware, while the app in control has the mapping (the
        /// same rule as the buttons), or before either setting was ever changed here.
        /// </summary>
        private static ChipFeel? FeelFor(Game? map)
        {
            if (!ControllerFeelAvailable || PowerService.AppHasMapping) return null;
            var settings = SettingsStore.Data;
            var zones = ControllerFeel.DeadZonesFor(map != null && settings.GameDeadZones.TryGetValue(map.Key, out var z) ? z : null,
                settings.DefaultDeadZones, settings.GameDeadZones.Count > 0);
            var strength = ControllerFeel.VibrationFor(map != null && settings.GameVibration.TryGetValue(map.Key, out var v) ? v : (int?)null,
                settings.DefaultVibration, settings.GameVibration.Count > 0);
            if (zones == null && strength == null) return null;
            return new ChipFeel(zones, strength, ControllerFeel.SetsTriggerMotors(AllyModel.Current?.BoardPrefix));
        }

        /// <summary>The vibration strength for a map by <see cref="FeelFor"/>'s rule (null: never set, the device's own).</summary>
        private static int? VibrationFor(Game? map)
        {
            var settings = SettingsStore.Data;
            return ControllerFeel.VibrationFor(map != null && settings.GameVibration.TryGetValue(map.Key, out var v) ? v : (int?)null,
                settings.DefaultVibration, settings.GameVibration.Count > 0);
        }

        private static int _feelPreview;

        /// <summary>
        /// While the stick and vibration settings are on screen: the chip carries the map being edited (ControllerMap.PadMap)
        /// rather than the one in front, so a game's dead zones show on the stick picture and its vibration is felt. Calls
        /// nest; the last one off puts the context's own values back.
        /// </summary>
        internal static void PreviewFeel(bool on)
        {
            _feelPreview = Math.Max(0, _feelPreview + (on ? 1 : -1));
            if (_instance is { } m) m.ApplyChip(m._chipGame, m._chipInGame, force: true);
        }

        /// <summary>The keyboard key a button types in a map (0 = none).</summary>
        internal static int KeyOf(Game? game, GamepadInputId id)
        {
            var settings = SettingsStore.Data;
            if (game != null && settings.GameControllerMaps.TryGetValue(game.Key, out var own) && own.TryGetValue(id, out var k)) return k;
            return settings.DefaultControllerMap.GetValueOrDefault(id);
        }

        /// <summary>
        /// The secondary functions in effect in a map (game = null: the Global map's): a game's own over the Global map's
        /// per button, a game's own nothing leaving the button out (SecondaryLayer.InEffect).
        /// </summary>
        internal static Dictionary<GamepadInputId, SecondaryFunction> SecondariesOf(Game? game)
        {
            var settings = SettingsStore.Data;
            return SecondaryLayer.InEffect(settings.SecondaryFunctions,
                game != null && settings.GameSecondaryFunctions.TryGetValue(game.Key, out var own) ? own : null);
        }

        private static GameControllerMapping? _instance;
        private static int _rawTriggers;

        /// <summary>
        /// While the trigger settings are on screen: the chip reports the triggers' whole travel (no actuation point), so
        /// the meter shows how far you really pull. Calls nest; the last one off puts the actuation points back.
        /// </summary>
        internal static void ShowRawTriggers(bool on)
        {
            _rawTriggers = Math.Max(0, _rawTriggers + (on ? 1 : -1));
            if (_instance is { } m) m.ApplyChip(m._chipGame, m._chipInGame, force: true);
        }

        /// <summary>The controller was reconnected (see <see cref="AllyController.Reconnect"/>): write the chip's mapping again, and the lighting.</summary>
        internal static void Rewrite()
        {
            if (_instance is { } m) m.ApplyChip(m._chipGame, m._chipInGame, force: true);
            AllyLighting.Reapply("controller reset");
        }

        /// <summary>
        /// A safe start was lifted (SafeStart; UI thread): the chip is written for the window in front now, as at start,
        /// rather than at the next change of context or the next upkeep.
        /// </summary>
        internal static void WriteAfterSafeStart() => _instance?.RefreshContext(force: true);

        /// <summary>The player just gave the buttons to Armoury Crate: Scarlett's mapping comes off the chip at the next write, whichever run of Scarlett wrote it.</summary>
        internal static bool GiveBackOwed { get; set; }

        /// <summary>
        /// Take Scarlett's mapping off the controller, once: Armoury Crate gets the buttons (PowerService.MakerHasButtons).
        /// Dead zones and vibration go back to the chip's own only where Scarlett ever set them. On a worker thread.
        /// </summary>
        /// <param name="handover">Armoury Crate's services are about to start: only worth doing at once, because later it
        /// could go over their mapping. Otherwise a controller that doesn't answer is asked a few times.</param>
        internal static void GiveBack(bool handover = false)
        {
            var asked = System.Diagnostics.Stopwatch.StartNew();
            bool Wanted() => PowerService.MakerHasButtons && (!handover || asked.ElapsedMilliseconds < ArmouryCrateScripts.GiveBackPause - 200);
            var settings = SettingsStore.Data;
            var feel = !ControllerFeelAvailable ? null : new ChipFeel(
                settings.DefaultDeadZones != null || settings.GameDeadZones.Count > 0 ? new StickDeadZones() : null,
                settings.DefaultVibration != null || settings.GameVibration.Count > 0 ? ControllerFeel.VibrationDefault : null,
                ControllerFeel.SetsTriggerMotors(AllyModel.Current?.BoardPrefix));
            System.Threading.Interlocked.Increment(ref _givingBack);
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                try { AllyController.GiveBack(Wanted, feel, tries: handover ? 1 : 4); }
                catch (Exception ex) { DebugLogger.Log("[Ally] giving the buttons back failed: " + ex.Message); }
                finally { System.Threading.Interlocked.Decrement(ref _givingBack); }
            });
        }

        /// <summary>A <see cref="GiveBack"/> is on its way: it marks the chip as Armoury Crate's itself, and would do nothing if that had been done before its turn.</summary>
        private static int _givingBack;

        /// <summary>Whether Armoury Crate had the buttons when the maps and keys were last read (<see cref="RefreshContext(bool, bool)"/>).</summary>
        private bool _makerSeen;

        /// <summary>
        /// Who controls the device changed: when that gave Armoury Crate the buttons or took them away, the chip is written
        /// (or left) and Scarlett's keys and secondary functions read again. False when nothing changed. UI thread.
        /// </summary>
        internal static bool FollowMaker()
        {
            if (_instance is not { } m || m._makerSeen == PowerService.MakerHasButtons) return false;
            m.RefreshContext(force: true);
            return true;
        }

        private Game? _chipGame;
        private bool _chipInGame;
        /// <summary>The chip was last written with the back paddles typing for desktop controls (see <see cref="DesktopPaddle"/>).</summary>
        private bool _chipDesktop;

        /// <summary>Desktop controls are on for the app in front (DesktopControlsService says so). UI thread.</summary>
        private static bool _desktop;

        /// <summary>
        /// Desktop controls switched on or off. While they are on, the back paddles type their stand-in keys for
        /// DesktopControlsService, which presses each paddle's Desktop map function (see <see cref="DesktopPaddle"/>),
        /// and this class types nothing of its own for them. That holds in a game they were turned on for too: the chip
        /// is then written as outside games, not with the game's map (see <see cref="RefreshContext(bool)"/>). Off puts
        /// everything back as it was. UI thread.
        /// </summary>
        /// <param name="settings">The map they run on: the Desktop map, or a game's Mouse controls.</param>
        internal static void SetDesktop(bool on, DesktopControlsSettings? settings = null)
        {
            if (on && settings != null)
            {
                // The paddles are written again when another map runs that uses them differently.
                bool same = _desktopSettings is { } before && PaddleDoes(before, GamepadInputId.BackLeft) == PaddleDoes(settings, GamepadInputId.BackLeft)
                    && PaddleDoes(before, GamepadInputId.BackRight) == PaddleDoes(settings, GamepadInputId.BackRight);
                _desktopSettings = settings;
                if (_desktop && same) return;
            }
            else if (_desktop == on) return;
            _desktop = on;
            // Beside Armoury Crate, which may have put the chip in its Desktop mode since Scarlett last wrote to it: the next
            // write sets the gamepad mode again, or a game's mouse controls would get no buttons and the paddles would go to
            // the wrong mode's table. Not where Armoury Crate has the buttons: Scarlett writes nothing then.
            if (on && !PowerService.ScarlettControl && !PowerService.MakerHasButtons) AllyController.ForgetMode();
            _instance?.RefreshContext(force: true);
        }

        private static DesktopControlsSettings? _desktopSettings;

        private static bool PaddleDoes(DesktopControlsSettings settings, GamepadInputId id) => DesktopMap.KindOf(DesktopMap.Get(settings, id)) != DesktopFunctionKind.Nothing;

        /// <summary>
        /// What the chip sends for a back paddle while desktop controls are on: its stand-in key when its Desktop map
        /// function does something (DesktopControlsService watches the key and presses the function), nothing otherwise.
        /// Secondary-function paddles are left out by the caller: they keep their stand-in key everywhere.
        /// </summary>
        private static AllyController.Output DesktopPaddle(GamepadInputId id) =>
            PaddleDoes(_desktopSettings ?? SettingsStore.Data.DesktopControls ?? new DesktopControlsSettings(), id)
                ? new AllyController.Output(GamepadInputId.Nothing, SentinelOf(id))
                : new AllyController.Output(GamepadInputId.Nothing, 0);
        private DateTime _chipAt, _lastTick;

        /// <summary>
        /// Write the controller chip's mapping: a game's (or the default) map while a game is in front; outside games
        /// every button is itself except the back buttons, which keep the default map's setting. A back paddle set to
        /// Secondary function types only its stand-in key, everywhere.
        /// </summary>
        private void ApplyChip(Game? game, bool inGame, bool force = false, bool resend = true)
        {
            // A safe start (SafeStart): the chip keeps what the run before wrote. Nothing is recorded as written either,
            // so the paddles' keep-back (which needs it) stays off; the write at exit is skipped too (RestoreChipForExit).
            if (_exited || SafeStart.Active) return;
            bool samePlace = inGame == _chipInGame && game?.Key == _chipGame?.Key;
            if (!force && samePlace) return;
            _chipGame = game; _chipInGame = inGame;
            _chipAt = Devices.AllyChipWrites.CountFrom(_chipAt, DateTime.UtcNow, everything: force && resend, samePlace);
            if (HardwareRemappingAvailable && !MayWriteChip()) return;
            // Triggers: the game's own (or the default) while it's in front; the default everywhere else.
            var triggers = !TriggerRangesAvailable ? null
                : _rawTriggers > 0 ? new TriggerRange()
                : (TriggersOf(inGame ? game : null) ?? new TriggerRange()).Copy();
            // Dead zones and vibration: like the triggers, or the map being edited while its settings are on screen.
            var feel = FeelFor(_feelPreview > 0 ? ControllerMap.PadMap : inGame ? game : null);
            // A controller that takes vibration strength alone (the Legion Go's): the same values and context, through the
            // device's own capability, which writes only values picked on that device, and only when they change.
            if (Devices.Handheld.Current.ControllerConfig?.Vibration is { } vibration)
                vibration.Apply(VibrationFor(_feelPreview > 0 ? ControllerMap.PadMap : inGame ? game : null));
            // A third-party app in control (G-Helper, Handheld Companion) writes its own button mapping: only the trigger
            // ranges are Scarlett's then (PowerService.ThirdPartyHasButtons). Rewritten when that ends.
            if (!HardwareRemappingAvailable || PowerService.ThirdPartyHasButtons)
            {
                if (HardwareRemappingAvailable)
                    LogOnce(ref _paddleLog, "[Keys] another app is in control of the controller: the paddles aren't written, so "
                        + "secondary functions and paddle keys can't work while it runs");
                if (triggers != null || feel != null)
                    _ = System.Threading.Tasks.Task.Run(() =>
                    {
                        try { AllyController.Apply(null, triggers, force && resend, feel); }
                        catch (Exception ex) { DebugLogger.Log("[Ally] trigger ranges failed: " + ex.Message); }
                    });
                _chipOutputs = null;
                EndSilence();
                return;
            }
            bool desktop = _desktop && !inGame;
            _chipDesktop = desktop;
            var snapshot = AllyController.Remappable.Concat(new[] { GamepadInputId.BackLeft, GamepadInputId.BackRight }).Distinct()
                .ToDictionary(id => id, id =>
                {
                    if (!inGame && !AllyController.IsBackButton(id)) return new AllyController.Output(id, 0);
                    if (IsSecondaryPaddle(id)) return new AllyController.Output(GamepadInputId.Nothing, SentinelOf(id));
                    if (desktop) return DesktopPaddle(id);
                    var map = inGame ? game : null;
                    return new AllyController.Output(OutputOf(map, id), AllyController.IsBackButton(id) ? ChipKey(map, id) : 0);
                });
            LogOnce(ref _paddleLog, $"[Keys] paddles written: left {PaddleText(snapshot[GamepadInputId.BackLeft])}, "
                + $"right {PaddleText(snapshot[GamepadInputId.BackRight])}");
            _chipOutputs = snapshot;
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                try { AllyController.Apply(id => snapshot[id], triggers, force && resend, feel); }
                catch (Exception ex) { DebugLogger.Log("[Ally] mapping failed: " + ex.Message); }
            });
            // A hold in progress ends with the context: the buttons are written as this map has them (above), and the
            // next poll starts keeping them back again if the paddle is still held.
            EndSilence();
            _silenceAsked = false;
        }

        /// <summary>
        /// Whether Scarlett may write the Ally's controller chip now. Not before first-run setup is finished: until then
        /// nobody has chosen anything in Scarlett, and the player's Armoury Crate mapping is on it (finishing setup saves
        /// the settings, which writes the chip). Not while Armoury Crate has the buttons, not even the triggers: Scarlett's
        /// mapping is taken off once when the player chooses that (<see cref="GiveBackOwed"/>) or hands the device over
        /// (PowerService.BeginHandingButtons). Found out any other way, Armoury Crate already runs and may have written
        /// the player's mapping, so what is on the chip stays.
        /// </summary>
        private bool MayWriteChip()
        {
            bool maker = PowerService.MakerHasButtons;
            if (!maker) AllyController.LeftToMaker = false;
            if (!maker && SettingsStore.Data.OnboardingCompleted) return true;
            LogOnce(ref _paddleLog, maker ? "[Keys] Armoury Crate has the buttons: Scarlett's maps, paddle keys and secondary functions are off"
                : "[Keys] first-run setup isn't finished: nothing is written to the controller yet");
            if (maker)
            {
                if (GiveBackOwed) GiveBack();
                else if (System.Threading.Volatile.Read(ref _givingBack) == 0) AllyController.LeftToMaker = true;
            }
            GiveBackOwed = false;
            _chipOutputs = null;
            EndSilence();
            return false;
        }

        // ------------------------------------------------------------------ keeping a button's own press back (SecondarySilence)

        /// <summary>What ApplyChip last wrote to the chip for each button (null: Scarlett isn't writing it). Read by the silence writer.</summary>
        private volatile IReadOnlyDictionary<GamepadInputId, AllyController.Output>? _chipOutputs;
        /// <summary>The buttons kept back while the paddle is held in the map in front, and their stand-in keys.</summary>
        private volatile IReadOnlyDictionary<GamepadInputId, ushort> _silencePlan = new Dictionary<GamepadInputId, ushort>();
        /// <summary>The chip should have the buttons kept back (UI thread writes; the silence writer reads).</summary>
        private volatile bool _silenceWanted;
        /// <summary>What the silence writer last wrote: the buttons kept back, or the map.</summary>
        private volatile bool _silenceWritten;
        /// <summary>The silence writer is running (1), so a change is picked up by it rather than starting another.</summary>
        private int _silenceWriter;
        /// <summary>SecondaryKeyHook's token for the hold in progress (or the last one), ended once the chip has its map back.</summary>
        private volatile int _silenceToken;
        /// <summary>Whether the buttons can be kept back was asked for this press of the paddle (once per press: see UpdateSilence).</summary>
        private bool _silenceAsked;
        /// <summary>After a sleep the paddle has to be seen let go once: its key-up can be lost with the controller, and would hold the buttons back for good.</summary>
        private bool _silenceWaits;
        private string? _silenceBlockedLog;
        private int _silenceLogs;
        private const int SilenceLogBudget = 12;

        /// <summary>
        /// Keep the buttons back while a Secondary-function paddle is held, and give them back when it is let go (see
        /// <see cref="SecondarySilence"/>). UI thread, on every poll.
        /// </summary>
        private void UpdateSilence(bool layerHeld)
        {
            if (!layerHeld) _silenceAsked = _silenceWaits = false;
            if (layerHeld && !_silenceWanted && !_silenceAsked && !_silenceWaits)
            {
                _silenceAsked = true;
                var plan = _silencePlan;
                // Asked once per press of the paddle: the frozen-game check looks at the frozen processes.
                string? blocked = SecondarySilence.Blocked(SettingsStore.Data.SecondaryHidesOwnPress, plan.Count, _chipOutputs != null,
                    SecondaryKeyHook.Ready, QuickResume.HasSuspendedGames);
                if (blocked != null)
                {
                    if (_silenceBlockedLog != blocked && plan.Count > 0)
                        DebugLogger.Log($"[Keys] the buttons' own presses still reach the game while the paddle is held: {blocked}");
                    _silenceBlockedLog = blocked;
                    _silenceWanted = false;
                    return;
                }
                _silenceBlockedLog = null;
                _silenceToken = SecondaryKeyHook.Use(plan.Values);
                _silenceWanted = true;
                WriteSilence();
            }
            else if (!layerHeld && _silenceWanted) EndSilence();
        }

        /// <summary>Give the buttons back to the map, if they are kept back. The hook keeps taking their keys until the chip has the map again.</summary>
        private void EndSilence()
        {
            if (!_silenceWanted && !_silenceWritten) return;
            _silenceWanted = false;
            WriteSilence();
        }

        /// <summary>
        /// Bring the chip to what <see cref="_silenceWanted"/> says, off the UI thread, one write at a time: a change
        /// made while a write is under way is picked up when it ends, so the last one wins and the map always comes back.
        /// Only the pairs that differ from what the chip has are written (AllyController.Apply).
        /// </summary>
        private void WriteSilence()
        {
            if (Interlocked.Exchange(ref _silenceWriter, 1) == 1) return;
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                while (true)
                {
                    bool want = _silenceWanted;
                    int token = _silenceToken;
                    var normal = _chipOutputs;
                    var plan = _silencePlan;
                    try
                    {
                        if (normal != null)
                        {
                            var outputs = want ? SecondarySilence.Outputs(normal, plan, key => new AllyController.Output(GamepadInputId.Nothing, key)) : normal.ToDictionary(e => e.Key, e => e.Value);
                            var watch = System.Diagnostics.Stopwatch.StartNew();
                            bool ok = AllyController.Apply(id => outputs.TryGetValue(id, out var o) ? o : new AllyController.Output(id, 0),
                                heldTriggers: want ? (SecondarySilence.Trigger(plan, GamepadInputId.LT), SecondarySilence.Trigger(plan, GamepadInputId.RT)) : null);
                            if (_silenceLogs < SilenceLogBudget)
                            {
                                _silenceLogs++;
                                DebugLogger.Log(want
                                    ? $"[Keys] kept back from the game while the paddle is held: {string.Join(", ", plan.Keys)} ({watch.ElapsedMilliseconds} ms{(ok ? "" : ", NOT WRITTEN")})"
                                    : $"[Keys] the buttons are the map's again ({watch.ElapsedMilliseconds} ms{(ok ? "" : ", NOT WRITTEN")})");
                            }
                        }
                    }
                    catch (Exception ex) { DebugLogger.Log("[Keys] keeping the buttons back failed: " + ex.Message); }
                    // Another app or Armoury Crate took the buttons meanwhile, or the write failed: the triggers come back
                    // all the same. What fails here is tried again by the upkeep (Maintain).
                    if (!want) ReturnTriggers();
                    _silenceWritten = want && normal != null;
                    // The keys stop being taken only once the chip no longer types them (a press in between would reach the game).
                    if (!want) SecondaryKeyHook.Stop(token);
                    Volatile.Write(ref _silenceWriter, 0);
                    if (_silenceWanted == want || Interlocked.Exchange(ref _silenceWriter, 1) == 1) break;
                }
            });
        }

        /// <summary>The triggers themselves again, if a hold is over and they aren't (AllyController.ReturnTriggers). On a worker thread.</summary>
        private static void ReturnTriggers()
        {
            if (!AllyController.TriggersAway) return;
            try { AllyController.ReturnTriggers(); }
            catch (Exception ex) { DebugLogger.Log("[Ally] putting the triggers back failed: " + ex.Message); }
        }

        /// <summary>Buttons that can be kept back: those the chip remaps, with the triggers on the Experimental channel.</summary>
        private static IReadOnlyCollection<GamepadInputId> Silenceable => ControllerMap.TriggersKeptBack ? WithTriggers : AllyController.Remappable;
        private static readonly HashSet<GamepadInputId> WithTriggers = new(AllyController.Remappable) { GamepadInputId.LT, GamepadInputId.RT };

        // ------------------------------------------------------------------ log
        // What each step of a button key or secondary function did, so a report of "nothing happens" shows which step
        // stopped: what the paddles were written as, which context and bindings are live, the press as each source saw
        // it, and what SendInput took. Repeated states are logged once; presses only up to PressLogBudget per run.

        private static string? _paddleLog, _contextLog;
        private const int PressLogBudget = 400;
        private int _pressLogs;
        private uint _lastPressed;
        private string _lastBacks = "";

        private static void LogOnce(ref string? last, string line)
        {
            if (line == last) return;
            last = line;
            DebugLogger.Log(line);
        }

        private static string PaddleText(AllyController.Output o) =>
            o.Pad != GamepadInputId.Nothing ? o.Pad.ToString()
            : o.Key == 0x7C ? "F13 stand-in" : o.Key == 0x7D ? "F14 stand-in"
            : o.Key != 0 ? $"key 0x{o.Key:X2}" : "nothing";

        /// <summary>Everything this class types and what for: equal means a held key is still wanted by the same button.</summary>
        private string BoundKeys => SecondaryLayer.Signature(_bindings, _sentinels, _chords);

        private static string KeysText(IReadOnlyList<ushort> keys) => string.Join("+", keys.Select(k => $"0x{k:X2}"));

        /// <summary>A change in the paddles held or in the mapped buttons pressed (others don't matter here).</summary>
        private void LogPress(bool layerHeld, uint xinput, uint raw)
        {
            uint mapped = 0;
            foreach (var mask in _bindings.Keys) mapped |= mask;
            foreach (var chord in _chords) mapped |= chord.Mask;
            uint pressed = (xinput | raw) & mapped;
            var backs = _backsDown.Count == 0 ? "none" : string.Join(",", _backsDown);
            if (pressed == _lastPressed && backs == _lastBacks) return;
            _lastPressed = pressed; _lastBacks = backs;
            if (_pressLogs >= PressLogBudget) return;
            if (++_pressLogs == PressLogBudget) DebugLogger.Log("[Keys] press log limit reached for this run");
            DebugLogger.Log($"[Keys] mapped buttons 0x{pressed:X5} (XInput saw 0x{xinput & mapped:X5}, raw reports 0x{raw & mapped:X5}), "
                + $"paddles held: {backs}, layer {(layerHeld ? "held" : "off")}");
        }

        private readonly DispatcherQueue _dispatcher;
        private readonly DispatcherQueueTimer _timer, _maintenance;
        private readonly Func<bool> _menuOpen;
        /// <summary>Keys Scarlett holds down, in the order they were pressed (released in reverse).</summary>
        private readonly List<ushort> _held = new();
        private readonly List<ushort> _desired = new();
        /// <summary>XInput button mask → the keys it presses (modifiers first).</summary>
        private readonly Dictionary<uint, IReadOnlyList<ushort>> _bindings = new();
        /// <summary>A back button whose chip types a stand-in key → the keys Scarlett presses while it's down.</summary>
        private readonly Dictionary<GamepadInputId, IReadOnlyList<ushort>> _sentinels = new();
        /// <summary>Secondary functions: hold a Secondary-function paddle, press another button (see <see cref="SecondaryLayer"/>).</summary>
        private readonly List<SecondaryLayer.Chord> _chords = new();
        private readonly HashSet<GamepadInputId> _backsDown = new();
        /// <summary>XInput masks whose secondary Windows action already ran during this press.</summary>
        private uint _actionsFired;
        /// <summary>The mouse wheel as a secondary function.</summary>
        private readonly SecondaryWheel _wheel = new();
        /// <summary>The triggers pressed at the last poll, for <see cref="SecondaryWheel.TriggerPressed"/>.</summary>
        private uint _triggersDown;
        private int _pid;
        /// <summary>Desktop controls were on when the bindings were last made.</summary>
        private bool _boundDesktop;
        private bool _ready, _exited;

        /// <summary>
        /// A secondary function's Windows action (a HoldShortcuts action id) should run now. Raised on the UI thread;
        /// MainWindow runs it the way a hold shortcut runs.
        /// </summary>
        internal static event Action<string>? ActionRequested;

        public GameControllerMapping(DispatcherQueue dispatcher, Func<bool> menuOpen)
        {
            _menuOpen = menuOpen;
            _dispatcher = dispatcher;
            _instance = this;
            _timer = dispatcher.CreateTimer();
            _timer.Interval = TimeSpan.FromMilliseconds(16);
            _timer.Tick += (_, _) => PollMappings();
            _maintenance = dispatcher.CreateTimer();
            _maintenance.Interval = TimeSpan.FromSeconds(2);
            _maintenance.Tick += (_, _) => Maintain();
            var data = SettingsStore.Data;
            if (!data.BackButtonsSeeded)
            {
                data.DefaultPadRemap.TryAdd(GamepadInputId.BackLeft, GamepadInputId.DPadLeft);
                data.DefaultPadRemap.TryAdd(GamepadInputId.BackRight, GamepadInputId.DPadRight);
                data.BackButtonsSeeded = true;
                SettingsStore.Save();
            }
            SettingsStore.Changed += Reload;
            ForegroundMonitor.Changed += RefreshContext;
            GameControlsService.Checked += OnGameChecked;
            // A run before this one ended with the triggers kept from a game: put back first of all, also in a safe start.
            if (HardwareRemappingAvailable && Devices.AllyTriggerReturn.LeftBehind)
            {
                AllyController.TriggersFoundAway();
                _ = System.Threading.Tasks.Task.Run(ReturnTriggers);
            }
            Reload();
            _lastTick = DateTime.UtcNow;
            _maintenance.Start();
        }

        /// <summary>A game was looked at for anti-cheat: whether the wheel may turn in the one in front is known now.</summary>
        private void OnGameChecked(string key) => _dispatcher.TryEnqueue(() =>
        {
            if (_instance == this && _wheelWaits && _chipGame?.Key == key) RefreshContext(force: true, resend: false);
        });
        /// <summary>The game in front has the wheel as a secondary, and isn't known to allow it yet.</summary>
        private bool _wheelWaits;

        internal static void MenuContextChanged()
        {
            _instance?.RefreshContext();
            GyroAimService.MenuContextChanged();
            DesktopControlsService.MenuContextChanged();
        }

        private void Reload()
        {
            if (_dispatcher.HasThreadAccess) SettingsSaved();
            else _dispatcher.TryEnqueue(() => { if (_instance == this) SettingsSaved(); });
        }

        /// <summary>
        /// The settings were saved: the maps and keys are read again, and the chip gets only what differs from what it was
        /// last sent. Most saves have nothing to do with the controller, and they used to send it everything again.
        /// </summary>
        private void SettingsSaved() => RefreshContext(force: true, resend: false);

        private void Maintain()
        {
            var now = DateTime.UtcNow;
            // A gap in the upkeep is a wake: the chip may have come up again in its own mode (AllyChipWrites).
            if (HardwareRemappingAvailable && now - _lastTick > Devices.AllyChipWrites.Slept)
            {
                AllyController.ForgetMode();
                _silenceWaits = true;
                EndSilence();
            }
            // The rewrite every two minutes waits while a mapped key or a paddle is held: writing the chip ends a paddle's hold.
            if (TriggerRangesAvailable && Devices.AllyChipWrites.RewriteDue(now, _lastTick, _chipAt, () => _held.Count > 0 || BackButtons.Any(BackDown)))
                RefreshContext(force: true);
            else if (_chipGame == null && _pid > 4 && _pid != Environment.ProcessId)
                RefreshContext(); // the foreground game may have appeared in the library since the last lookup
            _lastTick = now;
            // Whatever kept the triggers from coming back (the chip wasn't there, or refused): asked until they are.
            if (AllyController.TriggersAway && !_silenceWanted) _ = System.Threading.Tasks.Task.Run(ReturnTriggers);
        }

        private int ContextPid => _menuOpen() ? Environment.ProcessId : GameSession.ForegroundProcessId;
        private void RefreshContext() => RefreshContext(force: false);

        /// <param name="force">Also when the place in front is the same as before.</param>
        /// <param name="resend">With force: the chip gets everything again, not only what changed (it may have lost it).</param>
        private void RefreshContext(bool force, bool resend = true)
        {
            int pid = ContextPid;
            // Desktop controls on (outside games, or in a game they were turned on for): the controller is mouse and
            // keyboard there, so the chip and the keys are as outside games, not the game's own map.
            var game = _desktop ? null : PowerService.GameForForegroundProcess(pid);
            if (!force && pid == _pid && game?.Key == _chipGame?.Key) return;
            // Outside games the bindings don't depend on which window is in front: moving between the desktop, Scarlett
            // and other apps keeps the back buttons' keys held rather than cutting a combination short.
            if (!force && game == null && _chipGame == null && !_chipInGame && _pid != 0) { _pid = pid; return; }

            // The same place as before: with the same keys too, whatever is held stays held (a setting was saved, or the chip
            // is only written again). Letting go would stop a sprint until every mapped button was pressed again.
            bool samePlace = pid == _pid && game?.Key == _chipGame?.Key && (game != null) == _chipInGame && _desktop == _boundDesktop;
            var before = samePlace ? BoundKeys : null;
            _pid = pid;
            _boundDesktop = _desktop;
            if (pid != Environment.ProcessId) { _rawTriggers = 0; _feelPreview = 0; }
            ApplyChip(game, game != null, force, resend);
            _bindings.Clear();
            _sentinels.Clear();
            _chords.Clear();
            // With desktop controls on, the paddles are DesktopControlsService's (see SetDesktop): the default map's key
            // for them isn't typed as well.
            bool desktop = _desktop && game == null && HardwareRemappingAvailable && !PowerService.ThirdPartyHasButtons;
            // Armoury Crate has the buttons: none of Scarlett's maps apply, so nothing is typed for them either.
            bool maker = _makerSeen = PowerService.MakerHasButtons;
            // Outside games the chip keeps the default map's back buttons (see ApplyChip), so their stand-in keys follow it.
            foreach (var (button, _, _) in Buttons)
            {
                if (maker) break;
                // A Secondary-function paddle only switches the layer: its own button and key wait until the role is removed.
                if (IsSecondaryPaddle(button)) continue;
                if (desktop && AllyController.IsBackButton(button)) continue;
                int key = KeyOf(game, button);
                if (key <= 0) continue;
                var output = OutputOf(game, button);
                if (output == GamepadInputId.Nothing)
                {
                    // A back button that sends no controller button has the chip type its key, or a stand-in key that
                    // Scarlett turns into the combination (in games and everywhere else).
                    if (UsesSentinel(game, button)) _sentinels[button] = KeyCombo.Keys(key);
                    continue;
                }
                // Keys alongside controller buttons are typed only while a game is in front.
                if (game == null) continue;
                uint mask = Buttons.FirstOrDefault(b => b.Id == output).Mask;
                if (mask != 0) _bindings[mask] = KeyCombo.Keys(key);
            }
            // Secondary functions follow the map in front, as the primaries do: a game's own over the Global map's while
            // it is in front, the Global map's everywhere else. They do nothing while no paddle has the role. The button
            // is seen on the controller as what the chip sends for it: the game's map while a game is in front, the
            // button itself everywhere else.
            _wheelWaits = false;
            if (SecondaryLayerActive)
            {
                var secondaries = SecondariesOf(game);
                _chords.AddRange(SecondaryLayer.Build(secondaries,
                    other => Buttons.FirstOrDefault(b => b.Id == (game != null ? OutputOf(game, other) : other)).Mask,
                    wheel: secondaries.Values.Any(f => MouseLayouts.IsWheel(f.Mouse)) && WheelAllowed(game, pid)));
            }
            if (before == null || before != BoundKeys) Release();
            // The buttons to keep back while the paddle is held (only where Scarlett writes the chip), and the hook that
            // takes their stand-in keys, set while there are any.
            _silencePlan = HardwareRemappingAvailable && !PowerService.AppHasMapping && SettingsStore.Data.SecondaryHidesOwnPress
                ? SecondarySilence.Plan(_chords, Silenceable) : new Dictionary<GamepadInputId, ushort>();
            SecondaryKeyHook.Arm(_silencePlan.Count > 0);
            // Who brings the triggers back should Scarlett end is there before the first hold, which wouldn't wait for it.
            if (_silencePlan.Keys.Any(SecondarySilence.IsTrigger)) _ = System.Threading.Tasks.Task.Run(Devices.AllyTriggerReturn.Prepare);
            // XInput gave Scarlett nothing on the Ally, with a game in front and with Scarlett itself in front: the
            // controller's raw reports reach Scarlett either way (BackgroundGamepad, as gyro aim and desktop controls).
            BackgroundGamepad.SetMappingActive(_bindings.Count > 0 || _chords.Count > 0);
            LogOnce(ref _contextLog, $"[Keys] {(game != null ? "game " + game.Name : pid == Environment.ProcessId ? "Scarlett" : "outside games")}: "
                + $"{_bindings.Count} button keys, {_sentinels.Count} paddle keys, {_chords.Count} secondary functions"
                + (SecondaryLayerActive ? "" : " (no paddle or back button set to Secondary function)")
                + string.Concat(_chords.Select(c => $"; {c.Button} → {(c.Wheel != 0 ? WheelText(c.Wheel) : c.Action ?? KeysText(c.Keys))}")));
            if (_bindings.Count == 0 && _sentinels.Count == 0 && _chords.Count == 0) _timer.Stop();
            else if (!_timer.IsRunning) _timer.Start();
        }

        private static string WheelText(int way) => way > 0 ? "wheel up" : "wheel down";

        /// <summary>
        /// Whether the wheel may turn in what is in front (SecondaryWheel.Allowed). A game is looked at for anti-cheat as it
        /// first comes in front, off this thread; <see cref="OnGameChecked"/> reads the map again when that is done.
        /// </summary>
        private bool WheelAllowed(Game? game, int pid)
        {
            bool on = ControllerMap.WheelAvailable;
            var known = on && game != null ? GameControlsService.KnownRunning(game, pid)?.Allowed : null;
            _wheelWaits = on && game != null && known == null;
            return SecondaryWheel.Allowed(on, game != null, known);
        }

        /// <summary>
        /// The chip can type only one key, and only the ones in its table: a back button sending a combination (or a key
        /// the chip can't type) has it type F13 (left) or F14 (right) instead, which Scarlett watches for. A paddle set to
        /// Secondary function always does.
        /// </summary>
        private static bool UsesSentinel(Game? map, GamepadInputId id)
        {
            if (IsSecondaryPaddle(id)) return true;
            if (!HardwareRemappingAvailable || !AllyController.IsBackButton(id) || OutputOf(map, id) != GamepadInputId.Nothing) return false;
            int key = KeyOf(map, id);
            return key > 0 && (KeyCombo.IsCombo(key) || !AllyController.CanType(key));
        }

        private static readonly GamepadInputId[] BackButtons = { GamepadInputId.BackLeft, GamepadInputId.BackRight };

        internal static int SentinelOf(GamepadInputId id) => id == GamepadInputId.BackLeft ? 0x7C : 0x7D;

        /// <summary>
        /// Whether a back button is held: the only sign of it is the stand-in key the chip types (the back buttons report
        /// nothing Scarlett can read otherwise), so this works only while it uses one (<see cref="UsesSentinel"/>).
        /// </summary>
        internal static bool BackDown(GamepadInputId id) => (GetAsyncKeyState(SentinelOf(id)) & 0x8000) != 0;

        /// <summary>
        /// Whether a back paddle is set to Secondary function (global), on hardware where Scarlett writes the chip. It
        /// then sends nothing by itself, only its stand-in key, and its own primary waits until the role is removed.
        /// </summary>
        internal static bool IsSecondaryPaddle(GamepadInputId id) =>
            HardwareRemappingAvailable && SecondaryLayer.IsPaddle(id) && SettingsStore.Data.SecondaryPaddles.Contains(id);

        /// <summary>
        /// Whether the secondary layer is on: this hardware has it and at least one paddle is set to Secondary function,
        /// or, on a device whose own back buttons hold the layer (<see cref="DeviceLayerAvailable"/>), at least one of
        /// those has the role. Off while Armoury Crate has the buttons: the paddles are its own then.
        /// </summary>
        internal static bool SecondaryLayerActive =>
            (HardwareRemappingAvailable && !PowerService.MakerHasButtons && SecondaryLayer.HasPaddle(SettingsStore.Data.SecondaryPaddles)) || DeviceLayerActive;

        /// <summary>
        /// Whether a Secondary-function paddle is held right now, asked at the moment a device button's press arrives
        /// (the press is handled in software, so nothing polls for it). The chip types the paddle's stand-in key
        /// everywhere, in and outside games. Where the device's back buttons hold the layer, whether one with the role
        /// is down (AllyButtons reads them).
        /// </summary>
        internal static bool SecondaryLayerHeld =>
            HardwareRemappingAvailable ? SecondaryLayerActive && BackButtons.Any(back => IsSecondaryPaddle(back) && BackDown(back))
            : DeviceLayerActive && AllyButtons.DeviceLayerHeld;

        /// <summary>
        /// The secondary layer is held by the device's own back buttons rather than the chip's paddles: a Legion Go or
        /// Go 2 (DeviceButtons.HasLayerButtons), where Scarlett handles device buttons. Never where the chip has paddles.
        /// The buttons with a secondary function then run it in software beside their own press, which still reaches the
        /// game: nothing sits between the controller and the game.
        /// </summary>
        internal static bool DeviceLayerAvailable =>
            !HardwareRemappingAvailable && ControllerMap.DeviceFamily is { } family && DeviceButtons.HasLayerButtons(family);

        /// <summary>The device's back buttons hold the layer and at least one has the Secondary function role.</summary>
        internal static bool DeviceLayerActive =>
            DeviceLayerAvailable && ControllerMap.DeviceFamily is { } family
            && DeviceButtons.LayerButtonsOn(SettingsStore.Data.DeviceButtons, family).Count > 0;

        /// <summary>
        /// How long after a Secondary-function paddle was let go a device button's click still counts as pressed with it.
        /// The chip reports a device button's click when the button comes up (a hold sends no click at all, so it can't
        /// be when it goes down), and two buttons let go together come up in either order.
        /// </summary>
        internal const int LayerReleaseGraceMs = 200;

        /// <summary>
        /// <see cref="SecondaryLayerHeld"/> for a device button's click, asked as the click arrives (on the button
        /// listener's thread, which also hears the paddles' stand-in keys): a paddle is held, or was let go within
        /// <see cref="LayerReleaseGraceMs"/>.
        /// </summary>
        internal static bool SecondaryLayerHeldForClick =>
            SecondaryLayerActive && BackButtons.Any(back => IsSecondaryPaddle(back)
                && (BackDown(back) || AllyButtons.StandInReleasedWithin((ushort)SentinelOf(back), LayerReleaseGraceMs, Environment.TickCount64)));

        /// <summary>
        /// Whether a back paddle's stand-in key (F13 / F14) is down, whatever the paddle is set to. To Windows that is a
        /// key held on a hardware keyboard: the touch keyboard closes when it is let go (see OnScreenKeyboard).
        /// </summary>
        internal static bool StandInKeyDown => HardwareRemappingAvailable && BackButtons.Any(BackDown);

        /// <summary>The key the chip types for a back button: its own key, or the stand-in for one Scarlett sends.</summary>
        private static int ChipKey(Game? map, GamepadInputId id) => UsesSentinel(map, id) ? SentinelOf(id) : KeyOf(map, id);

        private const uint LeftTrigger = 1 << 16, RightTrigger = 1 << 17;

        private void PollMappings()
        {
            if (_pid != ContextPid) { RefreshContext(); return; }

            _backsDown.Clear();
            if (_sentinels.Count > 0 || _chords.Count > 0)
                foreach (var back in BackButtons)
                    if (BackDown(back)) _backsDown.Add(back);
            // Either Secondary-function paddle (or both) holds the one shared layer; on a device whose back buttons hold
            // it, any of those with the role (read by AllyButtons as the controller reports them).
            bool layerHeld = _chords.Count > 0 && (HardwareRemappingAvailable ? _backsDown.Any(IsSecondaryPaddle) : AllyButtons.DeviceLayerHeld);
            if (HardwareRemappingAvailable) UpdateSilence(layerHeld);
            uint xinput = 0, raw = 0;
            // XInput where Windows delivers it (on the Ally it gave nothing, even with Scarlett in front), OR-ed with the
            // controller's raw reports, which arrive whatever is in front. A trigger counts past half travel.
            if (_bindings.Count > 0 || layerHeld)
            {
                for (uint slot = 0; slot < 4; slot++)
                    if (XInputGetState(slot, out var state) == 0)
                    {
                        xinput |= state.Buttons;
                        if (Pressed(state.LeftTrigger / 255.0, LeftTrigger)) xinput |= LeftTrigger;
                        if (Pressed(state.RightTrigger / 255.0, RightTrigger)) xinput |= RightTrigger;
                    }
                var reading = BackgroundGamepad.Current;
                raw = GyroAimService.XInputButtons(reading.Buttons);
                if (Pressed(reading.LeftTrigger, LeftTrigger)) raw |= LeftTrigger;
                if (Pressed(reading.RightTrigger, RightTrigger)) raw |= RightTrigger;
            }
            uint pressed = xinput | raw;
            // Without the wheel a trigger is let go at half its travel, where it is pressed.
            _triggersDown = ControllerMap.WheelAvailable ? pressed & (LeftTrigger | RightTrigger) : 0;
            bool Pressed(double pull, uint trigger) => SecondaryWheel.TriggerPressed(pull, (_triggersDown & trigger) != 0);
            // Buttons kept back from the game type stand-in keys instead, which the hook takes and reports.
            if (_silenceWanted) pressed |= SecondarySilence.PressedMask(_chords, _silencePlan, SecondaryKeyHook.IsDown);
            LogPress(layerHeld, xinput, raw);

            _desired.Clear();
            _desired.AddRange(SecondaryLayer.Wanted(_bindings, _sentinels, _chords, layerHeld, _backsDown, pressed));
            double now = Environment.TickCount64 / 1000.0;
            int notch = _wheel.Turn(_chords, layerHeld, pressed, now);
            var actions = SecondaryLayer.ActionsToRun(_chords, layerHeld, pressed, ref _actionsFired);
            if (!_ready)
            {
                // A button held while leaving the editor must be released before it can type into the game.
                _ready = _desired.Count == 0 && (pressed & _actionsFired) == 0 && !_wheel.Held;
                return;
            }
            // A key two held bindings share stays down until neither wants it.
            for (int i = _held.Count - 1; i >= 0; i--)
                if (!_desired.Contains(_held[i]))
                {
                    LogSent(_held[i], down: false, GameSession.SetMappedKey(_held[i], down: false));
                    _held.RemoveAt(i);
                }
            foreach (ushort key in _desired)
                if (!_held.Contains(key))
                {
                    LogSent(key, down: true, GameSession.SetMappedKey(key, down: true));
                    _held.Add(key);
                }
            // Scarlett's own screens have no use for the wheel: it would scroll whatever the hidden pointer is over.
            if (notch != 0 && _pid != Environment.ProcessId)
            {
                bool sent = GameSession.Wheel(notch * DesktopPointer.Notch, horizontal: false);
                if (_pressLogs < PressLogBudget)
                {
                    _pressLogs++;
                    DebugLogger.Log($"[Keys] {WheelText(notch)}" + (sent ? "" : " NOT SENT (SendInput took nothing)"));
                }
            }
            if (actions.Count > 0 && _pressLogs < PressLogBudget)
            {
                _pressLogs++;
                DebugLogger.Log($"[Keys] running {string.Join(", ", actions)}");
            }
            foreach (var action in actions) ActionRequested?.Invoke(action);
        }

        private void LogSent(ushort key, bool down, bool sent)
        {
            if (_pressLogs >= PressLogBudget) return;
            _pressLogs++;
            DebugLogger.Log($"[Keys] key 0x{key:X2} {(down ? "down" : "up")}" + (sent ? "" : " NOT SENT (SendInput took nothing)"));
        }

        private void Release()
        {
            for (int i = _held.Count - 1; i >= 0; i--) GameSession.SetMappedKey(_held[i], down: false);
            _held.Clear();
            _wheel.Stop();
            _triggersDown = 0;
            _ready = false;
        }

        /// <summary>
        /// Scarlett is closing: a back paddle whose chip types a stand-in key (Secondary function, a combination, or the
        /// paddles while desktop controls were on) would keep typing F13 / F14 with nothing listening, so it goes back to its controller button from the default
        /// map, or a single key the chip can type itself, or nothing. Other buttons are put back to themselves, as
        /// outside games. Written on this thread (a few milliseconds) so it's done before the process ends.
        /// </summary>
        private void RestoreChipForExit()
        {
            if (SafeStart.Active || !HardwareRemappingAvailable || PowerService.AppHasMapping || !SettingsStore.Data.OnboardingCompleted
                || (!_chipDesktop && !_silenceWanted && !_silenceWritten && !BackButtons.Any(b => UsesSentinel(null, b)))) return;
            var snapshot = AllyController.Remappable.Concat(BackButtons).Distinct().ToDictionary(id => id, id =>
            {
                if (!AllyController.IsBackButton(id)) return new AllyController.Output(id, 0);
                var output = OutputOf(null, id);
                int key = KeyOf(null, id);
                bool chipTypes = output == GamepadInputId.Nothing && key > 0 && !KeyCombo.IsCombo(key) && AllyController.CanType(key);
                return new AllyController.Output(output, chipTypes ? key : 0);
            });
            try { AllyController.Apply(id => snapshot[id]); }
            catch (Exception ex) { DebugLogger.Log("[Ally] restoring the back buttons failed: " + ex.Message); }
        }

        public void Dispose()
        {
            SettingsStore.Changed -= Reload;
            ForegroundMonitor.Changed -= RefreshContext;
            GameControlsService.Checked -= OnGameChecked;
            _maintenance.Stop();
            _timer.Stop();
            BackgroundGamepad.SetMappingActive(false);
            if (_instance == this) _instance = null;
            Release();
            // A keep-back write under way finishes first, so the one below is the chip's last.
            _silenceWanted = false;
            for (int i = 0; i < 50 && Volatile.Read(ref _silenceWriter) != 0; i++) Thread.Sleep(10);
            RestoreChipForExit();
            _exited = true;
            // The triggers whatever the write above did or was held back by. If they won't, the guard goes on trying.
            ReturnTriggers();
            Devices.AllyTriggerReturn.Close(back: !AllyController.TriggersAway);
            SecondaryKeyHook.Arm(false);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct XInputState
        {
            public uint Packet;
            public ushort Buttons;
            public byte LeftTrigger, RightTrigger;
            public short LeftX, LeftY, RightX, RightY;
        }

        [DllImport("xinput1_4.dll")]
        private static extern uint XInputGetState(uint index, out XInputState state);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vk);
    }
}
