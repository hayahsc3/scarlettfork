using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Models;
using Scarlett.Services;
using System;
using System.Diagnostics;
using System.IO;

namespace Scarlett.Pages
{
    /// <summary>
    /// Shown instead of the launcher when Scarlett can't be the Xbox mode home screen yet:
    /// says what's missing and offers the one step that fixes it.
    /// </summary>
    public sealed partial class SetupPage : UserControl
    {
        // Xbox Full Screen Experience Tool (by 8bit2qubit): unlocks the full handheld edition of Xbox mode on any PC.
        private const string XfsetExe = @"C:\Program Files\8bit2qubit\Xbox FullScreen Experience Tool\XboxFullScreenExperienceTool.exe";
        private const string XfsetPage = "https://github.com/8bit2qubit/XboxFullScreenExperienceTool";
        private const string XboxModeSettings = "ms-settings:gaming-fullscreen";

        private ControllerInput? _controller;
        private XboxModeProblem _problem;

        public event EventHandler? ReturnToDesktopRequested;
        public event EventHandler? LivingRoomRequested;

        public SetupPage()
        {
            InitializeComponent();
            PreviewKeyDown += (_, e) =>
            {
                if (PadKeyboard.ButtonFor(e.Key) is not { } button) return;
                OnPad(button);
                e.Handled = true;
            };
        }

        public void Show(XboxModeProblem problem)
        {
            _problem = problem;
            (TitleText.Text, BodyText.Text, ActionButton.Content) = problem switch
            {
                XboxModeProblem.NotAvailable => (
                    L10n.Get("XboxModeIsnTTurnedOn"),
                    L10n.Get("ScarlettHomeScreenWindowsXboxMode"),
                    L10n.Get("GetTheTool")),
                XboxModeProblem.LimitedEdition => (
                    L10n.Get("ThisPCHasTheLimitedXboxMode"),
                    L10n.Get("WindowsOnlyLetsChangeHomeScreen"),
                    L10n.Get("GetTheTool")),
                _ => (
                    L10n.Get("MakeScarlettYourHomeScreen"),
                    L10n.Get("WindowsSettingsGoGamingXboxMode"),
                    L10n.Get("OpenXboxModeSettings")),
            };

            ProblemText.Visibility = Visibility.Collapsed;
            Visibility = Visibility.Visible;
            ActionButton.Focus(FocusState.Programmatic);
            _controller ??= CreateController();
            _controller.Start();
        }

        public void Hide()
        {
            _controller?.Stop();
            Visibility = Visibility.Collapsed;
        }

        private ControllerInput CreateController()
        {
            var input = new ControllerInput(DispatcherQueue);
            input.Pressed += OnPad;
            return input;
        }

        private void OnPad(PadButton button)
        {
                switch (button)
                {
                    case PadButton.Left:
                        MoveFocus(DesktopButton.FocusState != FocusState.Unfocused ? LivingRoomButton : ActionButton);
                        break;
                    case PadButton.Right:
                        MoveFocus(ActionButton.FocusState != FocusState.Unfocused ? LivingRoomButton : DesktopButton);
                        break;
                    case PadButton.A:
                        UiSound.Play(ElementSoundKind.Invoke);
                        if (DesktopButton.FocusState != FocusState.Unfocused) DesktopButton_Click(this, new RoutedEventArgs());
                        else if (LivingRoomButton.FocusState != FocusState.Unfocused) LivingRoomButton_Click(this, new RoutedEventArgs());
                        else ActionButton_Click(this, new RoutedEventArgs());
                        break;
                    case PadButton.B: DesktopButton_Click(this, new RoutedEventArgs()); break;
                }
        }

        private static void MoveFocus(Button button)
        {
            if (button.FocusState != FocusState.Unfocused) return;
            button.Focus(FocusState.Keyboard);
            UiSound.Play(ElementSoundKind.Focus);
        }

        private async void ActionButton_Click(object sender, RoutedEventArgs e)
        {
            ProblemText.Visibility = Visibility.Collapsed;
            // async void: an error escaping here could end the app, and declining the tool's administrator prompt is one.
            bool opened = true;
            try
            {
                if (_problem == XboxModeProblem.NotHomeApp)
                    opened = await Windows.System.Launcher.LaunchUriAsync(new Uri(XboxModeSettings));
                else if (File.Exists(XfsetExe))
                    Process.Start(new ProcessStartInfo(XfsetExe) { UseShellExecute = true })?.Dispose();
                else
                    opened = await Windows.System.Launcher.LaunchUriAsync(new Uri(XfsetPage));
                if (!opened) DebugLogger.Log("[Setup] Xbox mode step: Windows didn't open it");
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Setup] Xbox mode step couldn't start: {ex.GetType().Name} {ex.Message}");
                opened = false;
            }
            if (!opened)
            {
                ProblemText.Text = L10n.Format("CouldnTOpen0", _problem == XboxModeProblem.NotHomeApp
                    ? L10n.Get("Settings") : "Xbox Full Screen Experience Tool");
                ProblemText.Visibility = Visibility.Visible;
            }
        }

        private void DesktopButton_Click(object sender, RoutedEventArgs e) => ReturnToDesktopRequested?.Invoke(this, EventArgs.Empty);

        private void LivingRoomButton_Click(object sender, RoutedEventArgs e)
        {
            SettingsStore.Data.DeviceProfile = DeviceProfile.DesktopId;
            SettingsStore.Save();
            LivingRoomRequested?.Invoke(this, EventArgs.Empty);
        }
    }
}
