using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using LibHandheld.Contracts;
using WindowsDeviceControl;
using WSGM.Core;

namespace WSGM.Shell;

/// <summary>Checks and applies the detected handheld's published firmware for both user surfaces.</summary>
/// <remarks>
///     <para>
///         The feeds are the maker's (see LibHandheld's family provider). Nothing is checked until a surface opens the
///         page, and nothing is installed without the user's confirmation of an exact version. Every install needs AC
///         power, at least 30 % battery, no running game and an elevated WSGM.
///     </para>
///     <para>
///         Controller firmware is downloaded, checked against the published size and SHA-256, and flashed by the
///         library while <see cref="DeviceCoordinator.RunWithRuntimeStoppedAsync{T}" /> holds the device runtime
///         stopped. A BIOS package is downloaded, checked against its published size, its single installer extracted
///         and its Authenticode signature checked for Acer's ODM signer before WSGM starts it; the maker's installer
///         then owns the flash and the restart. A failed or uncertain flash is reported and never retried automatically.
///     </para>
/// </remarks>
internal sealed class HandheldFirmwareService : IHandheldFirmwareSource, IAsyncDisposable
{
    internal const string ControllerWarning = "Keep the charger connected and don't touch the controls until it finishes. "
                                              + "The built-in controller stops working for about a minute while it updates.";

    internal const string BiosWarning = "WSGM starts Acer's signed installer. Follow its prompts; it restarts the device to "
                                        + "update the BIOS and EC. Keep the charger connected and don't turn the device off "
                                        + "until it has restarted.";

    /// <summary>The subject names Acer's Atlas BIOS installers are signed with.</summary>
    private static readonly AuthenticodeSigner BiosSigner = AuthenticodeSigner.WithName("QUANTA COMPUTER INC.", "Acer Incorporated");

    private static readonly Lazy<bool?> ProcessElevation = new(ElevationCheck.IsCurrentProcessElevated);
    private readonly Func<DeviceCoordinator?> _device;
    private readonly Func<bool?> _gameRunning;
    private readonly Action<Action> _post;
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private IReadOnlyList<HandheldFirmwareState> _state = [];
    private string? _unavailable;
    private bool _checked;
    private bool _running;
    private bool _closed;
    private Task _operation = Task.CompletedTask;
    private CancellationTokenSource? _cancel;

    internal HandheldFirmwareService(Func<DeviceCoordinator?> device, Func<bool?> gameRunning, Action<Action> post)
    {
        _device = device;
        _gameRunning = gameRunning;
        _post = post;
    }

    /// <summary>Where packages are downloaded, <c>%ProgramData%\WSGM\FirmwareUpdates</c>.</summary>
    internal static string PackageRoot => Path.Combine(WSGM.Install.InstallLayout.MachineData, "FirmwareUpdates");

    public event Action? Changed;
    public event Action? ProgressChanged;

    public string? Unavailable
    {
        get
        {
            lock (_gate)
            {
                return _unavailable ?? Refusal();
            }
        }
    }

    public IReadOnlyList<HandheldFirmwareState> Snapshot()
    {
        lock (_gate)
        {
            return _state;
        }
    }

    public string? InstallRefusal()
    {
        var known = WindowsPower.TryGetStatus(out var power);
        return ProcessElevation.Value != true ? "Restart WSGM as administrator before updating firmware."
            : _gameRunning() != false ? "Close all games before updating firmware."
            : GpuDriverUpdateService.PowerRefusal(known, power, "updating firmware");
    }

    public bool Check()
    {
        return Start(CheckAsync);
    }

    public void CheckIfStale()
    {
        bool due;
        lock (_gate)
        {
            due = !_checked && !_running;
        }

        if (due)
        {
            Check();
        }
    }

    public bool Install(string componentId, string confirmedVersion)
    {
        lock (_gate)
        {
            if (_state.FirstOrDefault(item => item.Id == componentId) is not { CanInstall: true, Status.Latest: { } latest }
                || latest.Version != confirmedVersion)
            {
                return false;
            }
        }

        return Start(token => InstallAsync(componentId, confirmedVersion, token));
    }

    public void Cancel()
    {
        lock (_gate)
        {
            if (_state.Any(item => item.CanCancel))
            {
                _cancel?.Cancel();
            }
        }
    }

    /// <summary>Refuses new work at session shutdown and cancels anything that has not been dispatched.</summary>
    internal void CloseAdmission()
    {
        lock (_gate)
        {
            _closed = true;
        }

        Log.Observe(_lifetime.CancelAsync(), "Firmware update cancellation");
    }

    public async ValueTask DisposeAsync()
    {
        CloseAdmission();
        Task operation;
        lock (_gate)
        {
            operation = _operation;
        }

        await operation.ConfigureAwait(false);
        _cancel?.Dispose();
        _lifetime.Dispose();
    }

