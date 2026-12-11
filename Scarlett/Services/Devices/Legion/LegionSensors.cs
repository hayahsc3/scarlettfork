using Scarlett.Services.Power;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// The readings Lenovo's firmware gives, experimental: the APU's temperature (feature 0x05040000, read on a Go 2 and by
    /// GoPilot on a Go S), shown as the CPU's (one chip), and the fan's speed (0x04030001) where it is known to give one, the
    /// Go S and the Go 2
    /// (<see cref="LegionModel.FanSpeedReadable"/>). The Command Center widget asks every second, from its own thread, so
    /// reading never waits: the properties give the last readings and start a fresh read on the firmware queue at most
    /// every 2 seconds, through the helper (the firmware refuses Scarlett itself). Null while there is no reading.
    /// </summary>
    internal sealed class LegionSensors : ISensorReadings
    {
        private static readonly TimeSpan Every = TimeSpan.FromSeconds(2);

        private readonly LegionModel _model;
        private int? _apu, _fan;
        private DateTime _readAt = DateTime.MinValue;
        private int _reading;

        internal LegionSensors(LegionModel model) => _model = model;

        public int? CpuTemperature { get { Refresh(); return _apu; } }
        public int? GpuTemperature => null;
        public int? FanRpm { get { Refresh(); return _fan; } }

        private void Refresh()
        {
            if (!LegionLink.Ready || LegionLink.Kind == LegionLinkKind.Preview) { _apu = _fan = null; return; }
            if (DateTime.UtcNow - _readAt < Every || Interlocked.Exchange(ref _reading, 1) != 0) return;
            _readAt = DateTime.UtcNow;
            LegionLink.Queue(() =>
            {
                try
                {
                    var values = LegionHelperProtocol.Values(LegionLink.Call("sensors"));
                    _apu = LegionSensorValues.Temperature(LegionHelperProtocol.Number(values, "apu"));
                    _fan = _model.FanSpeedReadable ? LegionSensorValues.FanRpm(LegionHelperProtocol.Number(values, "fan")) : null;
                }
                finally { Volatile.Write(ref _reading, 0); }
            });
        }
    }
}
