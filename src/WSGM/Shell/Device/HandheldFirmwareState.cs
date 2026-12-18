using LibHandheld.Contracts;

namespace WSGM.Shell;

/// <summary>Detached firmware state shared by Overlay and Steam; every write belongs to the session service.</summary>
/// <param name="Status">The component's installed and published versions from the latest check.</param>
/// <param name="Stage">Its updater phase.</param>
/// <param name="Detail">A user-readable explanation of the phase.</param>
/// <param name="Progress">Percent while downloading or flashing.</param>
internal sealed record HandheldFirmwareState(FirmwareStatus Status, HandheldFirmwareStage Stage, string Detail, int Progress = 0)
{
    /// <summary>The component's stable id for both surfaces' keys.</summary>
    internal string Id => Status.Component == FirmwareComponent.Controller ? "controller" : "bios";

    internal bool Busy => Stage is HandheldFirmwareStage.Checking or HandheldFirmwareStage.Downloading
        or HandheldFirmwareStage.Verifying or HandheldFirmwareStage.Flashing;

    internal bool CanCancel => Stage is HandheldFirmwareStage.Checking or HandheldFirmwareStage.Downloading
        or HandheldFirmwareStage.Verifying;

    internal bool ShowsProgress => Stage is HandheldFirmwareStage.Downloading or HandheldFirmwareStage.Verifying
        or HandheldFirmwareStage.Flashing;

    internal bool Indeterminate => Stage == HandheldFirmwareStage.Verifying;

    /// <summary>Whether an install can be confirmed: a newer package exists and nothing has been dispatched yet.</summary>
    internal bool CanInstall => Status is { Latest: not null, Availability: FirmwareAvailability.UpdateAvailable }
                                && Stage is HandheldFirmwareStage.Available or HandheldFirmwareStage.Failed;

    /// <summary>The installed and published versions on one line.</summary>
    internal string VersionText => $"Installed: {Status.InstalledVersion ?? "unknown"}"
                                   + (Status.Latest is { } latest
                                       ? $" · Latest: {latest.Version}{(latest.ReleaseDate is { } date ? " (" + date.ToString("d") + ")" : string.Empty)}"
                                       : string.Empty);

    internal string StatusText => Stage switch
    {
        HandheldFirmwareStage.NotChecked => "Not checked",
        HandheldFirmwareStage.UpToDate => "Up to date",
        HandheldFirmwareStage.Available => "Update available",
        HandheldFirmwareStage.Downloading => $"Downloading… {Progress}%",
        HandheldFirmwareStage.Flashing => $"Updating… {Progress}%",
        _ => Detail
    };
}
