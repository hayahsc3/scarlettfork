using Microsoft.UI.Dispatching;
using Scarlett.Models;
using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace Scarlett.Services
{
    /// <summary>What desktop mode asks of Scarlett's window. MainWindow implements it.</summary>
    internal interface IDesktopModeHost
    {
        /// <summary>The "Scarlett updated" page has the window.</summary>
        bool UpdateShowing { get; }

        /// <summary>Xbox mode setup (Scarlett can't be its home app yet) has the window.</summary>
        bool SetupShowing { get; }

        /// <summary>Any open menu closes (a game under it keeps the screen) and the window hides, with everything else left running.</summary>
        void HideForDesktop();

        /// <summary>The window shows again, full screen and in front, on <paramref name="tab"/> (null: the tab it was on).</summary>
        void ShowShellOn(string? tab);

        /// <summary>A short message in Scarlett's toast.</summary>
        void Say(string text);

        /// <summary>Scarlett closes: everything stops (MainWindow.ShutDown) and the process exits.</summary>
        void Quit();
    }

    /// <summary>
    /// Desktop mode: Xbox mode (Windows' full screen experience) is off and Scarlett keeps running with no window, so the
    /// controller buttons, the Xbox button and Quick access still work on the desktop. "Switch to desktop mode" enters it
    /// (<see cref="TrySwitchToBackgroundAsync"/>), as does Xbox mode going off by any other route while Scarlett is up;
    /// "Back to Scarlett" (<see cref="ReturnAsync"/>), Scarlett started again, or Xbox mode coming back on leaves it.
    /// The decisions are <see cref="DesktopModeRules"/>'; this holds the state and makes the Windows calls. No timer,
    /// thread or poll of its own: it waits on Windows' answers and on Xbox mode's change notification.
    /// </summary>
    internal static class DesktopMode
    {
        [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);

        /// <summary>How long Windows gets to finish a switch the user confirmed (as LeaveXboxModeAsync always waited).</summary>
        private static readonly TimeSpan SwitchWait = TimeSpan.FromSeconds(30);

        private static DispatcherQueue? _ui;
        private static IDesktopModeHost? _host;
        private static volatile bool _active, _xboxModeOn;
        // Scarlett's own Leave or Enter is under way (UI thread): Xbox mode's change notification leaves it to that.
        private static bool _switching, _returning;
        private static long _returnedAt = long.MinValue / 2;

        /// <summary>Scarlett runs in the background on the desktop, its window hidden. Any thread.</summary>
        public static bool Active => _active;

        /// <summary>Xbox mode is on, as last read (at start and on each change Windows reports). Any thread.</summary>
        public static bool XboxModeOn => _xboxModeOn;

        /// <summary>Whether Scarlett may stay in the background here and now (<see cref="DesktopModeRules.MayRunInBackground"/>). UI thread.</summary>
        public static bool MayRunInBackground => _host is { } host && DesktopModeRules.MayRunInBackground(SettingsStore.Data.OnboardingCompleted,
            host.UpdateShowing, host.SetupShowing, DeviceProfile.IsLivingRoom, App.SkippedXboxMode || DevPreview.Active);

        /// <summary>What the menu's Power card offers for desktop mode (<see cref="DesktopModeRules.PowerRow"/>). UI thread.</summary>
        public static DesktopPowerRow PowerRow => DesktopModeRules.PowerRow(_active, MayRunInBackground && _xboxModeOn);

        /// <summary>Called once by MainWindow, on the UI thread: Xbox mode's changes are watched for the app's life from here.</summary>
        public static void Init(DispatcherQueue ui, IDesktopModeHost host)
        {
            _ui = ui;
            _host = host;
            _xboxModeOn = XboxMode.IsOn;
            XboxMode.Changed += OnXboxModeChanged;
        }

        // ── Entering ────────────────────────────────────────────────

        /// <summary>
        /// "Switch to desktop mode": where Scarlett may stay in the background and Xbox mode is on, Windows is asked to
        /// leave it (it asks the user, off the UI thread since the call can wait for the answer) and Scarlett hides. True
        /// when that path was taken, whatever the user answered; false when the old way applies (the caller closes Scarlett).
        /// </summary>
        public static async Task<bool> TrySwitchToBackgroundAsync()
        {
            if (_host is not { } host) return false;
            bool on = XboxMode.IsOn;
            _xboxModeOn = on;
            var choice = DesktopModeRules.ForSwitch(MayRunInBackground, on);
            if (choice == DesktopSwitch.Quit)
            {
                DebugLogger.Log($"[DesktopMode] switch to desktop: the background state doesn't apply here (Xbox mode on={on}, living room={DeviceProfile.IsLivingRoom}, dev={App.SkippedXboxMode || DevPreview.Active}); closing Scarlett as before");
                return false;
            }
            if (_switching || _active)
            {
                DebugLogger.Log($"[DesktopMode] switch to desktop: already {(_active ? "in desktop mode" : "switching")}");
                return true;
            }
            _switching = true;
            try
            {
                DebugLogger.Log("[DesktopMode] switch to desktop: asking Windows to leave Xbox mode");
                bool confirmed = await Task.Run(() => XboxMode.Leave());
                bool off = confirmed ? await WaitForXboxModeAsync(on: false) : !XboxMode.IsOn;
                if (!off)
                {
                    DebugLogger.Log($"[DesktopMode] switch to desktop: Xbox mode stays on (Windows answered {(confirmed ? "yes, but Xbox mode didn't go off in time" : "no: the user stayed")})");
                    host.Say(L10n.Get("DesktopModeStayed"));
                    return true;
                }
                EnterBackground("Switch to desktop mode");
                return true;
            }
            finally { _switching = false; }
        }

        /// <summary>
        /// "Leave Xbox mode" in Settings on a living-room PC, where Scarlett is a normal app: Windows is asked to leave it
        /// (it asks the user, off the UI thread since the call can wait for the answer) and Scarlett stays up, in front on
        /// the desktop. If the user stays, a toast says so. A second press while Windows is asking does nothing. UI thread.
        /// </summary>
        public static async Task LeaveXboxModeAndStayUpAsync()
        {
            if (_host is not { } host || _switching || _active) return;
            _switching = true;
            try
            {
                DebugLogger.Log("[DesktopMode] leave Xbox mode, Scarlett staying up: asking Windows");
                bool confirmed = await Task.Run(() => XboxMode.Leave());
                bool off = confirmed ? await WaitForXboxModeAsync(on: false) : !XboxMode.IsOn;
                if (!off)
                {
                    DebugLogger.Log($"[DesktopMode] leave Xbox mode: it stays on (Windows answered {(confirmed ? "yes, but Xbox mode didn't go off in time" : "no: the user stayed")})");
                    host.Say(L10n.Get("DesktopModeStayed"));
                    return;
                }
                _xboxModeOn = false;
                DebugLogger.Log("[DesktopMode] left Xbox mode, Scarlett stays up");
                App.ForceForeground(); // the desktop comes up over it as Windows switches
            }
            finally { _switching = false; }
        }

        private static void EnterBackground(string why)
        {
            _active = true;
            _xboxModeOn = false;
            DebugLogger.Log($"[DesktopMode] in the background on the desktop ({why}): window hidden, buttons and Quick access still on");
            _host?.HideForDesktop();
        }

        // ── Xbox mode changed, by any route ─────────────────────────────

        // Raised on a thread of Windows'. Reads the state there, and acts on it on the UI thread.
        private static void OnXboxModeChanged()
        {
            bool on = XboxMode.IsOn;
            _ui?.TryEnqueue(() => ApplyXboxModeChange(on));
        }

        private static void ApplyXboxModeChange(bool on)
        {
            bool was = _xboxModeOn;
            _xboxModeOn = on;
            var step = DesktopModeRules.ForXboxModeChange(was, on, _active, _switching, MayRunInBackground);
            if (step == DesktopChange.Nothing && was == on) return; // a repeat: nothing to say
            DebugLogger.Log($"[DesktopMode] Xbox mode changed: {(was ? "on" : "off")} → {(on ? "on" : "off")} (in desktop mode={_active}, Scarlett switching={_switching}): {step}");
            switch (step)
            {
                case DesktopChange.EnterBackground:
                    EnterBackground("Xbox mode was turned off outside Scarlett");
                    break;
                case DesktopChange.LeaveBackground:
                    _active = false;
                    _returnedAt = Environment.TickCount64;
                    DebugLogger.Log("[DesktopMode] Xbox mode is on again: showing Scarlett");
                    _host?.ShowShellOn(null);
                    break;
            }
        }

        // ── Back to Scarlett ────────────────────────────────────────────

        /// <summary>
        /// Back to Scarlett: Windows is asked to enter Xbox mode (it may ask the user; off the UI thread, since the call
        /// can wait for the answer). Once it is on, Scarlett's window shows on <paramref name="tab"/> and
        /// <paramref name="then"/> runs; if the user stays on the desktop nothing happens. Not in desktop mode: the window
        /// shows and <paramref name="then"/> runs at once. A second call while one is under way does nothing. UI thread.
        /// </summary>
        public static async Task ReturnAsync(string? tab, Action? then = null)
        {
            if (_host is not { } host) return;
            if (!_active)
            {
                host.ShowShellOn(tab);
                RunPending(then);
                return;
            }
            if (_returning)
            {
                DebugLogger.Log($"[DesktopMode] Back to Scarlett ({tab ?? "same tab"}): one is under way already");
                return;
            }
            _returning = true;
            _switching = true;
            try
            {
                // Xbox mode may be on already (turned on outside Scarlett, its notification not handled yet): no second ask.
                bool on = XboxMode.IsOn;
                if (on) DebugLogger.Log($"[DesktopMode] Back to Scarlett ({tab ?? "same tab"}): Xbox mode is on already");
                else
                {
                    DebugLogger.Log($"[DesktopMode] Back to Scarlett ({tab ?? "same tab"}{(then != null ? ", then an action" : "")}): asking Windows to enter Xbox mode");
                    // As at start: entering Xbox mode "succeeds" with nothing on screen when Game Bar isn't fully up.
                    await Task.Run(() => XboxMode.MakeSureGameBarIsRunningAsync());
                    bool confirmed = await Task.Run(() => XboxMode.Enter());
                    on = confirmed ? await WaitForXboxModeAsync(on: true) : XboxMode.IsOn;
                    if (!on)
                    {
                        DebugLogger.Log($"[DesktopMode] Back to Scarlett: staying on the desktop (Windows answered {(confirmed ? "yes, but Xbox mode didn't come on in time" : "no: the user stayed")})");
                        return;
                    }
                }
                _active = false;
                _xboxModeOn = true;
                _returnedAt = Environment.TickCount64;
                DebugLogger.Log($"[DesktopMode] back in Xbox mode: showing Scarlett on {tab ?? "the same tab"}");
                host.ShowShellOn(tab);
                RunPending(then);
            }
            finally
            {
                _returning = false;
                _switching = false;
            }
        }

        private static void RunPending(Action? then)
        {
            if (then == null) return;
            DebugLogger.Log("[DesktopMode] running the action that waited for Scarlett's window");
            try { then(); }
            catch (Exception ex) { DebugLogger.Log($"[DesktopMode] the waiting action failed: {ex}"); }
        }

        /// <summary>
        /// A redirect to the running Scarlett (Program's single-instance redirect, a link, the Library button, the widget's
        /// fallbacks), on <paramref name="tab"/> (null for a scarlett:// link): what it does now (<see cref="DesktopModeRules.ForRedirect"/>). UI thread.
        /// </summary>
        public static DesktopRedirect ForRedirect(string? tab)
        {
            bool justReturned = Environment.TickCount64 - _returnedAt < (long)DesktopModeRules.ReturnGrace.TotalMilliseconds;
            var step = DesktopModeRules.ForRedirect(_active, _returning, justReturned, tab == Surfaces.ShellTabs.Home);
            if (step != DesktopRedirect.Show) DebugLogger.Log($"[DesktopMode] redirect to {tab ?? "the launcher"}: {step}");
            return step;
        }

        // ── Closing ─────────────────────────────────────────────────────

        /// <summary>Close Scarlett from desktop mode: everything stops and the process exits (Xbox mode stays off).</summary>
        public static void Quit()
        {
            DebugLogger.Log($"[DesktopMode] closing Scarlett (in desktop mode={_active})");
            _host?.Quit();
        }

        // ── Quick access on the desktop ─────────────────────────────────

        /// <summary>What Quick access opens over (<see cref="DesktopModeRules.QuickMenuTarget"/>): in desktop mode the shell's desktop window when nothing is in front.</summary>
        public static IntPtr QuickMenuTarget(IntPtr foreground, int foregroundPid) =>
            DesktopModeRules.QuickMenuTarget(_active, foreground, foregroundPid, Environment.ProcessId, _active ? GetShellWindow() : IntPtr.Zero);

        /// <summary>Where Quick access tries again after failing over <paramref name="failedOver"/> (<see cref="DesktopModeRules.FallbackTarget"/>); zero for the widget.</summary>
        public static IntPtr FallbackTarget(IntPtr failedOver) =>
            DesktopModeRules.FallbackTarget(_active, failedOver, _active ? GetShellWindow() : IntPtr.Zero);

        /// <summary>The window is the bare desktop or a taskbar (<see cref="DesktopModeRules.IsBareDesktop"/>). Any thread.</summary>
        public static bool IsBareDesktop(IntPtr window)
        {
            if (window == IntPtr.Zero) return false;
            var name = new StringBuilder(64);
            return GetClassName(window, name, name.Capacity) > 0 && DesktopModeRules.IsBareDesktop(name.ToString());
        }

        // ── Waiting for Windows ─────────────────────────────────────────

        /// <summary>
        /// After Windows said yes to a switch: true once Xbox mode is <paramref name="on"/> (at once if it is already),
        /// false if it isn't within <see cref="SwitchWait"/>. Waits on the change notification, no polling.
        /// </summary>
        private static async Task<bool> WaitForXboxModeAsync(bool on)
        {
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Check() { if (XboxMode.IsOn == on) done.TrySetResult(true); }
            XboxMode.Changed += Check;
            try
            {
                Check();
                var finished = await Task.WhenAny(done.Task, Task.Delay(SwitchWait));
                return finished == done.Task;
            }
            finally { XboxMode.Changed -= Check; }
        }
    }
}
