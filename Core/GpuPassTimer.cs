using System;
using System.Runtime.InteropServices;
using Vortice.Direct3D11;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

internal sealed class GpuPassTimer : IDisposable
{
    [StructLayout(LayoutKind.Sequential, Size = 16)]
    private struct TimestampDisjoint
    {
        public ulong Frequency;
        public int Disjoint;
    }

    private ID3D11Query? _frequency, _start, _end;
    private bool _pending, _recording, _disabled;
    private long _nextSample;
    internal double LastMs { get; private set; } = double.NaN;

    internal void Begin(ID3D11Device device, ID3D11DeviceContext context)
    {
        if (_disabled) return;
        try
        {
            if (_pending)
            {
                const AsyncGetDataFlags noFlush = (AsyncGetDataFlags)1;
                if (!context.GetData(_frequency!, noFlush, out TimestampDisjoint data) ||
                    !context.GetData(_start!, noFlush, out ulong start) ||
                    !context.GetData(_end!, noFlush, out ulong end)) return;
                _pending = false;
                if (data.Disjoint == 0 && data.Frequency > 0 && end >= start)
                    LastMs = 1000.0 * (end - start) / data.Frequency;
            }
            long now = Environment.TickCount64;
            if (now < _nextSample) return;
            _frequency ??= device.CreateQuery(new QueryDescription(QueryType.TimestampDisjoint, QueryFlags.None));
            _start ??= device.CreateQuery(new QueryDescription(QueryType.Timestamp, QueryFlags.None));
            _end ??= device.CreateQuery(new QueryDescription(QueryType.Timestamp, QueryFlags.None));
            context.Begin(_frequency);
            context.End(_start);
            _recording = true;
            _nextSample = now + 250;
        }
        catch { _disabled = true; _recording = false; }
    }

    internal void End(ID3D11DeviceContext context)
    {
        if (!_recording) return;
        _recording = false;
        try
        {
            context.End(_end!);
            context.End(_frequency!);
            _pending = true;
        }
        catch { _disabled = true; }
    }

    public void Dispose()
    {
        _frequency?.Dispose(); _frequency = null;
        _start?.Dispose(); _start = null;
        _end?.Dispose(); _end = null;
        _pending = _recording = _disabled = false;
        _nextSample = 0;
        LastMs = double.NaN;
    }
}
