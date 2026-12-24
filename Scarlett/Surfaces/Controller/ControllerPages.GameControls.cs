using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.MouseControls;
using Scarlett.Surfaces.Themes;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Controls, per game: who has the controller there (the game or Scarlett's Mouse controls),
    /// and the pages of its Mouse controls. The buttons are the Desktop map's pages on this game's map
    /// (<see cref="ControllerMap.EditingMouseGame"/>). Opened from the game's options (≡), from below its map's picture in
    /// Settings and in Scarlett's menu, and from Settings → Desktop controls.
    /// </summary>
    internal sealed partial class ControllerPages
    {
        /// <summary>"Game's own", "Mouse controls  ·  City builder": the choice as it works now.</summary>
        internal static string GameControlsSummary(Game game) => GameControlsService.InUse(game) switch
        {
            GameControls.Mouse => L10n.Get("MouseControls") + "  ·  " + DesktopMapNames.Layout(MouseLayouts.Get(GameControlsService.Saved(game.Key)?.Layout).Id),
            _ => L10n.Get("GameControlsOwn"),
        };

        /// <summary>The Controls row: in the game's options (≡) and below its map's picture.</summary>
        /// <param name="plain">In a list that draws no notes (≡ Options): what keeps Mouse controls off takes the description's place.</param>
        internal static PadRow GameControlsRow(Game game, Action<Game> open, bool plain = false) => new()
        {
            Label = L10n.Get("GameControls"), OpensPage = true,
            Detail = (plain ? MouseControlsHeld(game) : null) ?? L10n.Get("GameControlsDetail"),
            Glyph = "\uE962",
            Note = () => MouseControlsHeld(game),
            Value = () => GameControlsSummary(game),
            Invoke = () => open(game),
        };

        /// <summary>Why Mouse controls do nothing now although a game has them: another app has the controller ("Off while Handheld Companion has the controller."); null when they work.</summary>
        private static string? MouseControlsHeld() =>
            GyroAimService.ChosenGameHolder is { } holder ? L10n.Format("GyroOffWhile0HasController", holder) : null;

        /// <summary>The same for a game's row: only when Mouse controls are what it has.</summary>
        private static string? MouseControlsHeld(Game game) => GameControlsService.InUse(game) == GameControls.Mouse ? MouseControlsHeld() : null;

        internal void OpenGameControls(Game game)
        {
            string title = L10n.Get("GameControls");
            var under = _host.TopPanel as PadPanel;
            var panel = NewMappingPage(title, game.Name);
            // The row it was opened from says the choice.
            panel.Closed += () => under?.List.RefreshValues();
            var shape = new List<string>();
            void Build() => SetRowsKeepingFocus(panel, shape, GameControlsRows(game), null);
            Build();
            RebuildOnChange(panel, Build);
            // Shown again after its pages in Settings: the picture page underneath is the game's own map again.
            panel.Loaded += (_, _) => { if (ControllerMap.EditingMouseGame != null) ControllerMap.EditingMouseGame = null; };
            // Whether the game has anti-cheat, and what Steam says about controllers: known a moment after the page opens.
            void Checked(string key)
            {
                if (key == game.Key) panel.DispatcherQueue.TryEnqueue(Build);
            }
            panel.Loaded += (_, _) =>
            {
                GameControlsService.Checked -= Checked;
                GameControlsService.Checked += Checked;
                _ = GameControlsService.Check(game);
            };
            panel.Unloaded += (_, _) => GameControlsService.Checked -= Checked;
            AddRowText(panel);
            PushMappingPage(panel, title, game.Name);
        }

        /// <summary>
        /// On a panel of its own (from the game's options or in Scarlett's menu) what the focused row says stands beside the
        /// list, as Settings' preview pane says it.
        /// </summary>
        private void AddRowText(PadPanel panel, double list = 1.15)
        {
            static TextBlock Text(string text, double size, double opacity) => new()
            {
                Text = text, FontSize = size, Opacity = opacity, TextWrapping = TextWrapping.WrapWholeWords,
            };
            AddMenuPreview(panel, () =>
            {
                if (panel.List.Current is not { } row) return null;
                var says = new StackPanel { Spacing = 10, Margin = new Thickness(16, 8, 0, 0) };
                says.Children.Add(Text(row.Label, TypeRamp.Title, 1));
                if ((row.PreviewDetail ?? row.Detail) is { Length: > 0 } detail) says.Children.Add(Text(detail, TypeRamp.Subtitle, 0.7));
                if (row.Note?.Invoke() is { } note) says.Children.Add(Text(note, TypeRamp.Body, 0.7));
                return says;
            }, list);
        }

        private List<PadRow> GameControlsRows(Game game)
        {
            GameControlsService.GameCheck? Known() => GameControlsService.Known(game.Key);
            string? AntiCheat() => Known()?.Allowed == MouseControlsAllowed.AntiCheat ? L10n.Get("MouseControlsAntiCheat") : null;
            static string? Notes(params string?[] notes) => string.Join("\n", notes.Where(note => note != null)) is { Length: > 0 } text ? text : null;
            string Tick(GameControls choice) => GameControlsService.InUse(game) == choice ? "✓" : "";

            var rows = new List<PadRow>
            {
                new()
                {
                    Label = L10n.Get("GameControlsOwn"),
                    Detail = L10n.Get("GameControlsOwnDetail"),
                    Value = () => Tick(GameControls.Own),
                    Invoke = () => GameControlsService.Choose(game, GameControls.Own),
                },
                new()
                {
                    Label = L10n.Get("MouseControls"),
                    Detail = L10n.Get("MouseControlsDetail"),
                    Value = () => Tick(GameControls.Mouse),
                    Blocked = AntiCheat,
                    Note = () => MouseControlsHeld() is { } held ? held
                        : Known() is not { } check ? null
                        : GameControlsRules.MayActTwice(check.Support) ? L10n.Get("MouseControlsActTwice")
                        : Notes(check.Allowed == MouseControlsAllowed.Unchecked ? L10n.Get("MouseControlsUnchecked") : null,
                            // Steam can turn the controller into keys itself where a game doesn't take one.
                            GameControlsService.StartedBySteam(game) ? L10n.Get("MouseControlsSteamInput") : null),
                    Invoke = () => { if (GameControlsService.InUse(game) != GameControls.Mouse) GameControlsService.Choose(game, GameControls.Mouse); },
                },
            };
            if (GameControlsService.InUse(game) != GameControls.Mouse) return rows;

            GameMouseControls Saved() => GameControlsService.Saved(game.Key) ?? new GameMouseControls();
            int Changes() => MouseLayouts.ChangeCount(Saved(), ControllerMap.Desktop);
            rows.Add(PadRow.Section(L10n.Get("MouseLayout")));
            foreach (var layout in MouseLayouts.All)
            {
                string id = layout.Id, name = DesktopMapNames.Layout(id);
                bool Current() => MouseLayouts.Get(Saved().Layout).Id == id;
                rows.Add(new PadRow
                {
                    Label = name,
                    Detail = L10n.Get(id switch
                    {
                        MouseLayouts.CityBuilder => "MouseLayoutCityBuilderDetail",
                        MouseLayouts.TopDown => "MouseLayoutTopDownDetail",
                        _ => "MouseLayoutSameAsDesktopDetail",
                    }),
                    Value = () => Current() ? "✓" : "",
                    Invoke = () =>
                    {
                        if (Current()) return;
                        void Use() => GameControlsService.Change(game.Key, controls => MouseLayouts.WithLayout(controls, id));
                        // What was changed belongs to the layout it was changed in, and goes with it.
                        if (Changes() == 0) Use();
                        else ConfirmMapping(L10n.Format("MouseLayoutChangeTo0", name), L10n.Get("MouseLayoutUse"), Use);
                    },
                });
            }
            rows.Add(PadRow.Section(L10n.Get("MouseLayoutChanges")));
            rows.Add(new PadRow
            {
                Label = L10n.Get("MouseButtons"), OpensPage = true,
                Detail = L10n.Get("MouseButtonsDetail"),
                Value = () => L10n.Format("0Changed", Changes()),
                Invoke = () => OpenMousePicture(game),
            });
            rows.Add(new PadRow
            {
                Label = L10n.Get("PointerAndSticks"), OpensPage = true,
                Value = () => MouseSpeedSummary(game),
                Invoke = () => OpenMousePointer(game, fromPicture: false),
            });
            return rows;
        }

        /// <summary>The controller picture on a game's Mouse controls.</summary>
        private void OpenMousePicture(Game game)
        {
            ControllerMap.EditingMouseGame = game;
            var panel = NewPicturePage(inSettings: false, mouseGame: true);
            panel.Closed += StopEditingMouseGame;
            PushMappingPage(panel, L10n.Get("MouseControls"), null, wide: true);
        }

        /// <summary>A panel of its own closed (in Settings the Controls page says so as it is shown again).</summary>
        private static void StopEditingMouseGame()
        {
            if (ControllerMap.EditingMouseGame != null) ControllerMap.EditingMouseGame = null;
        }

        private static string MouseSpeedSummary(Game game)
        {
            var controls = GameControlsService.Saved(game.Key);
            return L10n.Format("DesktopSpeedSummary", DesktopMap.Speed(controls?.PointerSpeed ?? ControllerMap.Desktop.PointerSpeed),
                DesktopMap.Speed(controls?.ScrollSpeed ?? ControllerMap.Desktop.ScrollSpeed));
        }

        /// <summary>A game's sticks, speeds, aim, View and Menu, and the way back to the layout.</summary>
        /// <param name="fromPicture">Opened below the picture, which goes on editing the game's map afterwards.</param>
        private void OpenMousePointer(Game game, bool fromPicture)
        {
            ControllerMap.EditingMouseGame = game;
            string title = L10n.Get("PointerAndSticks");
            var panel = NewMappingPage(title, L10n.Format("MouseControlsIn0", game.Name));
            var shape = new List<string>();
            void Build() => SetRowsKeepingFocus(panel, shape, MousePointerRows(game), L10n.Get("DesktopLeftStick"));
            Build();
            RebuildOnChange(panel, Build);
            if (!fromPicture) panel.Closed += StopEditingMouseGame;
            AddRowText(panel, list: 2.2);
            PushMappingPage(panel, title, L10n.Format("MouseControlsIn0", game.Name));
        }

        private List<PadRow> MousePointerRows(Game game)
        {
            GameMouseControls Saved() => GameControlsService.Saved(game.Key) ?? new GameMouseControls();
            // Every change is made to a copy: the settings in use are read on another thread.
            void Change(Action<GameMouseControls> change) => GameControlsService.Change(game.Key, current =>
            {
                var copy = current.Copy();
                change(copy);
                return copy;
            });
            var stickNames = MouseLayouts.StickModes.Select(DesktopMapNames.StickMode).ToList();
            PadRow Stick(bool left) => new()
            {
                Label = L10n.Get(left ? "DesktopLeftStick" : "DesktopRightStick"),
                Options = stickNames,
                Selected = () => Array.IndexOf(MouseLayouts.StickModes, MouseLayouts.Stick(Saved(), ControllerMap.Desktop, left)),
                Choose = index => Change(s =>
                {
                    // The layout's own mode is no change.
                    string? mode = MouseLayouts.StickModes[index];
                    if (mode == MouseLayouts.LayoutStick(MouseLayouts.Get(s.Layout), ControllerMap.Desktop, left)) mode = null;
                    if (left) s.LeftStick = mode; else s.RightStick = mode;
                }),
            };
            PadRow Speed(string label, Func<int> get, Action<GameMouseControls, int> set) => new()
            {
                Label = L10n.Get(label), Stepper = true,
                Value = () => L10n.Format("GyroPercent0", DesktopMap.Speed(get())),
                Fraction = () => Array.IndexOf(DesktopMap.SpeedSteps, DesktopMap.Speed(get())) / (double)(DesktopMap.SpeedSteps.Length - 1),
                Adjust = step => Change(s => set(s, DesktopMap.StepSpeed(get(), step))),
            };

            var rows = new List<PadRow>
            {
                Stick(left: true),
                Stick(left: false),
                Speed("DesktopPointerSpeed", () => Saved().PointerSpeed ?? ControllerMap.Desktop.PointerSpeed, (s, value) => s.PointerSpeed = value),
                Speed("DesktopScrollSpeed", () => Saved().ScrollSpeed ?? ControllerMap.Desktop.ScrollSpeed, (s, value) => s.ScrollSpeed = value),
            };
            if (new[] { true, false }.Any(left => MouseLayouts.Stick(Saved(), ControllerMap.Desktop, left) == MouseLayouts.StickAimMode))
            {
                AimSettings Aim() => AimSettings.Of(Saved());
                PadRow Center(string label, Func<int> get, Action<GameMouseControls, int> set) => new()
                {
                    Label = L10n.Get(label), Stepper = true,
                    Detail = L10n.Get("MouseAimCenterDetail"),
                    Value = () => L10n.Format("GyroPercent0", get().ToString("+0;-0;0")),
                    Fraction = () => (get() + AimSettings.CenterLimit) / (2.0 * AimSettings.CenterLimit),
                    Adjust = step => Change(s => set(s, Math.Clamp(get() + Math.Sign(step) * AimSettings.CenterStep, -AimSettings.CenterLimit, AimSettings.CenterLimit))),
                };
                rows.Add(PadRow.Section(L10n.Get("MouseStickAim")));
                rows.Add(new PadRow
                {
                    Label = L10n.Get("MouseAimReach"), Stepper = true,
                    Detail = L10n.Get("MouseAimReachDetail"),
                    Value = () => L10n.Format("GyroPercent0", Aim().Reach),
                    Fraction = () => (Aim().Reach - StickAim.MinReach) / (double)(StickAim.MaxReach - StickAim.MinReach),
                    Adjust = step => Change(s => s.AimReach = Math.Clamp(Aim().Reach + Math.Sign(step) * AimSettings.ReachStep, StickAim.MinReach, StickAim.MaxReach)),
                });
                rows.Add(Center("MouseAimCenterX", () => Aim().CenterX, (s, value) => s.AimCenterX = value));
                rows.Add(Center("MouseAimCenterY", () => Aim().CenterY, (s, value) => s.AimCenterY = value));
                rows.Add(new PadRow
                {
                    Label = L10n.Get("MouseAimReturns"),
                    IsOn = () => Aim().Returns,
                    Adjust = _ => Change(s => s.AimReturns = !s.AimReturns),
                });
            }
            // View and Menu have no label on the picture: their rows are here, as on the Desktop map's page.
            rows.Add(PadRow.Section(L10n.Get("DesktopViewAndMenu")));
            rows.Add(DesktopButtonRow(GamepadInputId.View));
            rows.Add(DesktopButtonRow(GamepadInputId.Menu));
            rows.Add(PadRow.Section(L10n.Get("Reset")));
            rows.Add(new PadRow
            {
                Label = L10n.Get("MouseLayoutReset"),
                Detail = L10n.Get("MouseLayoutResetDetail"),
                Value = () => L10n.Format("0Changed", MouseLayouts.ChangeCount(Saved(), ControllerMap.Desktop)),
                Invoke = () => ConfirmMapping(L10n.Get("MouseLayoutReset") + "?", L10n.Get("Reset"), () => GameControlsService.Change(game.Key, MouseLayouts.Reset)),
            });
            return rows;
        }
    }
}
