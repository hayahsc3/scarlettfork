using Microsoft.UI.Xaml;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;

namespace Scarlett.Surfaces
{
    // Who controls the buttons on an Ally that has Armoury Crate: Scarlett (the default) or Armoury Crate. An entry under
    // the controller picture, with a page of its own. It is apart from performance control: the choice counts whenever
    // Armoury Crate has that. Under Scarlett's performance control Armoury Crate is switched off, so Scarlett has the
    // buttons; under G-Helper or Handheld Companion that app has them. The page then says so and the choice is greyed.
    internal sealed partial class ControllerPages
    {
        /// <summary>Who controls the buttons now, as the entry shows it: "Scarlett", "Armoury Crate", "G-Helper".</summary>
        private static string ButtonOwnerName() => PowerService.ButtonsOwner.App ?? "Scarlett";

        /// <summary>
        /// Why a trigger, dead zone or vibration row can't be changed: Armoury Crate has the buttons, and these with them.
        /// Null when it can. Short: these rows have a slider beside it, and the controller page before them says the rest.
        /// </summary>
        private static string? SetByMaker() => ControllerMap.LeftToMaker ? L10n.Get("SetInArmouryCrate") : null;

        private void OpenButtonOwner()
        {
            string title = L10n.Get("ButtonControl");
            var panel = NewMappingPage(title);
            var shape = new List<string>();
            void Build()
            {
                var rows = ButtonOwnerRows();
                // Opens on the choice that applies.
                SetRowsKeepingFocus(panel, shape, rows, null, first: rows.FindIndex(row => row.Label == (ControllerMap.LeftToMaker ? "Armoury Crate" : "Scarlett")));
            }
            Build();
            RebuildOnChange(panel, Build);
            AddMenuPreview(panel, () => panel.List.Current?.Preview?.Invoke());
            PushMappingPage(panel, title, L10n.Get("WhoControlsTheButtons"));
        }

        private static List<PadRow> ButtonOwnerRows()
        {
            Func<UIElement> preview = () => ControllerMapArt.Picture(new[] { GamepadInputId.BackLeft, GamepadInputId.BackRight });
            string? app = PowerService.ButtonsOwner.App;
            // Another app than Armoury Crate has them: named in a row of its own, which there is nothing to choose in.
            bool other = PowerService.ThirdPartyHasButtons;
            string? HeldByOther() => PowerService.ThirdPartyHasButtons ? L10n.Format("ButtonsHeldByApp0", ButtonOwnerName()) : null;
            var rows = new List<PadRow>
            {
                PadRow.Section(L10n.Get("WhoControlsTheButtons")),
                new()
                {
                    Label = "Scarlett",
                    Detail = L10n.Get("ScarlettControlsButtonsDescription"),
                    Value = () => PowerService.ButtonsOwner.App == null ? "✓" : "",
                    Blocked = HeldByOther,
                    Preview = preview,
                    Invoke = () => PowerService.SetArmouryCrateHasButtons(false),
                },
                new()
                {
                    Label = "Armoury Crate",
                    Detail = L10n.Get("ArmouryCrateControlsButtonsDescription"),
                    Value = () => ControllerMap.LeftToMaker ? "✓" : "",
                    // Switched off although it is the one in control (a switch that didn't finish, or Handheld Companion
                    // was closed): it has performance control by name, so the usual reason would send people in circles.
                    Blocked = () => HeldByOther() ?? (PowerService.ButtonsOwner.CanChoose ? null
                        : L10n.Get(!PowerService.ScarlettControl && PowerService.ControlOwner is { Maker: true, Off: true } ? "ButtonsArmouryCrateOff" : "ButtonsNeedArmouryCrateInControl")),
                    // What to do when the buttons aren't back: stays here for as long as it applies.
                    Note = () => ControllerMap.LeftToMaker ? L10n.Get("ArmouryCrateButtonsNotBack") : null,
                    Preview = preview,
                    Invoke = () => PowerService.SetArmouryCrateHasButtons(true),
                },
            };
            if (other && app != null) rows.Add(new PadRow { Label = app, Value = () => "✓", ChangesNothing = true, Preview = preview, Invoke = () => { } });
            return rows;
        }
    }
}
