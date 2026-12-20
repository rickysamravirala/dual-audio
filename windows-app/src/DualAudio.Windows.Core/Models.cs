namespace DualAudio.Windows.Core;

public enum EndpointRole
{
    CaptureLoopback,
    RenderA,
    RenderB,
}

public sealed record EndpointRuntimeState(
    EndpointId EndpointId,
    EndpointRole Role,
    int TargetBufferMs,
    int MinBufferMs,
    int MaxBufferMs);

public readonly record struct DriftSnapshot(
    double PpmError,
    double Ratio,
    double FillMilliseconds,
    long QueueDepthFrames,
    long Underruns,
    long Overruns);

public readonly record struct RenderTelemetry(
    long Xruns,
    long Underruns,
    long Overruns,
    double DriftPpm,
    double QueueDepthMs,
    double RenderJitterMs,
    double LastRenderDurationMs);
