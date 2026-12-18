using WSGM.Core;
using WSGM.Input;
using WSGM.Shell;
using CanonicalButtons = LibHandheld.Contracts.CanonicalButtons;
using CanonicalControllerSample = LibHandheld.Contracts.CanonicalControllerSample;
using PhysicalDeviceIdentity = LibHandheld.Contracts.PhysicalDeviceIdentity;

namespace WSGM.Tests.Input;

public sealed class ManagedUiPadTests
{
    [Fact]
    public void ThePadReportsTheNewestButtonsInTheUiVocabulary()
    {
        ManagedUiPad pad = new();
        pad.SetActive(true);

        pad.Publish(Sample(CanonicalButtons.A | CanonicalButtons.Guide));
        Assert.Equal(GamepadButtons.A | GamepadButtons.Steam, pad.Buttons);

        pad.Publish(Sample(CanonicalButtons.None));
        Assert.Equal((GamepadButtons)0, pad.Buttons);
    }

    [Fact]
    public void TheManagedPadReachesControlsSdlCannotSee()
    {
        var held = ManagedUiPad.Translate(Sample(
            CanonicalButtons.RearPaddle1 | CanonicalButtons.QuickAccess | CanonicalButtons.RightPadClick));

        Assert.Equal(GamepadButtons.L4 | GamepadButtons.QuickAccess | GamepadButtons.RightPadPress, held);
    }

    [Fact]
    public void TriggersCountAsPressedFromHalfway()
    {
        var held = ManagedUiPad.Translate(Sample(CanonicalButtons.None) with
        {
            LeftTrigger = 0.49f,
            RightTrigger = 0.5f
        });

        Assert.Equal(GamepadButtons.RightTrigger, held);
    }

    [Fact]
    public void TheLeftStickNavigatesLikeTheDPadPastTheDeadzone()
    {
        var held = ManagedUiPad.Translate(Sample(CanonicalButtons.None) with
        {
            LeftStickX = -0.6f,
            LeftStickY = 0.6f
        });
        var resting = ManagedUiPad.Translate(Sample(CanonicalButtons.None) with
        {
            LeftStickX = 0.4f,
            LeftStickY = -0.4f
        });

        Assert.Equal(GamepadButtons.DPadLeft | GamepadButtons.DPadUp, held);
        Assert.Equal((GamepadButtons)0, resting);
    }

    [Fact]
    public void DeactivatingHandsTheUiBackToSdlWithNothingHeld()
    {
        ManagedUiPad pad = new();
        pad.SetActive(true);
        pad.Publish(Sample(CanonicalButtons.A));

        pad.SetActive(false);

        Assert.False(pad.IsActive);
        Assert.Equal((GamepadButtons)0, pad.Buttons);
    }

    [Fact]
    public void AnExternalControllerStaysReadableNextToTheManagedPad()
    {
        var pad = IdentifiedPad(ManagedControllerTarget.SteamDeckComposite);
        pad.SetActive(true);
        pad.Publish(Sample(CanonicalButtons.B));
        List<SdlGamepads.PadSnapshot> sdl =
        [
            new(id: 7, GamepadButtons.A, SdlGamepads.PadSnapshot.DeviceKeyOf(0x0502, 0xF901)),
            new(id: 8, GamepadButtons.Y, SdlGamepads.PadSnapshot.DeviceKeyOf(0x054C, 0x0CE6))
        ];
        List<SdlGamepads.PadSnapshot> read = [];

        GamepadService.SelectManagedPads(sdl, pad, read);

        Assert.Equal(2, read.Count);
        Assert.Equal(GamepadService.ManagedPadId, read[0].Id);
        Assert.Equal(GamepadButtons.B, read[0].Buttons);
        Assert.Equal(8u, read[1].Id);
        Assert.Equal(GamepadButtons.Y, read[1].Buttons);
    }

