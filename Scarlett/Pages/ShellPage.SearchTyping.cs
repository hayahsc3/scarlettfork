using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Scarlett.Services;
using Scarlett.Surfaces;
using System;

namespace Scarlett.Pages
{
    // Typing in a search box (or a message to a friend, ITypingSurface) with the touch keyboard up, guarded against everything that could take it away.
    //
    // Docked to a TV with an external controller (JuJoAr's report), the keyboard came up on Y but went away as soon as
    // typing began. That couldn't be reproduced on a device's own screen (Legion Go 2, 2026-12-12, with an external pad,
    // whether Windows showed the keyboard or Scarlett opened it with its toggle), so each way it could go is covered:
    //  1. Scarlett's own controller handling on the search bar (A was Done, Up and Down left the box): while the
    //     keyboard is up only B acts (CatalogSearchInput).
    //  2. Windows' controller keys (VK_GAMEPAD_*), which Windows sends to the window in front: Scarlett's box gets them
    //     too, and XAML moves the focus out of a text box on the D-pad. They are held back from the box while the
    //     keyboard is up.
    //  3. The box losing the focus some other way while the keyboard is up: docked, the box takes it back (there's no
    //     touch there to have meant it), at most a few times.
    //  4. Windows closing the keyboard by itself on a press (it closes it when a hardware keyboard key is let go, and
    //     docked it doesn't count the device as a tablet): docked, a keyboard gone a moment after a press the bar
    //     didn't act on is opened again, at most a few times.
    // Each logs a [Search] line, so a log says which it was. What decides whether the keyboard gets the controller (the
    // window in front, controller keys held back, desktop controls) is looked at all through the typing (TypingWatch).
    public sealed partial class ShellPage
    {
        /// <summary>How long after a press the keyboard is looked at again, and how many reopens or refocuses one typing gets.</summary>
        private const int TypingCheckAfterMs = 450, TypingRescues = 3;

        private sealed class Typing
        {
            public required TextBox Box;
            public required ISurface Tab;
            /// <summary>On an external display (not the device's own screen), where there is no touch.</summary>
            public required bool Docked;
            public int Reopens, Refocuses, KeysHeldBack;
            public PadButton? LastPress;
            public long LastPressAt;
            public Microsoft.UI.Dispatching.DispatcherQueueTimer? Check, Look;
            public readonly TypingWatch Watch = new();
            public int Looks;
            public bool KeyboardUp;
            public int Length;
        }

        /// <summary>How often the typing is looked at for the log: a short tap still shows.</summary>
        private const int TypingLookMs = 50;

        private Typing? _typing;

        /// <summary>Called once the page's box has the focus and the keyboard was asked for.</summary>
        private void StartTyping()
        {
            EndTyping(null);
            if (XamlRoot == null || Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(XamlRoot) is not TextBox box)
            {
                DebugLogger.Log("[Search] typing began but no text box has the focus");
                return;
            }
            var typing = new Typing { Box = box, Tab = ShowingTab, Docked = !BuiltInDisplay.Contains(App.MainHwnd), Length = box.Text.Length };
            _typing = typing;
            box.PreviewKeyDown += OnTypingKey;
            box.LostFocus += OnTypingFocusLost;
            box.TextChanged += OnTypingText;
            DebugLogger.Log($"[Search] typing on {ShowingTab.Id} ({(typing.Docked ? "external display" : "device screen")})");
            LogControllerForKeyboard();
            LookAtTyping(typing);
            typing.Look = DispatcherQueue.CreateTimer();
            typing.Look.Interval = TimeSpan.FromMilliseconds(TypingLookMs);
            typing.Look.Tick += (timer, _) =>
            {
                if (_typing != typing) { timer.Stop(); return; }
                LookAtTyping(typing);
            };
            typing.Look.Start();
        }

