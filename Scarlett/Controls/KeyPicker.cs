using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using Windows.UI;

namespace Scarlett.Controls
{
    /// <summary>
    /// An on-screen keyboard driven by the D-pad, for choosing the key a controller button sends.
    /// LT / RT switch between the keyboard and the extra keys (numpad, navigation, media). A on Ctrl, Shift, Alt or
    /// Win holds that modifier (A again releases it) and A on any other key picks it with everything held, for a
    /// combination such as Ctrl + Shift + H. X picks the held keys on their own (Left Shift, Ctrl + Left Alt). The
    /// strip beside the tabs shows what A would pick. Caps can be tapped too.
    /// </summary>
    internal sealed class KeyPicker : Grid
    {
        private sealed record Key(string Cap, string Name, int Vk, double Width);

        private static readonly Key[][] Main = BuildMain();
        private static readonly Key[][] More = BuildMore();
        private static double U => Metrics.KeyPicker.KeySize;
        private static double Gap => Metrics.KeyPicker.Gap;

        private readonly Canvas _canvas = new();
        private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
        /// <summary>The combination being built: held modifiers as green caps, then the key under the cursor as an outline.</summary>
        private readonly StackPanel _strip = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
        private readonly List<(Key Key, Border Cap, int Row)> _caps = new();
        private Key[][] _layout = Main;
        private int _row, _col;
        private readonly Func<int?> _current;
        /// <summary>The modifiers held with the next key picked.</summary>
        private readonly HeldModifiers _held;

        /// <summary>The key under the cursor or the held modifiers changed.</summary>
        public event Action? Moved;
        /// <summary>A key was chosen: a virtual-key code, with modifier flags when it's a combination (see <see cref="KeyCombo"/>).</summary>
        public event Action<int>? Picked;

        /// <summary>A cap was tapped: the host should give the keyboard the controller focus first.</summary>
        public Action? Touched { get; set; }

        public string FocusedName => _layout[_row][_col].Name;
        public int FocusedVk => _layout[_row][_col].Vk;

        /// <summary>What A does on the key under the cursor: "Pick", "Hold Shift", "Release Shift" or "Save Ctrl + Shift + I".</summary>
        public string PickHint
        {
            get
            {
                if (KeyCombo.FlagOf(FocusedVk) is int flag)
                    return L10n.Format(_held.Holds(FocusedVk) ? "ReleaseKey0" : "HoldKey0", ControllerMap.ModifierName(flag));
                return _held.Any ? L10n.Format("SaveKey0", ControllerMap.KeyName(_held.With(FocusedVk))) : L10n.Get("Pick");
            }
        }

        /// <summary>What X does while modifiers are held ("Save Left Shift", "Save Ctrl + Left Alt"); null when none are.</summary>
        public string? SaveHeldHint => _held.Alone is int value ? L10n.Format("SaveKey0", ControllerMap.KeyName(value)) : null;

        /// <param name="current">The key or combination the button sends now (opens on it, its modifiers held).</param>
        /// <param name="start">Where to open when there is no current key (e.g. the last key picked); otherwise Esc.</param>
        public KeyPicker(Func<int?> current, int? start = null)
        {
            _current = current;
            // A button that already sends a combination opens with its modifiers held and its key under the cursor.
            _held = new HeldModifiers(current());
            RowSpacing = 18;
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            tabs.Children.Add(PadPanel.Glyph("LT"));
            tabs.Children.Add(_tabs);
            tabs.Children.Add(PadPanel.Glyph("RT"));
            // The strip takes the width left beside the tabs and shrinks to it rather than being cut off.
            var strip = new Viewbox { Child = _strip, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left, Height = 30 };
            var head = new Grid { ColumnSpacing = 20 };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition());
            SetColumn(strip, 1);
            head.Children.Add(tabs);
            head.Children.Add(strip);
            Children.Add(head);
            var box = new Viewbox { Child = _canvas, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left };
            SetRow(box, 1);
            Children.Add(box);
            Show(Main);
            if (current() is int vk) FocusVk(KeyCombo.Key(vk));
            else if (start is int key) FocusVk(KeyCombo.Key(key));
        }

