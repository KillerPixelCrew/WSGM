namespace WSGM.Shell;

internal enum HandheldStopReason
{
    WsgmExiting,
    IntegrationDisabled,
    RuntimeFault,
    StartCanceled,
    StartFailed,
    SessionEnding,
    Updating,
    Maintenance,
    Uninstalling
}
