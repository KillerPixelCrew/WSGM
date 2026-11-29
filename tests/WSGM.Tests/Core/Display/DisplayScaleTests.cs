using WSGM.Core;

namespace WSGM.Tests.Core;

public sealed class DisplayScaleTests
{
    [Theory]
    [InlineData(100u, 150u, 150u)] // desktop already ran 100% → panel's recommended
    [InlineData(175u, 150u, 175u)] // live desktop scaling beats recommended
    [InlineData(100u, 100u, 100u)] // nothing known → no upscale
    [InlineData(50u, 75u, 100u)] // never below 100%
    public void WithoutASavedScaleTheUiUsesTheLargerOfTheCurrentAndRecommendedPanelScale(
        uint current, uint recommended, uint expected)
    {
        Assert.Equal(expected, DisplayScale.PickUiScalePercent(current, recommended));
    }

    [Theory]
    [InlineData(@"\\.\display1", 150u)]
    [InlineData(@"\\.\DISPLAY2", 100u)]
    [InlineData(@"\\.\DISPLAY3", null)]
    [InlineData(@"\\.\DISPLAY4", null)]
    public void TheUiOnlyUsesTheCoveredDisplaysValidSavedScale(string deviceName, uint? expected)
    {
        var config = new AppConfig
        {
            SavedDisplayScaleEntries =
            [
                new DisplayScaleEntry { DeviceName = @"\\.\DISPLAY1", Percent = 150 },
                new DisplayScaleEntry { DeviceName = @"\\.\DISPLAY2", Percent = 100 },
                new DisplayScaleEntry { DeviceName = @"\\.\DISPLAY3", Percent = 900 }
            ]
        };

        Assert.Equal(expected, DisplayScale.SavedUiScalePercent(config, deviceName));
    }

    [Fact]
    public void ANewDockDisplayIsNotLoweredWhileAnotherDisplaysRecoverySnapshotSurvives()
    {
        Assert.False(DisplayScale.ShouldLowerDisplay(
            false,
            [new DisplayScaleEntry { DeviceName = @"\\.\DISPLAY1", Percent = 150 }],
            @"\\.\DISPLAY2"));
    }

    [Fact]
    public void ADisplayAlreadyOwnedByTheRecoverySnapshotCanBeLoweredAgain()
    {
        Assert.True(DisplayScale.ShouldLowerDisplay(
            false,
            [new DisplayScaleEntry { DeviceName = @"\\.\DISPLAY1", Percent = 150 }],
            @"\\.\display1"));
    }

    [Fact]
    public void AFreshCaptureCanLowerEveryIdentifiedDisplay()
    {
        Assert.True(DisplayScale.ShouldLowerDisplay(
            true,
            [],
            @"\\.\DISPLAY2"));
    }
}
