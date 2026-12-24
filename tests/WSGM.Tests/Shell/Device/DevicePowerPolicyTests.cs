using WSGM.Device.Sdk.Capabilities;
using WSGM.Shell;
using WSGM.Tests.Builders;

namespace WSGM.Tests.Shell;

public sealed class DevicePowerPolicyTests
{
    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)]
    public void ASavedScenarioIsLeftToTheOneScenarioEveryPresetAndLimitWriteSelects(
        bool presetAssigned, bool limitHeld, bool owned)
    {
        // The Atlas 8: every preset runs in Manual and any limit write selects it, so restoring a saved
        // Quiet after a preset or slider change replaced the limits with Quiet's 30/65 W (#310).
        var views = Views("manual", "manual", "manual");

        Assert.Equal(owned, DevicePowerPolicy.LimitsOwnScenario(Scenario(views), views, presetAssigned, limitHeld));
    }

    [Fact]
    public void AHeldLimitLeavesTheSavedScenarioWherePresetsChooseTheirOwn()
    {
        var views = Views("eco", "green", "sport");

        Assert.False(DevicePowerPolicy.LimitsOwnScenario(Scenario(views), views, false, true));
        Assert.True(DevicePowerPolicy.LimitsOwnScenario(Scenario(views), views, true, false));
    }

    [Fact]
    public void FirmwareFanModesAndOtherControlsAreAlwaysRestored()
    {
        var views = Views("manual", "manual", "manual");
        var fan = Scenario(views) with
        {
            Descriptor = Scenario(views).Descriptor with
            {
                Display = new CapabilityDisplay { Key = DisplayKey.FirmwareFanMode }
            }
        };

        Assert.False(DevicePowerPolicy.LimitsOwnScenario(fan, views, true, true));
        Assert.False(DevicePowerPolicy.LimitsOwnScenario(views[0], views, true, true));
    }

    private static DeviceCapabilityView Scenario(DeviceCapabilityView[] views)
    {
        return views.Single(view => view.Descriptor.Role == CapabilityRole.ScenarioMode);
    }

    private static DeviceCapabilityView[] Views(params string[] scenarios)
    {
        var sustained = DevicePowerPresetRig.View(CapabilityRole.PowerSustainedLimit, 17);
        DevicePowerPreset[] presets =
        [
            DevicePowerPresetRig.Battery with { ScenarioOnAc = scenarios[0], ScenarioOnDc = scenarios[0] },
            DevicePowerPresetRig.Balanced with { ScenarioOnAc = scenarios[1], ScenarioOnDc = scenarios[1] },
            DevicePowerPresetRig.Extreme with { ScenarioOnAc = scenarios[2], ScenarioOnDc = scenarios[2] }
        ];
        var scenario = DevicePowerPresetRig.View(CapabilityRole.ScenarioMode, 0);
        return
        [
            sustained with { Descriptor = sustained.Descriptor with { PowerPresets = presets } },
            scenario with
            {
                Descriptor = scenario.Descriptor with
                {
                    ValueKind = CapabilityValueKind.Choice,
                    Display = new CapabilityDisplay { Key = DisplayKey.PerformanceProfile }
                }
            }
        ];
    }
}
