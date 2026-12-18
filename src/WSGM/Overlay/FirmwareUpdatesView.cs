using System.Linq;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using WSGM.Controls;
using WSGM.Shell;

namespace WSGM.Overlay;

/// <summary>Device > Info's firmware workflow, sharing the session service with Steam's Power page.</summary>
public sealed class FirmwareUpdatesView : ServiceSubView
{
    private IHandheldFirmwareSource? _service;
    private OverlayProgress? _progress;

    /// <inheritdoc />
    protected override string LogScope => "Firmware updates";

    internal void Attach(IHandheldFirmwareSource? service)
    {
        if (ReferenceEquals(_service, service))
        {
            return;
        }

        if (_service is not null)
        {
            _service.ProgressChanged -= OnProgressChanged;
        }

        _service = service;
        AttachSource(service);
        if (service is not null)
        {
            service.ProgressChanged += OnProgressChanged;
            service.CheckIfStale();
            Open();
        }
    }

    private void OnProgressChanged()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_service is { } service && _progress is { } progress)
            {
                progress.Apply(ProgressState(service.Snapshot().FirstOrDefault(item => item.ShowsProgress), service));
            }
        }, DispatcherPriority.Background);
    }

    private static OverlayProgressState? ProgressState(HandheldFirmwareState? item, IHandheldFirmwareSource service)
    {
        return item is null
            ? null
            : new OverlayProgressState(item.StatusText, Active: true, item.Indeterminate ? null : item.Progress / 100d,
                item.CanCancel ? new OverlayProgressCancel("Cancel", "Stops before anything is written.", service.Cancel) : null);
    }

    /// <inheritdoc />
    private protected override void RenderHome()
    {
        var stack = new StackPanel { Spacing = 10 };
        if (_service is not { } service)
        {
            stack.Children.Add(Caption("The firmware updater is unavailable."));
            SetContent(stack);
            return;
        }

        var states = service.Snapshot();
        var busy = states.Any(item => item.Busy);
        var unavailable = service.Unavailable;
        stack.Children.Add(Tagged(Row("Check for firmware updates", "Checks the maker's official BIOS and controller firmware feeds.",
            Icons.Restart, busy || unavailable is not null ? null : () => service.Check()), "firmware.check"));
        if (unavailable is not null)
        {
            stack.Children.Add(Caption(unavailable));
        }
        else if (states.Count == 0)
        {
            stack.Children.Add(Caption("Checking the installed BIOS and controller firmware…"));
        }

        foreach (var item in states)
        {
            var id = item.Id;
            var card = new StackPanel { Spacing = 8, Tag = "firmware.component:" + id };
            card.Children.Add(SectionLabel(item.Status.Name));
            card.Children.Add(Caption(item.VersionText));
            if (item.ShowsProgress)
            {
                card.Children.Add(new OverlayProgress("firmware.progress", ProgressState(item, service), "firmware.cancel:" + id));
            }
            else
            {
                card.Children.Add(Caption(item.StatusText));
            }

            if (item.Status.Latest?.Description is { } description)
            {
                card.Children.Add(Caption($"{item.Status.Latest.Version}: {description}"));
            }

            if (item.Status.Note is { } note && item.Stage != HandheldFirmwareStage.Unknown)
            {
                card.Children.Add(Caption(note));
            }

            if (item.CanInstall)
            {
                var refusal = service.InstallRefusal();
                card.Children.Add(Tagged(PrimaryRow("Update to " + item.Status.Latest!.Version,
                    refusal ?? SteamNativeSettingsService.FirmwareWarning(item), Icons.Restart,
                    busy || refusal is not null ? null : () => ConfirmInstall(item)), "firmware.install:" + id));
            }

            if (item.CanCancel && !item.ShowsProgress)
            {
                card.Children.Add(Tagged(Row("Cancel", "Stops before anything is written.", null, service.Cancel),
                    "firmware.cancel:" + id));
            }

            stack.Children.Add(Card(card, "firmware.card:" + id));
        }

        SetContent(stack);
        _progress = this.GetLogicalDescendants().OfType<OverlayProgress>().FirstOrDefault();
    }

    private void ConfirmInstall(HandheldFirmwareState state)
    {
        if (_service is not { } service || state.Status.Latest is not { } package)
        {
            return;
        }

        ShowConfirm($"Update {state.Status.Name} to {package.Version}?", SteamNativeSettingsService.FirmwareWarning(state),
            "Update", () =>
            {
                if (!service.Install(state.Id, package.Version))
                {
                    Toast("Another firmware operation is running or the release changed. Check again before confirming.");
                }
            });
    }
}
