using DualAudio.Windows.DeviceManager;
using Xunit;

namespace DualAudio.Windows.DeviceManager.Tests;

public class SelectionRulesTests
{
    [Theory]
    [InlineData("cap", "cap", false)]
    [InlineData("CAP", "cap", false)]
    [InlineData("cap", "render-a", true)]
    [InlineData("", "render-a", true)]
    [InlineData(null, "render-a", true)]
    [InlineData("cap", null, true)]
    public void LoopbackGuard_MatchesExpected(string? captureId, string? renderId, bool expected)
    {
        Assert.Equal(expected, AudioEndpointSelectionRules.IsLoopbackSafe(captureId, renderId));
    }

    [Fact]
    public void OffsetMapping_PositiveOffsetDelaysEndpoint()
    {
        // A at 0, B at +180 => delay A by 0, delay B by 180
        var (a, b) = AudioEndpointSelectionRules.ComputeDelayMilliseconds(0, 180);
        Assert.Equal(0, a);
        Assert.Equal(180, b);
    }

    [Fact]
    public void OffsetMapping_NegativeOffsetDelaysOtherEndpoint()
    {
        // A at -100, B at 0 => delay A by 0, delay B by 100 (equivalent alignment)
        var (a, b) = AudioEndpointSelectionRules.ComputeDelayMilliseconds(-100, 0);
        Assert.Equal(0, a);
        Assert.Equal(100, b);
    }

    [Fact]
    public void OffsetMapping_BothPositive_ShiftsBaselineToZero()
    {
        var (a, b) = AudioEndpointSelectionRules.ComputeDelayMilliseconds(100, 250);
        Assert.Equal(0, a);
        Assert.Equal(150, b);
    }

    [Fact]
    public void OffsetMapping_ClampsToRange()
    {
        var (a, b) = AudioEndpointSelectionRules.ComputeDelayMilliseconds(-999, 999);
        Assert.Equal(0, a);
        Assert.Equal(1000, b); // -500..500 => 1000ms span max
    }

    [Fact]
    public void WiredSuggestion_DelaysWiredWhenOtherIsBluetooth()
    {
        int suggested = AudioEndpointSelectionRules.SuggestOffsetForWiredWhenOtherIsBluetooth(TransportKind.Usb, TransportKind.Bluetooth, 0);
        Assert.Equal(180, suggested);
    }

    [Fact]
    public void WiredSuggestion_DoesNotOverrideNonZeroUserOffset()
    {
        int suggested = AudioEndpointSelectionRules.SuggestOffsetForWiredWhenOtherIsBluetooth(TransportKind.Usb, TransportKind.Bluetooth, 220);
        Assert.Equal(220, suggested);
    }
}