    [Theory]
    [InlineData(ManagedControllerTarget.SteamDeckComposite, 0x28DE, 0x1205)]
    [InlineData(ManagedControllerTarget.Xbox360, 0x045E, 0x028E)]
    [InlineData(ManagedControllerTarget.DualShock4, 0x054C, 0x09CC)]
    [InlineData(ManagedControllerTarget.DualSense, 0x054C, 0x0CE6)]
    [InlineData(ManagedControllerTarget.DualSenseEdge, 0x054C, 0x0DF2)]
    public void TheVirtualTargetAndTheHiddenPhysicalPadAreLeftOut(ManagedControllerTarget target, int vendor,
        int product)
    {
        var pad = IdentifiedPad(target);

        Assert.True(pad.IsOwnDevice(SdlGamepads.PadSnapshot.DeviceKeyOf((ushort)vendor, (ushort)product)));
        Assert.True(pad.IsOwnDevice(SdlGamepads.PadSnapshot.DeviceKeyOf(0x0502, 0xF901)));
        Assert.False(pad.IsOwnDevice(SdlGamepads.PadSnapshot.DeviceKeyOf(0x2DC8, 0x3106)));
    }

    [Fact]
    public void APadNobodyCanIdentifyCountsAsOwn()
    {
        var pad = IdentifiedPad(ManagedControllerTarget.Xbox360);
        ManagedUiPad untracked = new();
        untracked.SetPhysicalDevices([Device("0502", "F901")]);
        ManagedUiPad unparsed = new();
        unparsed.TrackTarget(() => ManagedControllerTarget.Xbox360);
        unparsed.SetPhysicalDevices([Device("0502", "F901"), Device(null, "F90A")]);
        var external = SdlGamepads.PadSnapshot.DeviceKeyOf(0x054C, 0x0CE6);

        Assert.True(pad.IsOwnDevice(deviceKey: 0));
        Assert.True(untracked.IsOwnDevice(external));
        Assert.True(unparsed.IsOwnDevice(external));
    }

    [Fact]
    public void ANewPublicationReplacesTheOwnPhysicalController()
    {
        var pad = IdentifiedPad(ManagedControllerTarget.SteamDeckComposite);
        var previous = SdlGamepads.PadSnapshot.DeviceKeyOf(0x0502, 0xF901);

        pad.SetPhysicalDevices([Device("0502", "F90A")]);

        Assert.False(pad.IsOwnDevice(previous));
        Assert.True(pad.IsOwnDevice(SdlGamepads.PadSnapshot.DeviceKeyOf(0x0502, 0xF90A)));
        pad.SetPhysicalDevices([]);
        Assert.True(pad.IsOwnDevice(previous));
    }

    [Fact]
    public void ReleasingAnUnknownSurfaceDoesNotReportCaptureEnded()
    {
        UiCaptureState capture = new();

        Assert.False(capture.Release("overlay"));
    }

    [Fact]
    public void NestedSurfacesKeepCaptureUntilTheLastKnownClaimCloses()
    {
        UiCaptureState capture = new();
        capture.Claim("overlay", CanonicalButtons.Guide);
        capture.Claim("settings", CanonicalButtons.None);

        Assert.False(capture.Release("overlay"));
        Assert.True(capture.IsCaptured);
        Assert.True(capture.Release("settings"));
        Assert.False(capture.IsCaptured);
    }

    [Fact]
    public void AControlStillHeldWhenCaptureClosesCannotLeakIntoTheGame()
    {
        UiCaptureState capture = new();
        capture.Claim("overlay", CanonicalButtons.None);
        Assert.True(capture.Withholds(CanonicalButtons.A));

        Assert.True(capture.Release("overlay"));
        Assert.True(capture.Withholds(CanonicalButtons.A));
        Assert.False(capture.Withholds(CanonicalButtons.None));
        Assert.False(capture.Withholds(CanonicalButtons.A));
    }

    private static ManagedUiPad IdentifiedPad(ManagedControllerTarget target)
    {
        ManagedUiPad pad = new();
        pad.TrackTarget(() => target);
        pad.SetPhysicalDevices([Device("0502", "F901")]);
        return pad;
    }

    private static PhysicalDeviceIdentity Device(string? vendor, string? product)
    {
        return new PhysicalDeviceIdentity
        {
            InstancePath = $@"HID\VID_{vendor}&PID_{product}\1",
            VendorId = vendor,
            ProductId = product,
            RequiresHiding = true
        };
    }

    private static CanonicalControllerSample Sample(CanonicalButtons buttons)
    {
        return new CanonicalControllerSample
        {
            Timestamp = DateTimeOffset.UtcNow,
            Buttons = buttons
        };
    }
}