    private string? Refusal()
    {
        if (_device() is not { } device)
        {
            return "Firmware updates need a supported handheld.";
        }

        if (!device.IntegrationEnabled)
        {
            return "Device integration is off. Enable it in WSGM Settings to update firmware.";
        }

        return device.HasDevice ? null : "No supported handheld was detected.";
    }

    private bool Start(Func<CancellationToken, Task> operation)
    {
        lock (_gate)
        {
            if (_closed || _running || Refusal() is not null)
            {
                return false;
            }

            _running = true;
            _cancel?.Dispose();
            _cancel = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            var token = _cancel.Token;
            _operation = Task.Run(async () =>
            {
                try
                {
                    await operation(token).ConfigureAwait(false);
                }
                finally
                {
                    lock (_gate)
                    {
                        _running = false;
                    }

                    Publish();
                }
            });
            return true;
        }
    }

    private async Task CheckAsync(CancellationToken token)
    {
        var provider = _device()?.FirmwareProvider();
        lock (_gate)
        {
            _checked = true;
            _unavailable = provider is null ? "This handheld's maker publishes no firmware feed WSGM supports." : null;
            _state = [.. _state.Select(item => item with { Stage = HandheldFirmwareStage.Checking, Detail = "Checking…" })];
        }

        Publish();
        if (provider is null)
        {
            return;
        }

        try
        {
            var statuses = await provider.CheckAsync(token).ConfigureAwait(false);
            foreach (var status in statuses)
            {
                Log.Info($"Firmware check: {status.Name}: installed={status.InstalledVersion ?? "unknown"}, "
                         + $"latest={status.Latest?.Version ?? "none"}, availability={status.Availability}"
                         + (status.Note is null ? "." : $", note={status.Note}"));
            }

            lock (_gate)
            {
                _state = [.. statuses.Select(Checked)];
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            lock (_gate)
            {
                _state = [.. _state.Select(item => item with { Stage = HandheldFirmwareStage.NotChecked, Detail = "Check cancelled." })];
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn("Firmware check: " + error.Message);
            lock (_gate)
            {
                _unavailable = "The firmware check failed: " + error.Message;
            }
        }
    }

    private static HandheldFirmwareState Checked(FirmwareStatus status)
    {
        return status.Availability switch
        {
            FirmwareAvailability.UpdateAvailable when status.Latest is { } latest => new HandheldFirmwareState(status,
                HandheldFirmwareStage.Available, $"Version {latest.Version} is available."),
            // Offered only elsewhere, for example Windows Update: the note is the handoff.
            FirmwareAvailability.UpdateAvailable => new HandheldFirmwareState(status, HandheldFirmwareStage.Unknown,
                status.Note ?? "An update is available from the maker."),
            FirmwareAvailability.UpToDate => new HandheldFirmwareState(status, HandheldFirmwareStage.UpToDate, "Up to date."),
            _ => new HandheldFirmwareState(status, HandheldFirmwareStage.Unknown, status.Note ?? "The installed version is unknown.")
        };
    }

    private async Task InstallAsync(string componentId, string version, CancellationToken token)
    {
        var state = Snapshot().FirstOrDefault(item => item.Id == componentId);
        if (state is not { CanInstall: true, Status.Latest: { } package } || package.Version != version || _device() is not { } device
            || device.FirmwareProvider() is not { } provider)
        {
            return;
        }

        var folder = Path.Combine(PackageRoot, componentId + "-" + package.Version);
        var dispatched = false;
        try
        {
            if (InstallRefusal() is { } refusal)
            {
                throw new InvalidOperationException(refusal);
            }

            CleanPackageRoot();
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, package.FileName);
            Set(state with { Stage = HandheldFirmwareStage.Downloading, Detail = "Downloading from Acer…", Progress = 0 });
            await DownloadAsync(package, file, percent => Progress(state with
            {
                Stage = HandheldFirmwareStage.Downloading, Detail = "Downloading from Acer…", Progress = percent
            }), token).ConfigureAwait(false);
            Set(state with { Stage = HandheldFirmwareStage.Verifying, Detail = "Verifying the package…", Progress = 100 });
            if (package.Component == FirmwareComponent.Controller)
            {
                if (InstallRefusal() is { } late)
                {
                    throw new InvalidOperationException(late);
                }

                token.ThrowIfCancellationRequested();
                dispatched = true;
                Set(state with { Stage = HandheldFirmwareStage.Flashing, Detail = "Updating the controller…", Progress = 0 });
                Log.Info($"Firmware update: flashing controller {state.Status.InstalledVersion ?? "unknown"} -> {package.Version}.");
                var result = await device.RunWithRuntimeStoppedAsync(() => provider.FlashControllerAsync(package, file,
                    new Progress<int>(percent => Progress(state with
                    {
                        Stage = HandheldFirmwareStage.Flashing, Detail = "Updating the controller…", Progress = percent
                    })), CancellationToken.None), CancellationToken.None).ConfigureAwait(false);
                Log.Info($"Firmware update: controller flash {result.Outcome}: {result.Detail}");
                Set(result.Outcome switch
                {
                    FirmwareFlashOutcome.Confirmed => state with
                    {
                        Status = state.Status with
                        {
                            InstalledVersion = result.ObservedVersion, Availability = FirmwareAvailability.UpToDate
                        },
                        Stage = HandheldFirmwareStage.Updated, Detail = result.Detail, Progress = 100
                    },
                    FirmwareFlashOutcome.NotStarted => state with { Stage = HandheldFirmwareStage.Failed, Detail = result.Detail },
                    _ => state with
                    {
                        Status = state.Status with { Latest = null }, Stage = HandheldFirmwareStage.Failed, Detail = result.Detail
                    }
                });
                return;
            }

            var installer = PrepareBiosInstaller(file, folder);
            if (InstallRefusal() is { } beforeStart)
            {
                throw new InvalidOperationException(beforeStart);
            }

            token.ThrowIfCancellationRequested();
            dispatched = true;
            Log.Info($"Firmware update: starting Acer's BIOS installer {Path.GetFileName(installer)} for {package.Version}.");
            using var process = Process.Start(new ProcessStartInfo(installer)
            {
                UseShellExecute = true,
                WorkingDirectory = folder
            }) ?? throw new InvalidOperationException("Windows did not start Acer's installer.");
            Set(state with
            {
                Status = state.Status with { Latest = null },
                Stage = HandheldFirmwareStage.InstallerStarted,
                Detail = "Acer's installer is running. Follow its prompts; the device restarts to finish the update."
            });
            await BringForwardAsync(process).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn("Firmware update: " + error.Message);
            Set(state with
            {
                Status = dispatched ? state.Status with { Latest = null } : state.Status,
                Stage = HandheldFirmwareStage.Failed,
                Detail = dispatched
                    ? "The update's outcome is uncertain. Restart the device and check again before another attempt. " + error.Message
                    : token.IsCancellationRequested ? "Download cancelled. Nothing was changed." : error.Message
            });
        }
        finally
        {
            if (package.Component == FirmwareComponent.Controller || !dispatched)
            {
                DeleteFolder(folder);
            }
        }
    }

    private static async Task DownloadAsync(FirmwarePackage package, string file, Action<int> progress, CancellationToken token)
    {
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"WSGM/{UpdateChecker.CurrentVersion}");
        var size = package.Size ?? 0;
        await VerifiedDownload.WriteAsync(
            ct => http.GetAsync(package.Url, HttpCompletionOption.ResponseHeadersRead, ct),
            file, package.Sha256 ?? string.Empty, size, token,
            copied => progress(size > 0 ? (int)Math.Min(99, copied * 100 / size) : 0),
            TimeSpan.FromSeconds(60)).ConfigureAwait(false);
    }