        /// <summary>
        /// D-pad moves; A holds a modifier or picks a key; X picks the held modifiers alone; LT/RT switch layouts. Menu
        /// on a modifier holds it too, as it did before A took that over. B is left to the page.
        /// </summary>
        public bool Handle(PadButton button)
        {
            switch (button)
            {
                case PadButton.Left: Move(0, -1); return true;
                case PadButton.Right: Move(0, 1); return true;
                case PadButton.Up: Move(-1, 0); return true;
                case PadButton.Down: Move(1, 0); return true;
                case PadButton.LT or PadButton.RT:
                    Show(_layout == Main ? More : Main);
                    UiSound.Play(ElementSoundKind.Focus);
                    Moved?.Invoke();
                    return true;
                case PadButton.A:
                    Press();
                    return true;
                case PadButton.X:
                    // The held keys on their own: a modifier as a key (Left Shift), or modifiers together (Ctrl + Left Alt).
                    if (_held.Alone is not int alone) return false;
                    UiSound.Play(ElementSoundKind.Invoke);
                    Picked?.Invoke(alone);
                    return true;
                case PadButton.Menu:
                    // Taken on every key: an unhandled Menu would close the whole settings panel.
                    if (KeyCombo.FlagOf(FocusedVk) != null) Press();
                    return true;
            }
            return false;
        }

        /// <summary>A on the key under the cursor: a modifier is held or released, any other key is picked with everything held.</summary>
        private void Press()
        {
            UiSound.Play(ElementSoundKind.Invoke);
            if (_held.Toggle(FocusedVk))
            {
                Paint();
                Moved?.Invoke();
            }
            else Picked?.Invoke(_held.With(FocusedVk));
        }

        public void Refresh() => Paint();

        private void FocusVk(int vk)
        {
            foreach (var layout in new[] { Main, More })
                for (int r = 0; r < layout.Length; r++)
                    for (int c = 0; c < layout[r].Length; c++)
                        if (layout[r][c].Vk == vk)
                        {
                            if (layout != _layout) Show(layout);
                            _row = r; _col = c; Paint();
                            return;
                        }
        }

        private void Move(int dr, int dc)
        {
            if (dc != 0)
            {
                int c = _col + dc;
                if (c < 0 || c >= _layout[_row].Length) return;
                _col = c;
            }
            else
            {
                int r = _row + dr;
                if (r < 0 || r >= _layout.Length) return;
                double x = Center(_layout[_row], _col);
                _col = Enumerable.Range(0, _layout[r].Length).OrderBy(i => Math.Abs(Center(_layout[r], i) - x)).First();
                _row = r;
            }
            UiSound.Play(ElementSoundKind.Focus);
            Paint();
            Moved?.Invoke();
        }

        private static double Center(Key[] row, int index) => row.Take(index).Sum(k => k.Width) + row[index].Width / 2;

        private void Show(Key[][] layout)
        {
            _layout = layout;
            _row = Math.Min(_row, layout.Length - 1);
            _col = Math.Min(_col, layout[_row].Length - 1);
            _canvas.Children.Clear();
            _caps.Clear();
            for (int r = 0; r < layout.Length; r++)
            {
                double x = 0;
                for (int c = 0; c < layout[r].Length; c++)
                {
                    var key = layout[r][c];
                    int row = r, col = c;
                    var cap = new Border
                    {
                        Width = key.Width * U - Gap, Height = U - Gap, CornerRadius = Shape.CornerMedium,
                        Child = new TextBlock
                        {
                            Text = key.Cap, FontSize = key.Cap.Length > 3 ? TypeRamp.Body : TypeRamp.TitleSmall, FontWeight = TypeRamp.SemiBold,
                            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                        },
                    };
                    // A tap is the cursor moving there and A.
                    cap.Tapped += (_, e) =>
                    {
                        e.Handled = true;
                        Touched?.Invoke();
                        _row = row; _col = col;
                        Paint();
                        Moved?.Invoke();
                        Press();
                    };
                    Canvas.SetLeft(cap, x * U); Canvas.SetTop(cap, r * U);
                    _canvas.Children.Add(cap);
                    _caps.Add((key, cap, r));
                    x += key.Width;
                }
            }
            _canvas.Width = 15 * U; _canvas.Height = layout.Length * U;
            _tabs.Children.Clear();
            foreach (var (label, l) in new[] { (L10n.Get("KeyboardTab"), Main), (L10n.Get("MoreKeys"), More) })
            {
                var tab = new Border
                {
                    Padding = new Thickness(14, 5, 14, 6), CornerRadius = Shape.PillCorner(30),
                    Background = new SolidColorBrush(l == layout ? Palette.OverlayLight : Palette.LightAt(Theming.Opacity.Hairline)),
                    Child = new TextBlock { Text = label, FontSize = TypeRamp.Body, FontWeight = TypeRamp.SemiBold, Foreground = new SolidColorBrush(l == layout ? Palette.Black : Palette.Text) },
                };
                tab.Tapped += (_, e) =>
                {
                    e.Handled = true;
                    Touched?.Invoke();
                    if (l != _layout) Handle(PadButton.RT); // two tabs: either trigger goes to the other one
                };
                _tabs.Children.Add(tab);
            }
            Paint();
        }

