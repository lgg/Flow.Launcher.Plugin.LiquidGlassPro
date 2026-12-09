using System.Diagnostics.Tracing;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

// Opt-in via ETW. The caller checks IsEnabled before constructing a payload;
// no pixel content, window titles, launcher search text, or HWNDs are emitted.
[EventSource(Name = "FlowLauncher-LiquidGlassPro")]
internal sealed class FrameTelemetry : EventSource
{
    internal static readonly FrameTelemetry Log = new();
    private FrameTelemetry() { }
    [Event(1, Level = EventLevel.Informational)]
    public void SourceAccepted(long frameId, long qpc, long unchanged) => WriteEvent(1, frameId, qpc, unchanged);
    [Event(2, Level = EventLevel.Informational)]
    public void OpticalSubmitted(long frameId, long qpc, long asynchronous) => WriteEvent(2, frameId, qpc, asynchronous);
    [Event(3, Level = EventLevel.Informational)]
    public void WpfSubmitted(long frameId, long qpc, long submissionId) => WriteEvent(3, frameId, qpc, submissionId);
    [Event(4, Level = EventLevel.Informational)]
    public void StageCompleted(long stage, long qpc, string mode) => WriteEvent(4, stage, qpc, mode);
}
