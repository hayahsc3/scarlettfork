using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// What a launcher put up while its game starts, as the loading screen relays it: a Windows dialog (<see cref="Native"/>,
    /// answered from the loading screen with its own <see cref="Buttons"/>), or a launcher's own window that may need the
    /// player and can be shown above the loading screen.
    /// </summary>
    internal sealed record LaunchPromptInfo(bool Native, string Owner, string Title, string Text, IReadOnlyList<string> Buttons);

    /// <summary>
    /// The loading screen's model: the stage the launch is at and how far along it is (never going back), the prompt it
    /// relays with the button picked on it, whether a launcher's window is offered (Y shows it) or shown above the loading
    /// screen (Y comes back), and what each button does meanwhile. The game page it turns into, the windows, the hand-over
    /// to the game and its timing are the view's (LaunchSurface), which also says what the prompt is and which window is
    /// offered or shown: they are other programs' windows, known by their handles. After every action and every call that
    /// changes it, it announces each feed that changed (<see cref="SurfaceModel.FeedChanged"/>); the view brackets its own
    /// changes to the prompt and the window with <see cref="Note"/> and <see cref="Tell"/> so they are announced too. With
    /// nothing listening nothing is noted.
    /// </summary>
    internal sealed class LaunchViewModel : SurfaceModel
    {
        // Data feeds
        public const string StageFeed = "launch.stage", ProgressFeed = "launch.progress", PromptFeed = "launch.prompt",
            PromptButtonFeed = "launch.prompt.button", WindowFeed = "launch.window";

        // Actions
        public const string PreviousButton = "launch.prompt.previous", NextButton = "launch.prompt.next",
            Answer = "launch.prompt.answer", ShowWindow = "launch.window.show", BackToLoading = "launch.window.back",
            Cancel = "launch.cancel", MouseControls = "launch.mouse-controls";

        // What WindowFeed says about a launcher's window.
        public const string WindowOffered = "offered", WindowShown = "shown";

        /// <summary>How far the bar starts, so it shows something is happening before the first stage.</summary>
        public const double StartProgress = 0.05;

        private readonly Func<LaunchPromptInfo?> _prompt;
        private readonly Func<bool> _windowShown;
        private readonly Func<bool> _windowOffered;
        private readonly Func<bool> _mouseControlsOffered;
        private readonly Func<string, bool> _press;

        /// <param name="prompt">The prompt relayed on the loading screen, null for none.</param>
        /// <param name="windowShown">A launcher's window is shown above the loading screen (it has the controller, but for Y).</param>
        /// <param name="windowOffered">A launcher's window may need the player: Y shows it.</param>
        /// <param name="mouseControlsOffered">The hint offers Mouse controls for the game: X takes them, and then goes through the layouts.</param>
        /// <param name="press">Does what an action does, by its ID, once the model has moved its own state.</param>
        public LaunchViewModel(Func<LaunchPromptInfo?> prompt, Func<bool> windowShown, Func<bool> windowOffered, Func<bool> mouseControlsOffered,
            Func<string, bool> press)
        {
            _prompt = prompt;
            _windowShown = windowShown;
            _windowOffered = windowOffered;
            _mouseControlsOffered = mouseControlsOffered;
            _press = press;

            AddFeed(StageFeed, () => Stage);
            AddFeed(ProgressFeed, () => Progress);
            AddFeed(PromptFeed, () => Prompt);
            AddFeed(PromptButtonFeed, () => Prompt != null ? PromptIndex : null);
            AddFeed(WindowFeed, () => _windowShown() ? WindowShown : _windowOffered() ? WindowOffered : null);

            Act(PreviousButton, _ =>
            {
                if (Prompt == null || PromptIndex <= 0) return false;
                PromptIndex--;
                return _press(PreviousButton);
            });
            Act(NextButton, _ =>
            {
                if (Prompt is not { } prompt || PromptIndex >= prompt.Buttons.Count - 1) return false;
                PromptIndex++;
                return _press(NextButton);
            });
            Act(Answer, _ => Prompt is { Native: true } && _press(Answer));
            Act(ShowWindow, _ => (Prompt is { Native: false } || _windowOffered()) && _press(ShowWindow));
            Act(BackToLoading, _ => _windowShown() && _press(BackToLoading));
            Act(MouseControls, _ => _mouseControlsOffered() && _press(MouseControls));
            Act(Cancel, _ => _press(Cancel));
        }

        /// <summary>The stage the launch is at ("Starting", "Waiting for Steam", …).</summary>
        public string Stage { get; private set; } = "";

        /// <summary>How far along the launch is, 0 to 1: it only moves forward.</summary>
        public double Progress { get; private set; }

        public LaunchPromptInfo? Prompt => _prompt();

        /// <summary>The prompt's button picked (A answers with it).</summary>
        public int PromptIndex { get; private set; }

        /// <summary>What has the cursor, by logical ID: the prompt's button picked.</summary>
        public string? FocusId => Prompt != null ? "launch.prompt:" + PromptIndex : null;

        /// <summary>A launch starts: its first stage, the bar a little way along.</summary>
        public void Start(string stage)
        {
            var before = Note();
            Stage = stage;
            Progress = StartProgress;
            Tell(before);
        }

        /// <summary>The launch moved on: the stage it's at now, the bar never going back.</summary>
        public void Advance(string stage, double progress)
        {
            var before = Note();
            Stage = stage;
            Progress = Math.Max(Progress, progress);
            Tell(before);
        }

        /// <summary>Another prompt is relayed: its first button is picked.</summary>
        public void NewPrompt()
        {
            var before = Note();
            PromptIndex = 0;
            Tell(before);
        }

        /// <summary>
        /// The action a press on the loading screen runs, null for none. While a launcher's window is shown above the
        /// loading screen it has the controller: only Y (back to the loading screen) is the loading screen's.
        /// </summary>
        public string? ActionFor(PadButton button)
        {
            bool shown = _windowShown();
            if (shown && button != PadButton.Y) return null;
            var prompt = Prompt;
            return button switch
            {
                PadButton.Left when prompt != null && PromptIndex > 0 => PreviousButton,
                PadButton.Right when prompt != null && PromptIndex < prompt.Buttons.Count - 1 => NextButton,
                PadButton.A when prompt is { Native: false } => ShowWindow,
                PadButton.A when prompt != null => Answer,
                PadButton.Y when shown => BackToLoading,
                PadButton.Y when _windowOffered() => ShowWindow,
                PadButton.X when _mouseControlsOffered() => MouseControls,
                PadButton.B => Cancel,
                _ => null,
            };
        }

        /// <summary>A press on the loading screen: runs what it does. True when it did something.</summary>
        public bool Press(PadButton button) => ActionFor(button) is { } action && Run(action);

        // ── Change notice ───────────────────────────────────────────────

        /// <summary>An action that announces the feeds it changed once it has run (what the view did for it included).</summary>
        private void Act(string id, Func<object?, bool> run) => AddAction(id, arg =>
        {
            var before = Note();
            try { return run(arg); }
            finally { Tell(before); }
        });

        /// <summary>The feeds' values before a change, to compare with after it.</summary>
        internal sealed record Values(string Stage, double Progress, LaunchPromptInfo? Prompt, int? PromptButton, string? Window);

        /// <summary>A change is being noted: a call made inside it is part of it, and announces nothing itself.</summary>
        private bool _noting;

        /// <summary>
        /// The feeds' values before a change; null when nothing listens (so nothing is noted) or when the change is part of
        /// one already being noted. The view calls it before it changes the prompt or the window, and <see cref="Tell"/> after.
        /// </summary>
        internal Values? Note()
        {
            if (!HasFeedListeners || _noting) return null;
            _noting = true;
            return Now();
        }

        private Values Now()
        {
            var prompt = Prompt;
            return new Values(Stage, Progress, prompt, prompt != null ? PromptIndex : null,
                _windowShown() ? WindowShown : _windowOffered() ? WindowOffered : null);
        }

        /// <summary>
        /// Announces each feed whose value differs from <paramref name="before"/>, once, now that the change is made. The
        /// prompt is compared by what it says and its buttons' labels, as the view describes it afresh each time.
        /// </summary>
        internal void Tell(Values? before)
        {
            if (before == null) return;
            _noting = false;
            var now = Now();
            if (before.Stage != now.Stage) Announce(StageFeed);
            if (before.Progress != now.Progress) Announce(ProgressFeed);
            if (!SamePrompt(before.Prompt, now.Prompt)) Announce(PromptFeed);
            if (before.PromptButton != now.PromptButton) Announce(PromptButtonFeed);
            if (before.Window != now.Window) Announce(WindowFeed);
        }

        private static bool SamePrompt(LaunchPromptInfo? a, LaunchPromptInfo? b) =>
            a == null || b == null ? a == b
                : a.Native == b.Native && a.Owner == b.Owner && a.Title == b.Title && a.Text == b.Text && a.Buttons.SequenceEqual(b.Buttons);
    }
}