        /// <summary>One look for the log. A look that fails ends them: they are for the log only.</summary>
        private static void LookAtTyping(Typing t)
        {
            try
            {
                if (t.Looks++ % 4 == 0) t.KeyboardUp = OnScreenKeyboard.Up(out _); // it asks several parts of Windows
                bool read = false, a = false;
                foreach (var pad in Windows.Gaming.Input.Gamepad.Gamepads)
                {
                    var r = pad.GetCurrentReading();
                    a |= (r.Buttons & Windows.Gaming.Input.GamepadButtons.A) != 0;
                    read |= ControllerInput.Pressing(r.Buttons, r.LeftThumbstickX, r.LeftThumbstickY, r.LeftTrigger, r.RightTrigger);
                }
                var own = BackgroundGamepad.Current;
                bool reported = ControllerInput.Pressing(own.Buttons, own.X, own.Y, own.LeftTrigger, own.RightTrigger);
                a |= (own.Buttons & Windows.Gaming.Input.GamepadButtons.A) != 0;
                var look = new TypingWatch.Look(t.KeyboardUp, ForegroundMonitor.Describe(), GamepadKeyMute.State, DesktopControlsService.State, read, reported, a, OnScreenKeyboard.Opener);
                if (t.Watch.Step(look, Environment.TickCount64) is { } line) DebugLogger.Log($"[Search] {line}");
            }
            catch (Exception ex)
            {
                t.Look?.Stop();
                DebugLogger.Log($"[Search] the typing can't be looked at: {ex.Message}");
            }
        }

        /// <summary>Counts what arrives in the box for the log; the text itself is never kept or logged.</summary>
        private void OnTypingText(object sender, TextChangedEventArgs e)
        {
            if (_typing is not { } t || !ReferenceEquals(sender, t.Box)) return;
            int length = t.Box.Text.Length, added = length - t.Length;
            t.Length = length;
            if (added <= 0) return;
            LookAtTyping(t); // an A press since the last look comes first
            t.Watch.Typed(added, Environment.TickCount64);
        }

