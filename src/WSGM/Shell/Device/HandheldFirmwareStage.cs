namespace WSGM.Shell;

/// <summary>A firmware component's phase in the updater, independent of either surface's presentation.</summary>
internal enum HandheldFirmwareStage
{
    NotChecked,
    Checking,
    UpToDate,
    Available,
    Unknown,
    Downloading,
    Verifying,
    Flashing,
    InstallerStarted,
    Updated,
    Failed
}
