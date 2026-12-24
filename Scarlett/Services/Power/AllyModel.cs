using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Scarlett.Services.Power
{
    /// <summary>The watts Armoury Crate's three modes settle at; Turbo is higher plugged in on most models.</summary>
    public readonly record struct AllyModes(int Silent, int Performance, int Turbo, int TurboPlugged);

    /// <summary>
    /// The ROG Ally models Scarlett's power control is made for. Power limits are only ever written on one
    /// of these: other ASUS machines (ROG laptops, desktops) expose the same firmware interface but have very
    /// different safe ranges. Each model has the watts of Armoury Crate's modes, the preset of its power levels
    /// (Devices.AllyPowerLevels): ask <see cref="LevelsOn"/>, as Turbo's differ on battery and plugged in.
    /// </summary>
    /// <param name="Modes">Armoury Crate's modes as published for this model (sources: <see cref="MakerLimits"/>).</param>
    public sealed record AllyModel(string Name, string BoardPrefix, int MaxWatts, AllyModes Modes)
    {
        /// <summary>Matches any X20 revision (RC74XA, RC74XB…), like the other models' codes.</summary>
        internal const string XboxAllyX20Board = "RC74X";
        /// <summary>The X20's code in 0.1.7, still saved as the device profile on some installs.</summary>
        internal const string OldXboxAllyX20Board = "RC74XA";
        /// <summary>The lowest manual limit on every Ally without the Z2 Extreme chip.</summary>
        internal const int StandardMinWatts = 7;
        /// <summary>The lowest manual limit on the Z2 Extreme models (<see cref="IsZ2Extreme"/>).</summary>
        internal const int Z2ExtremeMinWatts = 5;
        /// <summary>Limit for an Ally Scarlett doesn't know yet: the lowest maximum of any Ally (the Xbox Ally's), safe on all of them.</summary>
        internal const int UnrecognizedMaxWatts = 20;

        internal static IReadOnlyList<AllyModel> Models { get; } = new AllyModel[]
        {
            new("ROG Xbox Ally X20", XboxAllyX20Board, 35, new(13, 17, 25, TurboPlugged: 35)),
            new("ROG Xbox Ally X", "RC73X", 35, new(13, 17, 25, TurboPlugged: 35)),
            // 6 / 15 / 20 W, as two reviews give Armoury Crate's modes (Notebookcheck's of this model and Tom's Hardware's);
            // not read by Scarlett's maintainer. Its Silent is below the other Allys' lowest limit. Whether the firmware
            // takes 6 W through this interface is unverified: a refusal falls back to 7 W (AllyPower.WriteLimits).
            new("ROG Xbox Ally", "RC73Y", 20, new(6, 15, 20, TurboPlugged: 20)),
            new("ROG Ally X", "RC72L", 35, new(13, 17, 25, TurboPlugged: 30)),
            // The original Ally, Z1 and Z1 Extreme alike (both RC71L): 10 / 15 / 25 W (30 W in Turbo plugged in), ASUS's
            // own figures. Earlier versions gave it the Ally X's 13 / 17 / 25 W, like every other model.
            new("ROG Ally", "RC71L", 30, new(10, 15, 25, TurboPlugged: 30)),
        };

        /// <summary>ASUS's own modes and the watts each stands for on this model, on battery: what Armoury Crate's plans cap at.</summary>
        internal (string Name, int Watts)[] Presets => new[] { ("Silent", Modes.Silent), ("Performance", Modes.Performance), ("Turbo", Modes.Turbo) };

        /// <summary>The three power levels' watts on a power source, lowest first.</summary>
        internal int[] LevelsOn(PowerSource source) =>
            new[] { Modes.Silent, Modes.Performance, source == PowerSource.Plugged ? Modes.TurboPlugged : Modes.Turbo };

        /// <summary>
        /// The original Ally and the Ally X have no Xbox button (the Xbox Allys do), so nothing on them opens Game Bar
        /// or Task View the way Windows does on that button.
        /// </summary>
        public bool HasXboxButton => BoardPrefix is not ("RC71L" or "RC72L");

        /// <summary>
        /// The Xbox Ally X and the X20 have the Z2 Extreme chip (Models.DeviceProfile names it), which runs at 5 W. There is
        /// no chip detection: the model comes from the board code. Whether ASUS firmware takes 5 W is unverified on a
        /// device; the firmware's answer to each write is logged.
        /// </summary>
        internal bool IsZ2Extreme => BoardPrefix is "RC73X" or XboxAllyX20Board;

        /// <summary>The lowest manual limit on this model.</summary>
        public int MinWatts => IsZ2Extreme ? Z2ExtremeMinWatts : StandardMinWatts;

        /// <summary>The same, down to the lowest power level should that be lower (the Xbox Ally's 6 W): the lowest a player can set here.</summary>
        internal int LowestWatts => Math.Min(MinWatts, Modes.Silent);

        private static readonly Lazy<(AllyModel? Known, AllyModel? Unrecognized)> Detected = new(Detect);

        /// <summary>Development only (see DevPreview): detect an Ally with this board code instead of the PC Scarlett runs on.</summary>
        internal static string? PreviewBoard { get; set; }

        /// <summary>This device, or null when it isn't a known ROG Ally.</summary>
        public static AllyModel? Current => Detected.Value.Known;

        /// <summary>
        /// A newer ROG Ally that isn't in <see cref="Models"/> yet (an ASUS device with an RC7x code), with safe limits;
        /// null otherwise. Power control uses it when the device isn't a known model.
        /// </summary>
        public static AllyModel? Unrecognized => Detected.Value.Unrecognized;

        /// <summary>The limits Armoury Crate uses here, or null where they aren't known.</summary>
        internal BoostTable? MakersLimits(PowerSource source) => MakerLimits.Ally(BoardPrefix, source);

        /// <summary>One limit without boost, as it is written: inside this model's range.</summary>
        /// <param name="floor">Lowest limit written: null for this model's <see cref="MinWatts"/>, lower only for download mode's dark override.</param>
        internal BoostLimits PowerLimits(int watts, int? floor = null) => PowerLimits(BoostLimits.Level(watts), floor);

        /// <summary>
        /// The three limits as they are written, whatever was asked for: the steady one inside this model's range, a boost
        /// never past the most Armoury Crate allows here (<see cref="MakerLimits"/>, on either power source), and none at all
        /// on a model whose limits aren't known.
        /// </summary>
        internal BoostLimits PowerLimits(BoostLimits limits, int? floor = null)
        {
            int steady = Math.Clamp(limits.Steady, Math.Min(floor ?? MinWatts, MinWatts), MaxWatts);
            return limits.Fitted(steady, MakerLimits.Ally(BoardPrefix, PowerSource.Plugged)?.Highest ?? BoostLimits.Level(steady));
        }

        /// <param name="maker">SystemManufacturer.</param>
        /// <param name="boardMaker">BaseBoardManufacturer: checked too, since not every model reports ASUSTeK as the system maker.</param>
        internal static AllyModel? Match(string maker, string boardMaker, string product, string board)
        {
            if (!IsAsus(maker) && !IsAsus(boardMaker)) return null;
            foreach (var model in Models)
                if (product.Contains(model.BoardPrefix, StringComparison.OrdinalIgnoreCase)) return model;
            foreach (var model in Models)
                if (board.Trim().StartsWith(model.BoardPrefix, StringComparison.OrdinalIgnoreCase)) return model;
            return null;
        }

        internal static AllyModel? MatchUnrecognized(string maker, string boardMaker, string product, string board)
        {
            if ((!IsAsus(maker) && !IsAsus(boardMaker)) || Match(maker, boardMaker, product, board) != null) return null;
            string? code = AllyCode(board) ?? AllyCode(product);
            // The Ally X's levels, held to the safe maximum.
            return code == null ? null : new($"ROG Ally ({code})", code, UnrecognizedMaxWatts, new(13, 17, 25, TurboPlugged: 25));
        }

        // Every Ally so far has an RC7x code ("RC71L", "RC74XA"…), in the board name and the product name.
        private static string? AllyCode(string text) =>
            Regex.Match(text, @"\bRC7\d[A-Z0-9]*", RegexOptions.IgnoreCase) is { Success: true } m ? m.Value.ToUpperInvariant() : null;

        // "ASUSTeK COMPUTER INC.", "ASUS"…: the RC7x codes are ASUS-only, so any ASUS maker is enough.
        private static bool IsAsus(string maker) => maker.Contains("ASUS", StringComparison.OrdinalIgnoreCase);

        private static (AllyModel?, AllyModel?) Detect()
        {
            try
            {
                using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
                string maker = bios?.GetValue("SystemManufacturer") as string ?? "";
                string product = bios?.GetValue("SystemProductName") as string ?? ""; // e.g. "ROG Xbox Ally X RC73XA_RC73XA"
                string board = bios?.GetValue("BaseBoardProduct") as string ?? "";
                string boardMaker = bios?.GetValue("BaseBoardManufacturer") as string ?? "";
                if (PreviewBoard is { } preview) (maker, boardMaker, product, board) = ("ASUSTeK COMPUTER INC.", "ASUSTeK COMPUTER INC.", "", preview);
                var model = Match(maker, boardMaker, product, board);
                var unrecognized = MatchUnrecognized(maker, boardMaker, product, board);
                // Not an Ally: worth a line, unless it is a Legion Go, which LegionModel recognizes (and the device log names).
                if (model == null && LegionModel.Match(maker, boardMaker, product, bios?.GetValue("BIOSVersion") as string ?? "") == null)
                    DebugLogger.Log($"[Power] unrecognized hardware: manufacturer '{maker}', board manufacturer '{boardMaker}', product '{product}', board '{board}'"
                        + (unrecognized != null ? $"; treating it as a newer ROG Ally ({unrecognized.BoardPrefix}) with safe limits up to {UnrecognizedMaxWatts} W" : ""));
                return (model, unrecognized);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Power] model check failed: {ex.Message}");
                return (null, null);
            }
        }
    }
}