        /// <summary>
        /// For the log, once per typing: what may decide whether Windows' keyboard follows the controller (its number, when
        /// it last came back, suspended games holding older ones, Steam). Off the UI thread: it lists processes.
        /// </summary>
        private static void LogControllerForKeyboard() => System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                long now = Environment.TickCount64;
                var steam = System.Diagnostics.Process.GetProcessesByName("steam");
                var keyboard = System.Diagnostics.Process.GetProcessesByName("TextInputHost");
                string host = "not running";
                try { if (keyboard.Length > 0) host = $"running for {(DateTime.Now - keyboard[0].StartTime).TotalHours:F1} h"; }
                catch { host = "running"; } // Windows may keep its start time to itself
                DebugLogger.Log($"[Search] {PadArrivals.Current.Describe(now)}; {QuickResume.SuspendedCount} game(s) suspended; Steam {(steam.Length > 0 ? "running" : "not running")}; "
                    + $"Windows up {now / 3_600_000.0:F1} h, its keyboard {host}");
                foreach (var p in steam) p.Dispose();
                foreach (var p in keyboard) p.Dispose();
            }
            catch (Exception ex) { DebugLogger.Log($"[Search] the controller can't be described: {ex.Message}"); }
        });

        /// <summary>Scarlett ends the typing itself (before it hides the keyboard or takes the focus); why is logged if given.</summary>
        private void EndTyping(string? why)
        {
            if (_typing is not { } t) return;
            _typing = null;
            t.Box.PreviewKeyDown -= OnTypingKey;
            t.Box.LostFocus -= OnTypingFocusLost;
            t.Box.TextChanged -= OnTypingText;
            t.Check?.Stop();
            t.Look?.Stop();
            DebugLogger.Log($"[Search] {t.Watch.Summary(Windows.Gaming.Input.Gamepad.Gamepads.Count)}");
            if (why != null)
                DebugLogger.Log($"[Search] typing over: {why} (reopened {t.Reopens}, focus taken back {t.Refocuses}, controller keys held back {t.KeysHeldBack})");
        }

        /// <summary>
        /// A press the bar left to the keyboard: docked, the keyboard is looked at again a moment later, and opened again
        /// if Windows took it away.
        /// </summary>
        private void TypingPress(PadButton button)
        {
            if (_typing is not { } t) return;
            t.LastPress = button;
            t.LastPressAt = Environment.TickCount64;
            if (!t.Docked) return;
            if (t.Check == null)
            {
                t.Check = DispatcherQueue.CreateTimer();
                t.Check.Interval = TimeSpan.FromMilliseconds(TypingCheckAfterMs);
                t.Check.IsRepeating = false;
                t.Check.Tick += (timer, _) =>
                {
                    timer.Stop();
                    if (_typing != t || !(SearchEditing || ShowingTab is ITypingSurface { Typing: true })) return;
                    if (OnScreenKeyboard.Up(out string how)) return;
                    string after = $"{TypingCheckAfterMs} ms after {t.LastPress}";
                    if (t.Reopens >= TypingRescues)
                    {
                        DebugLogger.Log($"[Search] the touch keyboard closed {after} again ({how}); not opening it again");
                        UpdateFooter();
                        return;
                    }
                    t.Reopens++;
                    DebugLogger.Log($"[Search] the touch keyboard closed {after}, not by Scarlett ({how}); opening it again");
                    OnScreenKeyboard.Show();
                    FooterOnceKeyboardSettles();
                };
            }
            t.Check.Stop();
            t.Check.Start();
        }

        /// <summary>Windows' controller keys reach the box too; while the keyboard is up they are the keyboard's.</summary>
        private void OnTypingKey(object sender, KeyRoutedEventArgs e)
        {
            if (_typing is not { } t || (int)e.Key is < 195 or > 218) return; // VK_GAMEPAD_A .. VK_GAMEPAD_RIGHT_THUMBSTICK_LEFT
            if (!OnScreenKeyboard.Up(out _)) return;
            e.Handled = true;
            if (t.KeysHeldBack++ == 0) DebugLogger.Log($"[Search] Windows' controller key {e.Key} held back from the search box while the keyboard is up");
        }

        private void OnTypingFocusLost(object sender, RoutedEventArgs e)
        {
            if (_typing is not { } t || !ReferenceEquals(sender, t.Box)) return;
            object? now = XamlRoot == null ? null : Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(XamlRoot);
            string to = now?.GetType().Name ?? "nothing";
            string press = t.LastPress is { } p ? $"{p} {Environment.TickCount64 - t.LastPressAt} ms before" : "no press yet";
            bool up = OnScreenKeyboard.Up(out string how);
            // Only for a keyboard something sees: one merely assumed up may have been closed with its own key, and taking
            // the focus back then left every press but B doing nothing (Go 2, 2026-12-12: "Scarlett seems to freeze").
            if (t.Docked && up && !OnScreenKeyboard.Assumed && LauncherIsActive && !_surfaces.Covered && ShowingTab == t.Tab && t.Refocuses < TypingRescues)
            {
                t.Refocuses++;
                DebugLogger.Log($"[Search] the search box lost the focus to {to} while typing ({press}; {how}); taking it back");
                DispatcherQueue.TryEnqueue(() => { if (_typing == t) t.Box.Focus(FocusState.Keyboard); });
                return;
            }
            EndTyping($"the search box lost the focus to {to} ({press}; keyboard {(up ? "up" : "not up")}, docked {t.Docked}, in front {LauncherIsActive}, covered {_surfaces.Covered})");
            // Nothing is typed into any more: a keyboard Scarlett opened with its toggle would otherwise stay up, and count
            // as up for the next search.
            if (up) OnScreenKeyboard.Hide();
            UpdateFooter();
        }
    }
}
