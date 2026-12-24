using System;
using System.Threading;
using Scarlett.Models;
using Scarlett.Services.Power;

namespace Scarlett.Services
{
    /// <summary>
    /// Has AMD Software's background (<see cref="AmdSoftware"/>) running before the player needs it, where the driver
    /// can't do without it: a device with AMD Software from the Microsoft Store (the Legion Go 2) whose driver can't say
    /// whether it has RSR. Looked at a while after Scarlett starts, after the screen comes on and when a
    /// game's preset asked for a change; again every 30 seconds only while a game is loading and the start waits for it
    /// (<see cref="AmdSoftwareRules.Next"/>). One start each time the screen comes on, at most every 10 minutes
    /// otherwise (AmdGraphics.StartIfNeeded). A device with AMD's
    /// desktop install (the ROG Ally) isn't touched: nothing here is hooked up there.
    /// </summary>
    internal static class AmdSoftwareStart
    {
        private static readonly object Gate = new();
        private static Timer? _look;
        private static Func<bool> _launching = () => false;
        private static bool _pending;
        private static DateTime _due = DateTime.MinValue;
        private static string? _game;
        private static DateTime _gameChangedAt = DateTime.MinValue;

        /// <summary><paramref name="launching"/>: a game is on its way (asked on a worker thread).</summary>
        public static void Start(Func<bool> launching)
        {
            if (DeviceProfile.IsLivingRoom || SafeStart.Active || !AmdSoftware.StoreInstall) return;
            lock (Gate)
            {
                _launching = launching;
                if (_look != null) return;
                _look = new Timer(_ => Look(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            }
            _game = PowerService.ForegroundGame?.Key;
            PowerService.Changed += OnPowerChanged;
            OverlayService.DisplayChanged += OnDisplay;
            Ask(AmdSoftwareRules.First);
        }

        /// <summary>
        /// Start it when a game isn't loading, for a change a game's preset asked for. False when this isn't at work here:
        /// the caller starts it itself.
        /// </summary>
        public static bool Ask() => Ask(AmdSoftwareRules.Again);

        private static bool Ask(TimeSpan after)
        {
            lock (Gate)
            {
                if (_look == null) return false;
                // A look already on its way isn't put off by another change turned down.
                bool sooner = _pending && _due > DateTime.UtcNow && _due <= DateTime.UtcNow + after;
                _pending = true;
                if (!sooner) LookAfter(after);
                return true;
            }
        }

        /// <summary>Under <see cref="Gate"/>.</summary>
        private static void LookAfter(TimeSpan after)
        {
            _due = DateTime.UtcNow + after;
            _look?.Change(after, Timeout.InfiniteTimeSpan);
        }

        private static void OnDisplay(bool on)
        {
            AmdGraphics.OnDisplay(on);
            if (on) Ask(AmdSoftwareRules.First);
        }

        private static void OnPowerChanged()
        {
            string? game = PowerService.ForegroundGame?.Key;
            lock (Gate)
            {
                if (game == _game) return;
                _game = game;
                _gameChangedAt = DateTime.UtcNow;
                if (_pending && game == null) LookAfter(AmdSoftwareRules.First);
            }
        }

        private static void Look()
        {
            try
            {
                bool launching = _launching();
                bool change = AmdGraphics.ChangeWaiting;
                lock (Gate)
                {
                    if (!_pending) return;
                    var step = AmdSoftwareRules.Next(change, launching, _game != null, DateTime.UtcNow - _gameChangedAt);
                    if (step == AmdStartStep.LookAgain) LookAfter(AmdSoftwareRules.Again);
                    if (step != AmdStartStep.Start) return;
                    _pending = false;
                }
                AmdGraphics.StartIfNeeded();
            }
            catch (Exception ex) { DebugLogger.Log($"[AMD] starting AMD Software ahead: {ex.Message}"); }
        }
    }
}