    /// <summary>Extracts the package's one installer and checks it is signed by Acer's ODM.</summary>
    /// <returns>The verified installer path.</returns>
    /// <exception cref="InvalidDataException">The package is not a single signed installer.</exception>
    internal static string PrepareBiosInstaller(string archive, string folder)
    {
        string installer;
        using (var zip = ZipFile.OpenRead(archive))
        {
            var entries = zip.Entries.Where(entry => entry.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (entries.Length != 1 || entries[0].FullName != entries[0].Name || !DownloadClient.IsSafeAssetName(entries[0].Name))
            {
                throw new InvalidDataException("Acer's BIOS package does not contain exactly one installer.");
            }

            installer = Path.Combine(folder, entries[0].Name);
            entries[0].ExtractToFile(installer, overwrite: true);
        }

        using var handle = File.OpenHandle(installer, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var signature = Authenticode.Verify(installer, handle, AuthenticodeRevocation.ChainExcludingRoot, BiosSigner);
        if (signature.Outcome != AuthenticodeOutcome.Trusted)
        {
            throw new InvalidDataException($"Acer's BIOS installer is not signed by Acer ({signature.Outcome}); it was not started.");
        }

        return installer;
    }

    private static async Task BringForwardAsync(Process process)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false);
            try
            {
                process.Refresh();
                if (process.HasExited)
                {
                    return;
                }

                if (process.MainWindowHandle != 0)
                {
                    WindowFinder.ForceForeground(process.MainWindowHandle);
                    return;
                }
            }
            catch (InvalidOperationException)
            {
                return;
            }
        }
    }

    private static void CleanPackageRoot()
    {
        DeleteFolder(PackageRoot);
    }

    private static void DeleteFolder(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Log.Warn("Firmware package cleanup: " + error.Message);
        }
    }

    private void Set(HandheldFirmwareState state)
    {
        lock (_gate)
        {
            _state = [.. _state.Select(item => item.Id == state.Id ? state : item)];
        }

        Publish();
    }

    private void Progress(HandheldFirmwareState state)
    {
        lock (_gate)
        {
            _state = [.. _state.Select(item => item.Id == state.Id ? state : item)];
        }

        _post(() => ProgressChanged?.Invoke());
    }

    private void Publish()
    {
        _post(() => Changed?.Invoke());
    }
}
