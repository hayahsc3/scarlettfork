using System;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The sliders' levels on their way out to the screen and Windows, off the UI thread: Windows' volume call takes
    /// several ms, on every press. One level goes out at a time, always the one set last: a level set while another is
    /// going out waits, and replaces one that waits already, so the last one set is the last one out. A send that fails
    /// is let go and the next goes on. Free of XAML and Windows, so it is tested; GameMenuSurface.Levels sends with it.
    /// </summary>
    internal sealed class LevelSends
    {
        private readonly object _gate = new();
        private readonly Action<LevelSlider, int> _send;
        private readonly Action<Action> _run;
        // By LevelSlider: the level waiting (null: none), and how many have gone out.
        private readonly int?[] _waiting = new int?[2];
        private readonly int[] _sent = new int[2];
        private LevelSlider? _sending;
        private bool _running;

        /// <param name="send">Sends one level, and returns once it is there.</param>
        /// <param name="run">Runs the sending off the calling thread; null for the thread pool (the tests run it themselves).</param>
        public LevelSends(Action<LevelSlider, int> send, Action<Action>? run = null)
        {
            _send = send;
            _run = run ?? (work => _ = Task.Run(work));
        }

        /// <summary>This level is the one to send now, in place of one still waiting for the same slider.</summary>
        public void Set(LevelSlider slider, int level)
        {
            lock (_gate)
            {
                _waiting[(int)slider] = level;
                if (_running) return; // the sending under way takes it
                _running = true;
            }
            _run(SendAll);
        }

        private void SendAll()
        {
            while (true)
            {
                LevelSlider slider;
                int level;
                lock (_gate)
                {
                    int which = Array.FindIndex(_waiting, w => w != null);
                    if (which < 0)
                    {
                        _running = false;
                        Monitor.PulseAll(_gate);
                        return;
                    }
                    slider = (LevelSlider)which;
                    level = _waiting[which]!.Value;
                    _waiting[which] = null;
                    _sending = slider;
                }
                try { _send(slider, level); }
                catch { } // the next state read shows what the level really is
                lock (_gate)
                {
                    _sending = null;
                    _sent[(int)slider]++;
                }
            }
        }

        /// <summary>How many levels have gone out for each slider: taken as a read of the levels begins, for <see cref="Changed"/>.</summary>
        public (int Brightness, int Volume) Mark()
        {
            lock (_gate) return (_sent[(int)LevelSlider.Brightness], _sent[(int)LevelSlider.Volume]);
        }

        /// <summary>
        /// A read of the levels that began at <paramref name="mark"/> may have this slider's from before a level set here:
        /// one is still on its way, or arrived since the read began.
        /// </summary>
        public bool Changed(LevelSlider slider, (int Brightness, int Volume) mark)
        {
            lock (_gate)
                return _waiting[(int)slider] != null || _sending == slider
                    || _sent[(int)slider] != (slider == LevelSlider.Brightness ? mark.Brightness : mark.Volume);
        }

        /// <summary>Waits until every level set has gone out, at most this long (Scarlett is closing). False when one still hasn't.</summary>
        public bool Finish(TimeSpan atMost)
        {
            long until = Environment.TickCount64 + (long)atMost.TotalMilliseconds;
            lock (_gate)
            {
                while (_running)
                {
                    long left = until - Environment.TickCount64;
                    if (left <= 0) return false;
                    Monitor.Wait(_gate, (int)left);
                }
                return true;
            }
        }
    }
}
