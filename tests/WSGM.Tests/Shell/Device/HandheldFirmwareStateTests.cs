using LibHandheld.Contracts;
using WSGM.Shell;

namespace WSGM.Tests.Shell.Device;

public sealed class HandheldFirmwareStateTests
{
    private static readonly FirmwarePackage Bios = new(FirmwareComponent.SystemBios, "1.05", new DateOnly(2026, 11, 24),
        new Uri("https://global-download.acer.com/GDFiles/BIOS/BIOS/BIOS_Acer_1.05_A_A.zip"), 13597612, Sha256: null,
        "BIOS_Acer_1.05_Windows.zip", "Updates EC version");

    [Theory]
    [InlineData(nameof(HandheldFirmwareStage.Available), true)]
    [InlineData(nameof(HandheldFirmwareStage.Failed), true)]
    [InlineData(nameof(HandheldFirmwareStage.Downloading), false)]
    [InlineData(nameof(HandheldFirmwareStage.Flashing), false)]
    [InlineData(nameof(HandheldFirmwareStage.InstallerStarted), false)]
    public void OnlyAnUndispatchedNewerReleaseCanBeInstalled(string stage, bool installable)
    {
        var state = new HandheldFirmwareState(Status(FirmwareAvailability.UpdateAvailable, Bios),
            Enum.Parse<HandheldFirmwareStage>(stage), string.Empty);

        Assert.Equal(installable, state.CanInstall);
    }

    [Fact]
    public void AnUpToDateComponentOffersNoInstall()
    {
        var state = new HandheldFirmwareState(Status(FirmwareAvailability.UpToDate, Bios), HandheldFirmwareStage.Available,
            string.Empty);

        Assert.False(state.CanInstall);
    }

    [Fact]
    public void AnUncertainFlashForgetsThePackage()
    {
        // The service clears Latest after a dispatched failure, so the same release cannot be confirmed again.
        var state = new HandheldFirmwareState(Status(FirmwareAvailability.UpdateAvailable, null), HandheldFirmwareStage.Failed,
            string.Empty);

        Assert.False(state.CanInstall);
    }

    [Fact]
    public void VersionsReadOnOneLine()
    {
        var state = new HandheldFirmwareState(Status(FirmwareAvailability.UpToDate, Bios), HandheldFirmwareStage.UpToDate,
            string.Empty);

        Assert.StartsWith("Installed: 1.04 · Latest: 1.05 (", state.VersionText, StringComparison.Ordinal);
        Assert.Equal("bios", state.Id);
        Assert.Equal("Up to date", state.StatusText);
    }

    private static FirmwareStatus Status(FirmwareAvailability availability, FirmwarePackage? latest)
    {
        return new FirmwareStatus(FirmwareComponent.SystemBios, "BIOS and EC", "1.04", latest, availability,
            FirmwareInstallMethod.VendorInstaller, Note: null);
    }
}
