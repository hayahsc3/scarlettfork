using System;

namespace Scarlett.Services
{
    /// <summary>
    /// A drag along a slider whose row only knows steps (Adjust ±1): as many steps as bring it nearest to the pointer. The
    /// size of a step is learned on the way, so a pointer resting between two steps doesn't push the value to and fro.
    /// </summary>
    internal sealed class SliderDrag
    {
        private const int MostSteps = 300;
        private double _step;

        /// <returns>True when the value changed.</returns>
        internal bool To(double target, Func<double> fraction, Action<int> adjust)
        {
            target = Math.Clamp(target, 0, 1);
            double now = fraction();
            bool changed = false;
            for (int i = 0; i < MostSteps; i++)
            {
                double off = target - now;
                if (Math.Abs(off) < 0.0001 || Math.Abs(off) <= _step / 2 + 0.0001) break;
                adjust(Math.Sign(off));
                double next = fraction();
                if (next == now) break; // at its end, or held back
                _step = Math.Abs(next - now);
                now = next;
                changed = true;
            }
            return changed;
        }
    }
}
