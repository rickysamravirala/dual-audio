using DualAudio.Windows.AudioEngine.Sync;
using Xunit;

namespace DualAudio.Windows.AudioEngine.Tests;

public class DriftPiControllerTests
{
    [Fact]
    public void Update_WhenBufferOverfilled_IncreasesRatioAboveOne()
    {
        var c = new DriftPiController(new DriftControllerConfig
        {
            TargetFillMs = 120,
            MinFillMs = 60,
            MaxFillMs = 240,
            MaxRatioDeviation = 0.005,
            MaxSlewPerSecond = 1.0, // allow immediate movement for test
            Kp = 0.0001,
            Ki = 0.0,
        });

        double ratio = c.Update(fillMs: 200, dtSeconds: 0.05);

        Assert.True(ratio > 1.0);
    }

    [Fact]
    public void Update_WhenBufferUnderfilled_DecreasesRatioBelowOne()
    {
        var c = new DriftPiController(new DriftControllerConfig
        {
            TargetFillMs = 120,
            MinFillMs = 60,
            MaxFillMs = 240,
            MaxRatioDeviation = 0.005,
            MaxSlewPerSecond = 1.0,
            Kp = 0.0001,
            Ki = 0.0,
        });

        double ratio = c.Update(fillMs: 70, dtSeconds: 0.05);

        Assert.True(ratio < 1.0);
    }

    [Fact]
    public void Ratio_IsClamped_ToPlusMinusHalfPercent()
    {
        var c = new DriftPiController(new DriftControllerConfig
        {
            TargetFillMs = 120,
            MinFillMs = 60,
            MaxFillMs = 240,
            MaxRatioDeviation = 0.005,
            MaxSlewPerSecond = 10.0, // no slew limiting in this test
            Kp = 0.01,
            Ki = 0.01,
        });

        // Huge overfill should saturate at +0.5%.
        double ratioHigh = 1.0;
        for (int i = 0; i < 100; i++)
            ratioHigh = c.Update(fillMs: 1000, dtSeconds: 0.1);

        Assert.InRange(ratioHigh, 0.995, 1.005);
        Assert.Equal(1.005, ratioHigh, 6);

        // Huge underfill should saturate at -0.5%.
        var c2 = new DriftPiController(new DriftControllerConfig
        {
            TargetFillMs = 120,
            MinFillMs = 60,
            MaxFillMs = 240,
            MaxRatioDeviation = 0.005,
            MaxSlewPerSecond = 10.0,
            Kp = 0.01,
            Ki = 0.01,
        });
        double ratioLow = 1.0;
        for (int i = 0; i < 100; i++)
            ratioLow = c2.Update(fillMs: 0, dtSeconds: 0.1);

        Assert.InRange(ratioLow, 0.995, 1.005);
        Assert.Equal(0.995, ratioLow, 6);
    }

    [Fact]
    public void SlewRate_LimitsHowFastRatioChanges()
    {
        var c = new DriftPiController(new DriftControllerConfig
        {
            TargetFillMs = 120,
            MinFillMs = 60,
            MaxFillMs = 240,
            MaxRatioDeviation = 0.005,
            MaxSlewPerSecond = 0.001, // 0.1% per second
            Kp = 0.01,
            Ki = 0.0,
        });

        double prev = 1.0;
        double ratio = c.Update(fillMs: 240, dtSeconds: 0.05); // 50ms => max delta 0.00005
        double delta = Math.Abs(ratio - prev);

        Assert.True(delta <= 0.00005 + 1e-9);
        Assert.True(delta > 0);
    }

    [Fact]
    public void Reset_ClearsIntegralAndRestoresRatio()
    {
        var c = new DriftPiController(new DriftControllerConfig
        {
            TargetFillMs = 120,
            MinFillMs = 60,
            MaxFillMs = 240,
            MaxSlewPerSecond = 10.0,
            Kp = 0.001,
            Ki = 0.001,
        });

        for (int i = 0; i < 20; i++) c.Update(240, 0.1);
        Assert.NotEqual(0, c.Integral);

        c.Reset();
        Assert.Equal(0, c.Integral);
        Assert.Equal(1.0, c.LastRatio);
    }
}
