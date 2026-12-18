using WSGM.Input;
using CanonicalButtons = LibHandheld.Contracts.CanonicalButtons;
using CanonicalControllerSample = LibHandheld.Contracts.CanonicalControllerSample;
using MotionSample = LibHandheld.Contracts.MotionSample;

namespace WSGM.Tests.Input;

public sealed class ExternalControllerSampleTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    public void CarriesOnlyForeignPadsWithoutXInput(bool xinputNative, bool ownDevice, bool expected)
    {
        Assert.Equal(expected, ExternalControllerSample.Bridges(xinputNative, ownDevice));
    }

    [Fact]
    public void ConvertsSdlAxesToTheCanonicalRangeWithUpPositive()
    {
        Assert.Equal(1f, ExternalControllerSample.Stick(short.MaxValue, false));
        Assert.Equal(-1f, ExternalControllerSample.Stick(short.MinValue, false));
        Assert.Equal(-1f, ExternalControllerSample.Stick(short.MaxValue, true));
        Assert.Equal(0f, ExternalControllerSample.Stick(0, true));
        Assert.Equal(1f, ExternalControllerSample.Trigger(short.MaxValue));
        Assert.Equal(0f, ExternalControllerSample.Trigger(-5));
    }

    [Fact]
    public void JoinsButtonsAndTakesEachStickWholeFromWhicheverIsFurtherFromRest()
    {
        var motion = new MotionSample { GyroX = 3f, HasGyro = true };
        var physical = new CanonicalControllerSample
        {
            Timestamp = Now,
            Buttons = CanonicalButtons.A,
            LeftStickX = 0.2f,
            LeftStickY = 0.1f,
            RightStickX = 0.9f,
            LeftTrigger = 0.5f,
            LeftPadX = 0.4f,
            Motion = motion
        };
        var external = new CanonicalControllerSample
        {
            Timestamp = Now.AddMilliseconds(4),
            Buttons = CanonicalButtons.B,
            LeftStickX = -0.1f,
            LeftStickY = -0.8f,
            RightStickY = 0.3f,
            RightTrigger = 1f
        };

        var merged = ExternalControllerSample.Merge(physical, external);

        Assert.Equal(CanonicalButtons.A | CanonicalButtons.B, merged.Buttons);
        Assert.Equal((-0.1f, -0.8f), (merged.LeftStickX, merged.LeftStickY));
        Assert.Equal((0.9f, 0f), (merged.RightStickX, merged.RightStickY));
        Assert.Equal((0.5f, 1f), (merged.LeftTrigger, merged.RightTrigger));
        Assert.Equal(0.4f, merged.LeftPadX);
        Assert.Equal(motion, merged.Motion);
        Assert.Equal(external.Timestamp, merged.Timestamp);
    }

    [Fact]
    public void ARestingExternalPadLeavesTheHandheldUnchanged()
    {
        var physical = new CanonicalControllerSample
        {
            Timestamp = Now,
            Buttons = CanonicalButtons.Y,
            RightStickX = -0.6f,
            RightTrigger = 0.25f
        };

        var merged = ExternalControllerSample.Merge(physical, CanonicalControllerSample.Neutral(Now));

        Assert.Equal(physical, merged);
    }
}