        private void Paint()
        {
            int? current = _current() is int value ? KeyCombo.Key(value) : null;
            var focused = _layout[_row][_col];
            foreach (var (key, cap, _) in _caps)
            {
                bool isFocused = ReferenceEquals(key, focused), isCurrent = key.Vk == current;
                // Held modifiers: both caps of the modifier get a green outline and tint.
                bool held = _held.Holds(key.Vk);
                cap.Background = new SolidColorBrush(isCurrent ? Palette.Accent : held ? Palette.Alpha(Palette.Accent, 0x40)
                    : isFocused ? Palette.LightAt(Theming.Opacity.Strong) : Palette.LightAt(Theming.Opacity.Subtle));
                cap.BorderBrush = new SolidColorBrush(isFocused ? Palette.FocusRing : held ? Palette.Accent : Colors.Transparent);
                cap.BorderThickness = new Thickness(isFocused || held ? 3 : 0);
                ((TextBlock)cap.Child).Foreground = new SolidColorBrush(isCurrent ? Palette.TextOnAccent : Palette.Text);
            }
            PaintStrip(focused);
        }

        /// <summary>
        /// The strip reads as what A would pick: the held modifiers, then the key under the cursor as an outline (a
        /// modifier there would be held next; on one that is already held, the key is still to come).
        /// </summary>
        private void PaintStrip(Key focused)
        {
            _strip.Children.Clear();
            foreach (string name in KeyCombo.ModifierNames(_held.Flags, ControllerMap.ModifierName))
            {
                _strip.Children.Add(StripCap(name, held: true));
                _strip.Children.Add(new TextBlock { Text = "+", FontSize = TypeRamp.BodyLarge, FontWeight = TypeRamp.SemiBold, Opacity = 0.5, VerticalAlignment = VerticalAlignment.Center });
            }
            string next = _held.Holds(focused.Vk) ? "…"
                : KeyCombo.FlagOf(focused.Vk) is int flag ? ControllerMap.ModifierName(flag) : focused.Name;
            _strip.Children.Add(StripCap(next, held: false));
        }

