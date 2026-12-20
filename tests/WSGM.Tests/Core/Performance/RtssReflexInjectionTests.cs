using WSGM.Core;
using WSGM.Install;
using WSGM.Testing;

namespace WSGM.Tests.Core;

public sealed class RtssReflexInjectionTests
{
    // The [Framerate] section of RTSS 7.3's global profile, with injection on as a fresh install leaves it.
    private const string GlobalProfile =
        "[OSD]\r\nEnableOSD=1\r\n[Framerate]\r\nLimit=0\r\nLimitDenominator=1\r\nSyncLimiter=0\r\nPassiveWait=1\r\n"
        + "ReflexSleep=1\r\nReflexSetLatencyMarker=1\r\n[Hooking]\r\nEnableHooking=1\r\n";

    [Fact]
    public void ReflexInjectionIsSwitchedOffAndEverythingElseIsLeftAlone()
    {
        using var directory = new TemporaryDirectory();
        var profile = Path.Combine(directory.Root, "Global");
        File.WriteAllText(profile, GlobalProfile);

        var changed = RtssProfileSettings.DisableReflexInjection(profile);

        Assert.Equal(["ReflexSleep", "ReflexSetLatencyMarker"], changed);
        Assert.Equal(GlobalProfile.Replace("ReflexSleep=1", "ReflexSleep=0")
            .Replace("ReflexSetLatencyMarker=1", "ReflexSetLatencyMarker=0"), File.ReadAllText(profile));

        Assert.Empty(RtssProfileSettings.DisableReflexInjection(profile));
    }

    [Fact]
    public void MissingKeysAreCreatedWithoutChangingOtherSettings()
    {
        using var directory = new TemporaryDirectory();
        var profile = Path.Combine(directory.Root, "Global");
        const string older = "[Framerate]\r\nLimit=60\r\n";
        File.WriteAllText(profile, older);

        var changed = RtssProfileSettings.DisableReflexInjection(profile);

        Assert.Equal(["ReflexSleep", "ReflexSetLatencyMarker"], changed);
        Assert.Equal("60", IniFile.ReadValue(profile, "Limit", "Framerate"));
        Assert.Equal("0", IniFile.ReadValue(profile, "ReflexSleep", "Framerate"));
        Assert.Equal("0", IniFile.ReadValue(profile, "ReflexSetLatencyMarker", "Framerate"));
    }

    [Fact]
    public void DetoursHookingIsSwitchedBackOnInAProfileRtssSavedWithItsDefaults()
    {
        using var directory = new TemporaryDirectory();
        var profile = Path.Combine(directory.Root, "RACCOIN.exe.cfg");
        // What RTSS's SaveProfile wrote for one game's frame limit on 2026-12-20.
        File.WriteAllText(profile, "[Hooking]\r\nEnableHooking=1\r\nUseDetours=0\r\n[Framerate]\r\nLimit=60\r\n");

        Assert.True(RtssProfileSettings.EnforceDetours(profile));

        Assert.Equal("1", IniFile.ReadValue(profile, "UseDetours", "Hooking"));
        Assert.Equal("1", IniFile.ReadValue(profile, "EnableHooking", "Hooking"));
        Assert.Equal("60", IniFile.ReadValue(profile, "Limit", "Framerate"));
        Assert.False(RtssProfileSettings.EnforceDetours(profile));
    }

    [Fact]
    public void AFirstInstallGetsDetoursHookingInTheGlobalProfile()
    {
        using var directory = new TemporaryDirectory();
        var profile = Path.Combine(directory.Root, "Profiles", "Global");

        Assert.True(RtssProfileSettings.EnforceDetours(profile));

        Assert.Equal("1", IniFile.ReadValue(profile, "UseDetours", "Hooking"));
    }

    [Fact]
    public void AFirstInstallGetsAnExplicitDisabledGlobalProfileBeforeRtssRuns()
    {
        using var directory = new TemporaryDirectory();
        var profile = Path.Combine(directory.Root, "Profiles", "Global");
        Assert.Equal(2, RtssProfileSettings.DisableReflexInjection(profile).Count);
        Assert.Equal("0", IniFile.ReadValue(profile, "ReflexSleep", "Framerate"));
        Assert.Equal("0", IniFile.ReadValue(profile, "ReflexSetLatencyMarker", "Framerate"));
        Assert.Empty(RtssProfileSettings.DisableReflexInjection(profile));
    }
}
