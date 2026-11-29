using WSGM.Core;
using WSGM.Device.Sdk.Capabilities;
using WSGM.Install;
using WSGM.Shell;
using DeviceIdentitySnapshot = LibHandheld.Contracts.DeviceIdentitySnapshot;
using HandheldDefinition = LibHandheld.Contracts.HandheldDefinition;

namespace WSGM.Tests.Shell;

public sealed class DeviceProfileIdentityTests
{
    [Fact]
    public void BiosUpdateKeepsAtlas8ProfilesAndPrefersExistingValues()
    {
        var definition = new HandheldDefinition("acer-predator-atlas-8-pa08-i51", "acer", "Atlas 8", "atlas8");
        var previous = new DeviceIdentitySnapshot
        {
            SystemManufacturer = "Acer", BaseboardProduct = "F900_PTG", BaseboardVersion = "V1.04"
        };
        var updated = previous with { BaseboardVersion = "V1.05" };
        var oldKey = $"acer:{DeviceMachineIdentity.StableKey(previous)}";
        var updatedKey = $"acer:{DeviceMachineIdentity.StableKey(updated)}";
        var stableKey = DeviceProfileIdentity.Key(definition, updated);
        var profiles = new ProfileConfig { Games = [new GameProfile { Id = "steam:123" }] };
        profiles.Global.SetDevice(oldKey, "lighting.zone-color", "main", CapabilityValue.Color(0xFF0004));
        profiles.Global.SetDevice(oldKey, "lighting.brightness", null, CapabilityValue.Integer(2));
        profiles.Global.SetDevice(updatedKey, "lighting.brightness", null, CapabilityValue.Integer(0));
        var game = profiles.Games[0].Values;
        game.SetDevice(oldKey, "lighting.zone-color", "main", CapabilityValue.Color(0xFF0004));
        game.SetDevice(stableKey, "lighting.zone-color", "main", CapabilityValue.Color(0x00FF00));

        Assert.Equal(stableKey, DeviceProfileIdentity.Key(definition, previous));
        Assert.Equal(stableKey, DeviceProfileIdentity.Key(definition, updated with { BaseboardVersion = "V2.00" }));
        Assert.True(DeviceProfileIdentity.Migrate(profiles, definition, updated));

        Assert.Equal(0xFF0004, profiles.Global.FindDevice(stableKey, "lighting.zone-color", "main")?.Value?.ColorValue);
        Assert.Equal(0, profiles.Global.FindDevice(stableKey, "lighting.brightness", null)?.Value?.IntegerValue);
        Assert.Equal(0x00FF00, Assert.Single(game.Device).Value?.ColorValue);
        Assert.All(profiles.Global.Device, value => Assert.Equal(stableKey, value.DeviceIdentityKey));
        Assert.False(DeviceProfileIdentity.Migrate(profiles, definition, updated));
    }
}
