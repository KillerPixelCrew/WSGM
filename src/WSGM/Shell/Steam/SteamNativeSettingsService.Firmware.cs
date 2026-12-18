using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LibHandheld.Contracts;
using SteamUiToolkit;

namespace WSGM.Shell;

internal sealed partial class SteamNativeSettingsService
{
    /// <summary>Adds the handheld firmware subpage to the Power page, sharing the overlay's updater.</summary>
    /// <param name="power">The Power page's sections.</param>
    /// <param name="offer">The read's offered command set.</param>
    private void AddFirmwareUpdates(List<SteamSettingsSection> power, OfferedRows offer)
    {
        if (firmwareUpdates is not { } service || coordinator is not { HasDevice: true })
        {
            return;
        }

        List<SteamSettingsRow> rows = [];
        var states = service.Snapshot();
        var busy = states.Any(state => state.Busy);
        offer.Add(rows, new SteamSettingsRow("firmware.check", SteamSettingsRowKind.Action,
            "Check for firmware updates", "Checks the maker's official BIOS and controller firmware feeds.",
            ButtonLabel: "Check now", Disabled: busy || service.Unavailable is not null), (_, _) => FirmwareResult(service.Check()));
        if (service.Unavailable is { } unavailable)
        {
            rows.Add(new SteamSettingsRow("firmware.unavailable", SteamSettingsRowKind.Note, "Firmware updates unavailable",
                Text: unavailable));
        }
        else if (states.Count == 0)
        {
            rows.Add(new SteamSettingsRow("firmware.not-checked", SteamSettingsRowKind.Note, "Not checked",
                Text: "Check to compare the installed BIOS and controller firmware with the newest releases."));
        }

        foreach (var state in states)
        {
            var id = state.Id;
            rows.Add(new SteamSettingsRow("firmware.status:" + id, SteamSettingsRowKind.Note, state.Status.Name,
                Text: state.VersionText + "\n" + state.StatusText, Summary: state.Stage + "/" + state.Progress));
            if (state.Status.Latest?.Description is { } description)
            {
                rows.Add(new SteamSettingsRow("firmware.notes:" + id, SteamSettingsRowKind.Note,
                    $"{state.Status.Name} {state.Status.Latest.Version}", Text: description));
            }

            // An Unknown state's detail already is its note.
            if (state.Status.Note is { } note && state.Stage != HandheldFirmwareStage.Unknown)
            {
                rows.Add(new SteamSettingsRow("firmware.note:" + id, SteamSettingsRowKind.Note, "Before updating", Text: note));
            }

            if (state.CanInstall)
            {
                var version = state.Status.Latest!.Version;
                var key = "firmware.install:" + id + "/" + version;
                var refusal = service.InstallRefusal();
                var warning = FirmwareWarning(state);
                offer.Add(null, new SteamSettingsRow(key, SteamSettingsRowKind.Action, "Update",
                    Disabled: busy || refusal is not null), (_, _) => FirmwareResult(service.Install(id, version)));
                rows.Add(new SteamSettingsRow("firmware.confirm:" + id, SteamSettingsRowKind.Action,
                    $"Update to {version}", refusal ?? warning, Disabled: busy || refusal is not null,
                    Actions: [new SteamSettingsAction(key, "Update…", Confirm: new SteamSettingsConfirmation(
                        When: true, $"Update {state.Status.Name} to {version}?", warning, "Update"))]));
            }

            if (state.CanCancel)
            {
                offer.Add(rows, new SteamSettingsRow("firmware.cancel:" + id, SteamSettingsRowKind.Action,
                    "Cancel", "Stops before anything is written.", ButtonLabel: "Cancel"), (_, _) =>
                {
                    service.Cancel();
                    return Task.FromResult(SteamUiCommandResult.Applied);
                });
            }
        }

        var from = power.Count;
        Section(power, "Firmware updates", "firmware", rows);
        Subpage(power, from, new SteamSettingsLevel("firmware", "Firmware updates", FirmwareSummary(states), "download",
            states.Any(state => state.CanInstall) ? "Update available" : null, MoreSettingsGroup));
    }

    /// <summary>The confirmation text for one component's install method.</summary>
    /// <param name="state">The component.</param>
    /// <returns>The warning.</returns>
    internal static string FirmwareWarning(HandheldFirmwareState state)
    {
        return state.Status.InstallMethod == FirmwareInstallMethod.DirectFlash
            ? HandheldFirmwareService.ControllerWarning
            : HandheldFirmwareService.BiosWarning;
    }

    /// <summary>The firmware subpage's summary: each component's installed version, or that nothing was checked.</summary>
    /// <param name="states">The components.</param>
    /// <returns>The summary.</returns>
    internal static string FirmwareSummary(IReadOnlyList<HandheldFirmwareState> states)
    {
        return states.Count == 0
            ? "BIOS and controller firmware"
            : string.Join(" · ", states.Select(state => $"{state.Status.Name} {state.Status.InstalledVersion ?? "unknown"}"));
    }

    private static Task<SteamUiCommandResult> FirmwareResult(bool accepted)
    {
        return Task.FromResult(new SteamUiCommandResult(accepted, accepted
            ? "Started. Progress is shown on this page."
            : "Another firmware operation is running or the release changed. Check again before confirming."));
    }
}
