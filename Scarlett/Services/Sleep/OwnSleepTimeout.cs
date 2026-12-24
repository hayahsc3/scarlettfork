using System;
using System.Threading;

namespace Scarlett.Services.Sleep
{
    /// <summary>What the power plans hold from Scarlett: the on-battery hibernate timeout and, when set, the plugged-in one (seconds).</summary>
    internal sealed record HibernateTimes(int Dc, int? Ac);

    /// <summary>
    /// A sleep Scarlett started, whose own hibernate timeout is in force: under way from the moment it is planned until
    /// the flow is over, then held until someone uses the device. A wake nobody asked for (the charger plugged in, Windows
    /// waking by itself) is followed by Windows sleeping again, and that sleep must hibernate like the one before it.
    /// <see cref="Hibernation"/> writes the plans; this only says whose timeout they should hold. No Windows calls, so
    /// it can be tested. Any thread.
    /// </summary>
    internal sealed class OwnSleepTimeout
    {
        /// <summary>
        /// What <see cref="FlowOver"/> found: nothing to do (no sleep was under way, or its end was seen elsewhere), its
        /// timeout goes now because it never slept, or because someone is back already, or it stays until someone is.
        /// </summary>
        internal enum Over { Nothing, NeverSlept, UserBack, Held }

        private const int None = 0, UnderWay = 1, Held = 2;

        // Changed under the gate only.
        private readonly object _gate = new();
        private int _state;
        // Held: when the device went to sleep (a Stopwatch timestamp); else 0.
        private long _heldSince;
        // 1 when the sleep Scarlett started last began on battery: its timeout then counts plugged in too.
        private int _onBattery;

        /// <summary>A sleep of Scarlett's is under way, or held: the plans are its own.</summary>
        public bool InForce => Volatile.Read(ref _state) != None;

        /// <summary>Scarlett is about to put the device to sleep. A sleep still held from before is replaced by this one.</summary>
        public void Begin()
        {
            lock (_gate)
            {
                Volatile.Write(ref _state, UnderWay);
                Interlocked.Exchange(ref _heldSince, 0);
            }
        }

        /// <summary>
        /// The sleep flow is over. <paramref name="sleptAt"/>: when the device went to sleep, 0 when it never did: then, or
        /// with the setting not in use (<paramref name="enabled"/>), the timeout goes at once. After a real sleep it goes when
        /// there was input since (<paramref name="inputSince"/>: the press that woke it).
        /// </summary>
        public Over FlowOver(long sleptAt, Func<bool> enabled, Func<long, bool> inputSince)
        {
            lock (_gate)
            {
                if (Volatile.Read(ref _state) != UnderWay) return Over.Nothing;
                if (sleptAt == 0 || !enabled())
                {
                    Volatile.Write(ref _state, None);
                    return Over.NeverSlept;
                }
                Volatile.Write(ref _state, Held);
                Interlocked.Exchange(ref _heldSince, sleptAt);
            }
            if (!inputSince(sleptAt)) return Over.Held;
            return UserBack() ? Over.UserBack : Over.Nothing;
        }

        /// <summary>Someone is using the device again: true when a held sleep ended with it.</summary>
        public bool UserBack()
        {
            lock (_gate)
            {
                if (Volatile.Read(ref _state) != Held) return false;
                Volatile.Write(ref _state, None);
                Interlocked.Exchange(ref _heldSince, 0);
                return true;
            }
        }

        /// <summary>A held sleep ends with the first input after the device went to sleep: true when it did now.</summary>
        public bool CheckHeld(Func<long, bool> inputSince)
        {
            long since = Interlocked.Read(ref _heldSince);
            return since != 0 && inputSince(since) && UserBack();
        }

        /// <summary>The setting is off: nothing of a sleep Scarlett started is kept.</summary>
        public void Clear()
        {
            lock (_gate)
            {
                Volatile.Write(ref _state, None);
                Interlocked.Exchange(ref _heldSince, 0);
            }
        }

        /// <summary>
        /// One look at the plans (Hibernation.Refresh): what they should hold now, and from which plan. Null in
        /// <c>Want</c>: nothing is to be written, because a sleep's own timeout must stay as it is (<c>LeaveAlone</c>), or
        /// because there is no plan. The order counts: whether the plans are left alone is settled first, then "sleep"
        /// (<paramref name="why"/>, the moment it begins) remembers <paramref name="onBattery"/> for that sleep, then
        /// <paramref name="plan"/> is asked.
        /// </summary>
        public (bool LeaveAlone, HibernatePlan Plan, HibernateTimes? Want) Look(string? why, bool onBattery, Func<HibernatePlan?> plan)
        {
            bool own = InForce;
            // A beat that gets through while the device sleeps, or the look back after a wake while the sleep is
            // held, must not touch that sleep's timeout: Windows may sleep again with it.
            if (own && why is null or "wake") return (true, default, null);
            // Whether the sleep began on battery: then its timeout counts plugged in too, should the charger come.
            if (why == "sleep") Volatile.Write(ref _onBattery, onBattery ? 1 : 0);
            if (plan() is not { } p) return (false, default, null);
            return (false, p, own
                ? new HibernateTimes(p.OwnSleepSeconds, HibernatePlanner.OwnSleepPluggedInSeconds(p, Volatile.Read(ref _onBattery) == 1))
                : new HibernateTimes(p.TimeoutSeconds, null));
        }
    }
}