        private static Border StripCap(string text, bool held) => new()
        {
            Height = 30, MinWidth = 36, Padding = new Thickness(10, 0, 10, 0), CornerRadius = Shape.CornerSmall,
            Background = new SolidColorBrush(held ? Palette.Alpha(Palette.Accent, 0x40) : Colors.Transparent),
            BorderBrush = new SolidColorBrush(held ? Palette.Accent : Palette.LightAt(Theming.Opacity.FocusDim)),
            BorderThickness = new Thickness(2),
            Child = new TextBlock
            {
                Text = text, FontSize = TypeRamp.Body, FontWeight = TypeRamp.SemiBold,
                Foreground = new SolidColorBrush(held ? Palette.Text : Palette.LightAt(Theming.Opacity.Text)),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };

        // ------------------------------------------------------------------ layouts

        /// <summary>Display name for a virtual-key code, or null if it isn't on either layout.</summary>
        public static string? NameOf(int vk) =>
            Main.Concat(More).SelectMany(r => r).FirstOrDefault(k => k.Vk == vk)?.Name;

        private static Key K(string cap, int vk, double width = 1, string? name = null) => new(cap, name ?? cap, vk, width);

        private static Key[][] BuildMain()
        {
            Key[] Row(string chars, Func<char, int> vk) => chars.Select(c => K(c.ToString(), vk(c))).ToArray();
            var f = Enumerable.Range(1, 12).Select(i => K($"F{i}", 0x6F + i)).ToArray();
            return new[]
            {
                new[] { K("Esc", 0x1B) }.Concat(f).Concat(new[] { K("Ins", 0x2D, name: "Insert"), K("Del", 0x2E, name: "Delete") }).ToArray(),
                new[] { K("`", 0xC0) }.Concat(Row("1234567890", c => c)).Concat(new[] { K("-", 0xBD), K("=", 0xBB), K("Backspace", 0x08, 2) }).ToArray(),
                new[] { K("Tab", 0x09, 1.5) }.Concat(Row("QWERTYUIOP", c => c)).Concat(new[] { K("[", 0xDB), K("]", 0xDD), K("\\", 0xDC, 1.5) }).ToArray(),
                new[] { K("Caps", 0x14, 1.75, "Caps Lock") }.Concat(Row("ASDFGHJKL", c => c)).Concat(new[] { K(";", 0xBA), K("'", 0xDE), K("Enter", 0x0D, 2.25) }).ToArray(),
                new[] { K("Shift", 0xA0, 2.25, "Left Shift") }.Concat(Row("ZXCVBNM", c => c)).Concat(new[] { K(",", 0xBC), K(".", 0xBE), K("/", 0xBF), K("Shift", 0xA1, 2.75, "Right Shift") }).ToArray(),
                new[]
                {
                    K("Ctrl", 0xA2, 1.5, "Left Ctrl"), K("Win", 0x5B, 1.25, "Windows"), K("Alt", 0xA4, 1.25, "Left Alt"), K("Space", 0x20, 4.5),
                    K("Alt", 0xA5, 1.25, "Right Alt"), K("Ctrl", 0xA3, 1.25, "Right Ctrl"),
                    K("←", 0x25, name: "Left arrow"), K("↑", 0x26, name: "Up arrow"), K("↓", 0x28, name: "Down arrow"), K("→", 0x27, name: "Right arrow"),
                },
            };
        }

        private static Key[][] BuildMore() => new[]
        {
            Enumerable.Range(0, 10).Select(i => K($"Num {i}", 0x60 + i, 1.5, $"Numpad {i}")).ToArray(),
            new[]
            {
                K("Num +", 0x6B, 1.5, "Numpad +"), K("Num -", 0x6D, 1.5, "Numpad -"), K("Num *", 0x6A, 1.5, "Numpad *"), K("Num /", 0x6F, 1.5, "Numpad /"),
                K("Num .", 0x6E, 1.5, "Numpad ."), K("Home", 0x24, 1.5), K("End", 0x23, 1.5), K("PgUp", 0x21, 1.5, "Page Up"),
                K("PgDn", 0x22, 1.5, "Page Down"), K("PrtSc", 0x2C, 1.5, "Print Screen"),
            },
            new[]
            {
                K("Vol -", 0xAE, 2.5, "Volume down"), K("Vol +", 0xAF, 2.5, "Volume up"), K("Mute", 0xAD, 2.5),
                K("Play / Pause", 0xB3, 2.5), K("Previous", 0xB1, 2.5, "Previous track"), K("Next", 0xB0, 2.5, "Next track"),
            },
            // The modifiers again, so a combination with a key from this tab needs no trip back to the keyboard.
            new[] { K("Ctrl", 0xA2, 2.5, "Left Ctrl"), K("Shift", 0xA0, 2.5, "Left Shift"), K("Alt", 0xA4, 2.5, "Left Alt"), K("Win", 0x5B, 2.5, "Windows") },
        };
    }
}
