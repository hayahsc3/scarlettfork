using Scarlett.Services.Sleep;
using System;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The model of Enhanced sleep's setup guide (the card over Settings, EnhancedSleepGuideCard): the lines it shows
    /// (<see cref="EnhancedSleepGuide.Build"/>), what A does, and what the card remembers between readings (the last
    /// setup's result, whether the sign-out step was shown). The readings themselves, the timer and the drawing are the
    /// card's.
    /// </summary>
    internal sealed class EnhancedSleepGuideViewModel : SurfaceModel
    {
        // Data feeds
        public const string LinesFeed = "sleepguide.lines", AFeed = "sleepguide.a", FailureFeed = "sleepguide.failure";

        // Actions
        public const string Primary = "sleepguide.primary", Close = "sleepguide.close";

        // What a press asks the card for (the press callback's IDs).
        public const string RunSetup = "sleepguide.run-setup";

        private readonly Func<string, bool> _press;
        private PowerButtonAccessState _access = PowerButtonAccessState.NeedsSetup;
        private PowerButtonDaemonState _daemon;
        private bool _running, _signOutSeen;
        private PowerButtonAccessResult? _lastResult;

        /// <param name="press">Does what an action asks for, by its ID (<see cref="RunSetup"/>, <see cref="Close"/>): true when it did something.</param>
        public EnhancedSleepGuideViewModel(Func<string, bool> press)
        {
            _press = press;
            View = Build();

            AddFeed(LinesFeed, () => View.Lines);
            AddFeed(AFeed, () => View.A);
            AddFeed(FailureFeed, () => View.SetupFailure);

            AddAction(Primary, _ => View.A switch
            {
                EnhancedSleepGuideA.RunSetup => _press(RunSetup),
                EnhancedSleepGuideA.Close => _press(Close),
                _ => false,
            });
            AddAction(Close, _ => _press(Close));
        }

        /// <summary>What the guide shows now.</summary>
        public EnhancedSleepGuideView View { get; private set; }

        /// <summary>The guide opens: nothing from an earlier time it was open carries over.</summary>
        public void Reset()
        {
            _lastResult = null;
            _signOutSeen = false;
        }

        /// <summary>A fresh reading of where things stand. True when what the guide shows changed.</summary>
        public bool Update(PowerButtonAccessState access, PowerButtonDaemonState daemon, bool setupRunning)
        {
            _access = access;
            _daemon = daemon;
            _running = setupRunning;
            if (access == PowerButtonAccessState.NeedsSignOut) _signOutSeen = true;
            return Refresh();
        }

        /// <summary>A setup started from the guide: an earlier one's result no longer counts.</summary>
        public bool SetupStarted()
        {
            _lastResult = null;
            _running = true;
            return Refresh();
        }

        /// <summary>The setup ended, with <paramref name="state"/> as it read then.</summary>
        public bool SetupFinished(PowerButtonAccessResult result, PowerButtonAccessState state)
        {
            _lastResult = result;
            _running = false;
            _access = state;
            if (state == PowerButtonAccessState.NeedsSignOut) _signOutSeen = true;
            return Refresh();
        }

        private bool Refresh()
        {
            var view = Build();
            bool changed = view.A != View.A || view.SetupFailure != View.SetupFailure || view.ButtonFailed != View.ButtonFailed
                || !System.Linq.Enumerable.SequenceEqual(view.Lines, View.Lines);
            View = view;
            if (changed && HasFeedListeners)
            {
                Announce(LinesFeed);
                Announce(AFeed);
                Announce(FailureFeed);
            }
            return changed;
        }

        private EnhancedSleepGuideView Build() => EnhancedSleepGuide.Build(_access, _daemon, _running, _lastResult, _signOutSeen);
    }
}
