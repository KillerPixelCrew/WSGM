using System;
using System.Linq;
using LibHandheld.Contracts;
using WSGM.Core;
using WSGM.Install;

namespace WSGM.Shell;

/// <summary>Keys saved device settings and migrates Atlas 8 profiles keyed by BIOS version.</summary>
internal static class DeviceProfileIdentity
{
    private const string Atlas8 = "acer-predator-atlas-8-pa08-i51";

    internal static bool UsesFirmwareIndependentKey(HandheldDefinition definition) => definition.Id == Atlas8;

    internal static string Key(HandheldDefinition definition, DeviceIdentitySnapshot identity)
    {
        // The PA08-I51 puts its BIOS version in BaseBoardVersion. Its exact board and SKU still
        // identify the profile after a flash. The library's firmware-bound recovery is independent.
        return VersionedKey(definition, UsesFirmwareIndependentKey(definition)
            ? identity with { BaseboardVersion = null }
            : identity);
    }

    internal static bool Migrate(ProfileConfig profiles, HandheldDefinition definition, DeviceIdentitySnapshot identity)
    {
        if (!UsesFirmwareIndependentKey(definition))
        {
            return false;
        }

        var key = Key(definition, identity);
        var previousKeys = new[] { identity.BaseboardVersion, "V1.05", "V1.04", "V1.03" }
            .Select(version => VersionedKey(definition, identity with { BaseboardVersion = version }))
            .Where(previous => previous != key).Distinct(StringComparer.Ordinal).ToArray();
        var changed = MigrateLayer(profiles.Global, key, previousKeys);
        foreach (var game in profiles.Games)
        {
            changed |= MigrateLayer(game.Values, key, previousKeys);
        }

        return changed;
    }

    private static string VersionedKey(HandheldDefinition definition, DeviceIdentitySnapshot identity)
    {
        return $"{definition.FamilyId}:{DeviceMachineIdentity.StableKey(identity)}";
    }

    private static bool MigrateLayer(ProfileValues values, string key, string[] previousKeys)
    {
        var changed = false;
        foreach (var previous in previousKeys)
        {
            foreach (var entry in values.Device.Where(value => value.DeviceIdentityKey == previous).ToArray())
            {
                if (values.FindDevice(key, entry.CapabilityId, entry.InstanceId) is not null)
                {
                    values.Device.Remove(entry);
                }
                else
                {
                    entry.DeviceIdentityKey = key;
                }

                changed = true;
            }
        }

        return changed;
    }
}
