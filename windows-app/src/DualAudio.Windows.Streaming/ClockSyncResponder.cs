using DualAudio.Windows.Interop;

namespace DualAudio.Windows.Streaming;

/// <summary>
/// Clock-sync responder: turns a ClockPing into a ClockPong by anchoring the
/// receiver timestamps to the local monotonic (QPC) and wall (unix ms) clocks.
/// </summary>
public static class ClockSyncResponder
{
    public static ClockPong Respond(ClockPing ping)
    {
        ulong nowMonoUs = GetMonoMicrosNow();
        ulong nowUnixMs = Environment.TickCount64;

        var pong = new DualAudio.Protocol.V1.ClockPong
        {
            Seq = ping.Seq,
            T1SenderUnixMs = ping.T1SenderUnixMs,
            T1SenderMonoUs = ping.T1SenderMonoUs,
            T2ReceiverUnixMs = nowUnixMs,
            T2ReceiverMonoUs = nowMonoUs,
            T3ReceiverUnixMs = nowUnixMs,
            T3ReceiverMonoUs = nowMonoUs,
        };
        return pong;
    }

    /// <summary>
    /// Computes the receiver-side offset estimate from a ping (t1) and pong (t2,t3)
    /// plus the receiver's own receive time of the pong (t4).
    /// offset_us = ((t2 - t1) + (t3 - t4)) / 2 ; rtt_us = (t4 - t1) - (t3 - t2).
    /// </summary>
    public static double EstimateOffsetUs(ClockPing ping, ClockPong pong, ulong t4MonoUs)
    {
        // t4 is the receiver's wall-clock receive time of the pong; we approximate
        // using the current monotonic time for the receiver.
        ulong t4 = t4MonoUs; // caller should pass the receiver's t4.
        double t1 = ping.T1SenderMonoUs;
        double t2 = pong.T2ReceiverMonoUs;
        double t3 = pong.T3ReceiverMonoUs;
        double offsetUs = ((t2 - t1) + (t3 - t4)) / 2.0;
        return offsetUs;
    }

    public static double EstimateRttUs(ClockPing ping, ClockPong pong, ulong t4MonoUs)
    {
        double t1 = ping.T1SenderMonoUs;
        double t4 = t4MonoUs;
        double t3 = pong.T3ReceiverMonoUs;
        double t2 = pong.T2ReceiverMonoUs;
        return (t4 - t1) - (t3 - t2);
    }

    private static ulong GetMonoMicrosNow()
    {
        long ticks = QpcClock.NowTicks();
        double seconds = QpcClock.TicksToSeconds(ticks);
        return (ulong)(seconds * 1_000_000.0);
    }
}
