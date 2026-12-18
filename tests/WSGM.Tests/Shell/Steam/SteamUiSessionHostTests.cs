using System.Text.Json;
using SteamUiToolkit;
using WSGM.Core;
using WSGM.Device.Sdk.Glyphs;
using WSGM.Shell;
using WSGM.Testing;
using WSGM.Tests.Builders;
using WSGM.Tests.Fakes;
using static WSGM.Testing.AsyncConditions;

namespace WSGM.Tests.Shell;

public sealed class SteamUiSessionHostTests : IDisposable
{
    private readonly TemporaryConfigStore _config = new();

    /// <summary>
    ///     CEF on with every optional surface off, the state every production switch set starts from:
    ///     each other surface implies the host surfaces.
    /// </summary>
    private static SteamUiSurfaceSwitches HostOn { get; } = SteamUiSurfaceSwitches.Off with { HostSurfaces = true };

    public void Dispose()
    {
        _config.Dispose();
    }

    /// <summary>The backends a host needs, with every optional one absent and no hardware behind them.</summary>
    private SteamUiBackends Backends(PerformanceService performance)
    {
        FakeHybridCoreApi power = new();
        return new SteamUiBackends
        {
            Performance = performance,
            Profiles = PerformanceBuilders.Profiles(),
            Brightness = new NativeQamBrightnessService(() => false, () => null, _ => false,
                Timeout.InfiniteTimeSpan),
            Folds = new QuickAccessFolds(_config.Store.Context),
            PowerProfiles = new NativeQamPowerProfileService(new PowerSchemes(power)),
            HybridCores = new NativeQamHybridCoreService(power.Owner())
        };
    }

    [Fact]
    public async Task FirstSleepEdgeKeepsTheGameWhenLaterSuspendObservationsDisappearOrChange()
    {
        await using var transport = new SessionHostTransport();
        await using var performance = PerformanceBuilders.Service();
        var backends = Backends(performance);
        await using var host = new SteamUiSessionHost(transport, _ => Task.FromResult(true), backends);
        await performance.RunAsync(backends.Profiles, new PerformanceApplicationTarget("steam:42", 42, null));
        Assert.Equal(42u, host.CaptureGameBeforeSuspend());

        // Steam can retire or replace its foreground projection after the initial display-off edge.
        await performance.RunAsync(backends.Profiles, null);
        Assert.Equal(42u, host.CaptureGameBeforeSuspend());
        await performance.RunAsync(backends.Profiles, new PerformanceApplicationTarget("steam:7", 7, null));
        Assert.Equal(42u, host.CaptureGameBeforeSuspend());
    }

    [Fact]
    public async Task ADesktopApplicationIsNotRememberedAsASteamGameForWake()
    {
        await using var transport = new SessionHostTransport();
        await using var performance = PerformanceBuilders.Service();
        var backends = Backends(performance);
        await using var host = new SteamUiSessionHost(transport, _ => Task.FromResult(true), backends);
        await performance.RunAsync(backends.Profiles,
            new PerformanceApplicationTarget("process:editor.exe", null, "editor.exe"));
        Assert.Equal(0u, host.CaptureGameBeforeSuspend());
        await performance.RunAsync(backends.Profiles, new PerformanceApplicationTarget("steam:42", 42, null));
        Assert.Equal(42u, host.CaptureGameBeforeSuspend());
    }

    [Fact]
    public async Task EmittedBridgeConfigurationMatchesTheEmbeddedAsset()
    {
        await using var transport = new SessionHostTransport();
        await using var performance = PerformanceBuilders.Service();
        await using var host = new SteamUiSessionHost(transport, _ => Task.FromResult(true), Backends(performance));
        host.Apply(HostOn with { NativeQuickAccess = true });

        var expression = await transport.BridgeBootstrap.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var asset = SteamUiAssetCatalog.LoadNativeQamBootstrap();
        const string token = "__STEAM_UI_CONFIGURATION_JSON__";
        var index = asset.Source.IndexOf(token, StringComparison.Ordinal);
        Assert.True(index >= 0);
        var prefix = asset.Source[..index];
        var suffix = asset.Source[(index + token.Length)..];
        Assert.StartsWith(prefix, expression, StringComparison.Ordinal);
        Assert.EndsWith(suffix, expression, StringComparison.Ordinal);
        var configuration = expression.Substring(prefix.Length, expression.Length - prefix.Length - suffix.Length);
        using var document = JsonDocument.Parse(configuration);
        var root = document.RootElement;
        Assert.Equal(SteamUiBridgeHost.SchemaVersion, root.GetProperty("version").GetInt32());
        // The revision is the asset hash, followed on ESM clients by the hash of the binding plan set.
        Assert.StartsWith(asset.Sha256, root.GetProperty("assetHash").GetString(), StringComparison.Ordinal);
        Assert.Equal(SteamUiBridgeIdentity.Namespace, root.GetProperty("namespace").GetString());
        Assert.Equal(SteamUiBridgeIdentity.BindingName, root.GetProperty("binding").GetString());
        Assert.False(string.IsNullOrEmpty(root.GetProperty("vocabularyRevision").GetString()));
        var allowed = root.GetProperty("allowed");
        Assert.Equal("refused", allowed.GetProperty(SteamDownloadSort.PatchId)[0].GetString());
        Assert.Equal("toggleQuickAccess", allowed.GetProperty("wsgm.native-qam.shell")[0].GetString());
        Assert.True(allowed.TryGetProperty(SteamQuickAccessRowsSurface.PatchId, out _));
        Assert.True(allowed.TryGetProperty(SteamLightingZonesRow.PatchId, out _));
        Assert.False(allowed.TryGetProperty(SteamThemesSurface.PatchId, out _));

        // Optional fixture export for the attended harness; normal test runs write nothing.
        if (Environment.GetEnvironmentVariable("WSGM_QAM_CONFIGURATION") is { Length: > 0 } path)
        {
            Assert.True(Path.IsPathFullyQualified(path), "WSGM_QAM_CONFIGURATION must be an absolute path.");
            await File.WriteAllTextAsync(path, configuration);
        }
    }

    [Fact]
    public async Task ConcurrentDisposalSharesOneCompletion()
    {
        await using var transport = new SessionHostTransport();
        await using var performance = PerformanceBuilders.Service();
        var host = new SteamUiSessionHost(transport, _ => Task.FromResult(true), Backends(performance));

        var first = host.DisposeAsync().AsTask();
        var second = host.DisposeAsync().AsTask();

        Assert.Same(first, second);
        await first.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Same(first, host.DisposeAsync().AsTask());
    }

    [Fact]
    public async Task ClosedAdmissionCannotBeReopenedByALateApply()
    {
        await using var transport = new SessionHostTransport();
        await using var performance = PerformanceBuilders.Service();
        await using var host = new SteamUiSessionHost(transport, _ => Task.FromResult(true), Backends(performance));

        host.CloseAdmission();
        host.CloseAdmission();
        host.Apply(SteamUiSurfaceSwitches.Off with
        {
            NativeQuickAccess = true,
            HostSurfaces = true,
            DownloadSort = true,
            LibraryBadge = true
        });

        Assert.All(host.GetPatchSnapshots(), snapshot => Assert.False(snapshot.Enabled));
        Assert.False(transport.BridgeBootstrap.Task.IsCompleted);
    }

    [Fact]
    public async Task BridgeVocabularyComesFromTheDeclaredModulesIncludingQuickAccessRows()
    {
        await using var transport = new SessionHostTransport();
        await using var performance = PerformanceBuilders.Service();
        await using var host = new SteamUiSessionHost(transport, _ => Task.FromResult(true), Backends(performance));

        host.Apply(HostOn with { NativeQuickAccess = true });
        await transport.BridgeInstalled.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await WaitForAsync(() => transport.BridgeConfiguration is not null);

        Assert.Contains(
            "\"steam-ui.quick-access-rows\":[\"set\"]",
            transport.BridgeConfiguration,
            StringComparison.Ordinal);
        Assert.Contains(
            "\"steam-ui.lighting-zones\":[\"setLightingColor\"]",
            transport.BridgeConfiguration,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task ScreensaverRowsAreDeclaredOnlyWithASessionTimeoutOwnerAndRunWithoutQuickAccess()
    {
        await using var transport = new SessionHostTransport();
        await using var performance = PerformanceBuilders.Service();
        await using var without = new SteamUiSessionHost(transport, _ => Task.FromResult(true), Backends(performance));
        Assert.DoesNotContain(
            without.GetPatchSnapshots(),
            snapshot => snapshot.Id == SteamScreensaverSurface.PatchId);

        await using var screensaverTransport = new SessionHostTransport();
        await using var host = new SteamUiSessionHost(
            screensaverTransport,
            _ => Task.FromResult(true),
            Backends(performance) with
            {
                DisplayTimeouts = new DisplayTimeouts(new PowerSchemes(new UnusedPowerSchemeApi()), _ => 600,
                    (_, _) => true)
            });

        host.Apply(HostOn);
        await screensaverTransport.BridgeInstalled.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await WaitForAsync(() => screensaverTransport.BridgeConfiguration is not null);

        Assert.Contains(
            "\"steam-ui.screensaver\":[\"report\",\"setTimeout\"]",
            screensaverTransport.BridgeConfiguration,
            StringComparison.Ordinal);
        Assert.Contains(host.GetPatchSnapshots(), snapshot => snapshot.Id == SteamScreensaverSurface.PatchId);
    }

    [Fact]
    public async Task SharedContextGenerationCancelsInflightSemanticRequest()
    {
        await using var transport = new SessionHostTransport();
        await using var performance = PerformanceBuilders.Service();
        var requestStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var requestCancelled = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = new SteamUiSessionHost(
            transport,
            async cancellationToken =>
            {
                await using var registration = cancellationToken.Register(() => requestCancelled.TrySetResult());
                requestStarted.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return true;
            },
            Backends(performance));
        host.Apply(HostOn with { NativeQuickAccess = true });
        await transport.BridgeInstalled.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await WaitForAsync(() => host.GetPatchSnapshots().Any(snapshot =>
            snapshot is { Id: "steam-ui.bridge", State: SteamUiPatchState.Verified }));

        transport.EmitToggleRequest();
        await requestStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));
        transport.AdvanceGeneration(SteamUiTargetRole.SharedJsContext);

        await requestCancelled.Task.WaitAsync(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task SharedContextGenerationQueuesDownloadPatchResynchronization()
    {
        await using var transport = new SessionHostTransport();
        await using var performance = PerformanceBuilders.Service();
        await using var host = new SteamUiSessionHost(transport, _ => Task.FromResult(true), Backends(performance));

        host.Apply(HostOn with { DownloadSort = true });
        await transport.FirstDownloadInstall.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await WaitForAsync(() => host.GetPatchSnapshots().Any(snapshot =>
            snapshot is { Id: "wsgm.download-sort", State: SteamUiPatchState.Verified }));

        transport.AdvanceGeneration(SteamUiTargetRole.SharedJsContext);

        await transport.SecondDownloadInstall.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await WaitForAsync(() => host.GetPatchSnapshots().Any(snapshot =>
            snapshot is { Id: "wsgm.download-sort", State: SteamUiPatchState.Verified }));
    }

    [Fact]
    public async Task MainWindowGenerationQueuesGlyphPatchResynchronization()
    {
        await using var transport = new SessionHostTransport();
        await using var performance = PerformanceBuilders.Service();
        await using var host = new SteamUiSessionHost(transport, _ => Task.FromResult(true), Backends(performance));
        var profile = new ImportedGlyphProfile
        {
            Manifest = new GlyphProfileManifest
            {
                SchemaVersion = 1,
                ProfileId = "fixture",
                DisplayName = "Fixture",
                Revision = 1,
                SourceRevision = "fixture",
                NoticePath = "NOTICE.txt",
                Controls =
                [
                    new GlyphControlMapping
                    {
                        Control = GlyphControlId.FaceSouth,
                        Presence = GlyphControlPresence.Present
                    }
                ]
            },
            Assets = new Dictionary<string, ImportedGlyphAsset>()
        };

        host.Apply(SteamUiSurfaceSwitches.Off with { Glyphs = true, GlyphProfile = profile });
        await transport.FirstGlyphInstall.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await WaitForAsync(() => host.GetPatchSnapshots().Any(snapshot =>
            snapshot is { Id: SteamInputGlyphStylePatch.PatchId, State: SteamUiPatchState.Verified }));
        Assert.Contains("style.dataset.wsgmRevision=revision", transport.GlyphInstallationExpression,
            StringComparison.Ordinal);
        Assert.Contains("style.dataset.wsgmRevision!==expectedRevision", transport.GlyphVerificationExpression,
            StringComparison.Ordinal);
        Assert.DoesNotContain("data:image", transport.GlyphVerificationExpression, StringComparison.Ordinal);

        transport.AdvanceGeneration(SteamUiTargetRole.MainWindow);

        await transport.SecondGlyphInstall.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await WaitForAsync(() => host.GetPatchSnapshots().Any(snapshot =>
            snapshot is { Id: SteamInputGlyphStylePatch.PatchId, State: SteamUiPatchState.Verified }));
    }

    [Fact]
    public async Task NativeDisableCoversWholeRegistryButLeavesDownloadSortAndItsBridgeEnabled()
    {
        // Download sort registers its transform on the toolkit's shared JSX-runtime claim, which the
        // bridge serves, so the bridge outlives native Quick Access with it.
        await using var transport = new SessionHostTransport();
        await using var performance = PerformanceBuilders.Service();
        await using var host = new SteamUiSessionHost(transport, _ => Task.FromResult(true), Backends(performance));
        var downloadSort = HostOn with { DownloadSort = true };
        host.Apply(downloadSort);
        var withoutNative = EnabledPatchIds(host);
        host.Apply(downloadSort with { NativeQuickAccess = true });
        var withNative = EnabledPatchIds(host);

        host.Apply(downloadSort);

        var snapshots = host.GetPatchSnapshots();
        Assert.True(snapshots.Single(snapshot => snapshot.Id == "wsgm.download-sort").Enabled);
        Assert.True(snapshots.Single(snapshot => snapshot.Id == SteamUiBridgePatch.PatchId).Enabled);
        Assert.True(withNative.Count > withoutNative.Count);
        Assert.Equal(withoutNative, EnabledPatchIds(host));
    }

    [Fact]
    public async Task SurfaceObservationSurvivesNativeRowDisableAndStopsWithCef()
    {
        await using var transport = new SessionHostTransport();
        await using var performance = PerformanceBuilders.Service();
        await using var host = new SteamUiSessionHost(transport, _ => Task.FromResult(true), Backends(performance));
        var observation = HostOn;
        host.Apply(observation);
        host.Apply(observation with { NativeQuickAccess = true });
        host.Apply(observation);
        Assert.True(host.GetPatchSnapshots().Single(snapshot => snapshot.Id == "steam-ui.overlay-activation").Enabled);
        await host.DisableAsync();
        Assert.False(host.GetPatchSnapshots().Single(snapshot => snapshot.Id == "steam-ui.overlay-activation").Enabled);
    }

    [Fact]
    public async Task StorageSurfaceIsDeclaredOnlyWithABridgeBehindIt()
    {
        await using var transport = new SessionHostTransport();
        await using var performance = PerformanceBuilders.Service();
        using var drives = new RemovableDriveManager();
        var bridge = new SteamStorageBridge(drives, new SdFormatManager(_config.Store, () => []), () => false,
            () => []);
        await using var host = new SteamUiSessionHost(
            transport, _ => Task.FromResult(true), Backends(performance) with { Storage = bridge });

        host.Apply(HostOn with { NativeQuickAccess = true });
        await transport.BridgeInstalled.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await WaitForAsync(() => transport.BridgeConfiguration is not null);

        // The gate and the command vocabulary both reach the client, which is what a session
        // holding a bridge but never declaring the module would not do — the failure this covers.
        Assert.Contains(
            "\"steam-ui.storage\":[\"adopt\",\"unmount\",\"eject\",\"format\",\"trimall\"]",
            transport.BridgeConfiguration,
            StringComparison.Ordinal);
        Assert.Contains(
            host.GetPatchSnapshots(), snapshot => snapshot.Id == SteamStorageSurface.PatchId);
    }

    [Fact]
    public async Task StorageSurfaceIsAbsentWithoutOne()
    {
        await using var transport = new SessionHostTransport();
        await using var performance = PerformanceBuilders.Service();
        await using var host = new SteamUiSessionHost(transport, _ => Task.FromResult(true), Backends(performance));

        host.Apply(HostOn with { NativeQuickAccess = true });
        await transport.BridgeInstalled.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await WaitForAsync(() => transport.BridgeConfiguration is not null);

        // Overlay-test owns no storage managers. Installing the gate there would revive Steam's
        // pages onto a backend that cannot answer them. The asset always carries the gate's source,
        // so what says whether the surface exists is the command vocabulary, not the text.
        Assert.DoesNotContain(
            "\"steam-ui.storage\":[", transport.BridgeConfiguration, StringComparison.Ordinal);
        Assert.DoesNotContain(
            host.GetPatchSnapshots(), snapshot => snapshot.Id == SteamStorageSurface.PatchId);
    }

    [Fact]
    public async Task LibraryBadgeSurfaceIsDeclaredAndFollowsItsOwnSwitch()
    {
        await using var transport = new SessionHostTransport();
        await using var performance = PerformanceBuilders.Service();
        await using var host = new SteamUiSessionHost(transport, _ => Task.FromResult(true), Backends(performance));

        // The badge belongs to the card manager, not to native Quick Access: it comes up on its
        // own switch with Quick Access off, and its layout report is in the vocabulary.
        host.Apply(HostOn with { LibraryBadge = true });
        await transport.BridgeInstalled.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await WaitForAsync(() => transport.BridgeConfiguration is not null);

        var asset = SteamUiAssetCatalog.LoadNativeQamBootstrap().Source;
        const string configurationToken = "__STEAM_UI_CONFIGURATION_JSON__";
        var configurationStart = asset.IndexOf(configurationToken, StringComparison.Ordinal);
        Assert.True(configurationStart >= 0);
        var suffixLength = asset.Length - configurationStart - configurationToken.Length;
        var bootstrap = transport.BridgeConfiguration!;
        using var configuration = JsonDocument.Parse(bootstrap.Substring(configurationStart,
            bootstrap.Length - configurationStart - suffixLength));
        Assert.Equal(SteamLibraryBadgeSurface.Commands, configuration.RootElement.GetProperty("allowed")
            .GetProperty(SteamLibraryBadgeSurface.PatchId).EnumerateArray().Select(command => command.GetString()));
        var badge = Assert.Single(
            host.GetPatchSnapshots(), snapshot => snapshot.Id == SteamLibraryBadgeSurface.PatchId);
        Assert.NotEqual(SteamUiPatchState.Disabled, badge.State);
    }

    [Fact]
    public async Task HomeCarouselSurfaceIsDeclaredAndFollowsItsOwnSwitch()
    {
        await using var transport = new SessionHostTransport();
        await using var performance = PerformanceBuilders.Service();
        await using var host = new SteamUiSessionHost(transport, _ => Task.FromResult(true), Backends(performance));

        // The carousel is its own switch, independent of native Quick Access, and its report is in
        // the vocabulary the bridge allows.
        host.Apply(HostOn with { HomeCarousel = true });
        await transport.BridgeInstalled.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await WaitForAsync(() => transport.BridgeConfiguration is not null);

        Assert.Contains(
            "\"steam-ui.home-carousel\":[\"report\"]",
            transport.BridgeConfiguration,
            StringComparison.Ordinal);
        var carousel = Assert.Single(
            host.GetPatchSnapshots(), snapshot => snapshot.Id == SteamHomeCarouselSurface.PatchId);
        Assert.NotEqual(SteamUiPatchState.Disabled, carousel.State);
    }

    [Fact]
    public async Task RouterReturnsExplicitSuccessAndMalformedPayloadRefusal()
    {
        await using var transport = new RoutingTransport();
        await using var performance = PerformanceBuilders.Service();
        var toggles = 0;
        await using var host = new SteamUiSessionHost(
            transport,
            _ =>
            {
                toggles++;
                return Task.FromResult(true);
            },
            Backends(performance));
        host.Apply(HostOn with { NativeQuickAccess = true });
        await WaitForAsync(() => host.GetPatchSnapshots().Any(snapshot =>
            snapshot is { Id: "steam-ui.bridge", State: SteamUiPatchState.Verified }));

        transport.EmitRequest(
            "wsgm.native-qam.shell",
            "toggleQuickAccess",
            1,
            1,
            null);
        await WaitForAsync(() => transport.Responses.Count >= 1);
        transport.EmitRequest(
            SteamQuickAccessRowsSurface.PatchId,
            "set",
            2,
            1,
            new { key = "power.sustained" });
        await WaitForAsync(() => transport.Responses.Count >= 2);

        Assert.Equal(1, toggles);
        Assert.True(transport.Responses[0].GetProperty("ok").GetBoolean());
        Assert.False(transport.Responses[1].GetProperty("ok").GetBoolean());
        Assert.Equal(
            "The Quick Access row payload is invalid.",
            transport.Responses[1].GetProperty("error").GetString());
    }

    [Fact]
    public async Task CancelStopsInflightWorkAndTheNextRequestStillCompletes()
    {
        await using var transport = new RoutingTransport();
        await using var performance = PerformanceBuilders.Service();
        var firstStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var firstCancelled = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var routeDeadline = TimeSpan.FromSeconds(2);
        await using var host = new SteamUiSessionHost(
            transport,
            async cancellationToken =>
            {
                if (Interlocked.Increment(ref calls) > 1)
                {
                    return true;
                }

                await using var registration = cancellationToken.Register(() => firstCancelled.TrySetResult());
                firstStarted.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return false;
            },
            Backends(performance));
        host.Apply(HostOn with { NativeQuickAccess = true });
        await WaitForAsync(() => host.GetPatchSnapshots().Any(snapshot =>
            snapshot is { Id: "steam-ui.bridge", State: SteamUiPatchState.Verified }));

        transport.EmitRequest(
            "wsgm.native-qam.shell",
            "toggleQuickAccess",
            1,
            1,
            null);
        await firstStarted.Task.WaitAsync(routeDeadline);
        transport.EmitRequest(
            "wsgm.native-qam.shell",
            "toggleQuickAccess",
            1,
            1,
            null,
            "cancel");
        await firstCancelled.Task.WaitAsync(routeDeadline);

        transport.EmitRequest(
            "wsgm.native-qam.shell",
            "toggleQuickAccess",
            2,
            2,
            null);
        await WaitForAsync(() => transport.Responses.Any(response =>
            response.GetProperty("sequence").GetInt64() == 2));

        Assert.Equal(2, calls);
        Assert.DoesNotContain(
            transport.Responses,
            response => response.GetProperty("sequence").GetInt64() == 1);
    }

    private static IReadOnlyList<string> EnabledPatchIds(SteamUiSessionHost host)
    {
        return
            [.. host.GetPatchSnapshots().Where(snapshot => snapshot.Enabled).Select(snapshot => snapshot.Id).Order()];
    }

    private sealed class SessionHostTransport : ISteamUiTransport
    {
        private readonly Dictionary<SteamUiTargetRole, SteamUiGenerations> _generations = new()
        {
            [SteamUiTargetRole.SharedJsContext] = new SteamUiGenerations(1, 1, 1, 1, 1, 1),
            [SteamUiTargetRole.MainWindow] = new SteamUiGenerations(1, 1, 1, 1, 1, 1)
        };

        private string? _bridgeConfiguration;
        private int _downloadInstallations;
        private string? _glyphInstallationExpression;
        private int _glyphInstallations;
        private string? _glyphVerificationExpression;

        internal TaskCompletionSource BridgeInstalled { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        internal TaskCompletionSource FirstDownloadInstall { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        internal TaskCompletionSource SecondDownloadInstall { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        internal TaskCompletionSource FirstGlyphInstall { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        internal TaskCompletionSource SecondGlyphInstall { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        internal string? BridgeConfiguration => Volatile.Read(ref _bridgeConfiguration);

        internal TaskCompletionSource<string> BridgeBootstrap { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        internal string GlyphInstallationExpression => Volatile.Read(ref _glyphInstallationExpression)!;

        internal string GlyphVerificationExpression => Volatile.Read(ref _glyphVerificationExpression)!;

        public event EventHandler<SteamUiNotification>? NotificationReceived;

        public event EventHandler<SteamUiTransportSnapshot>? GenerationChanged;

        public ValueTask<IAsyncDisposable> SubscribeAsync(
            SteamUiTargetRole role,
            CancellationToken cancellationToken = default)
        {
            return ValueTask.FromResult<IAsyncDisposable>(new Lease());
        }

        public Task<SteamUiEvaluationResult> EvaluateAsync(
            SteamUiTargetRole role,
            string expression,
            TimeSpan timeout,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (expression.Contains("\"allowed\":", StringComparison.Ordinal))
            {
                Volatile.Write(ref _bridgeConfiguration, expression);
                BridgeBootstrap.TrySetResult(expression);
            }

            string value;
            if (expression.Contains("steam_ui_bridge_probe_", StringComparison.Ordinal))
            {
                value = "{\"react\":1}";
            }
            else if (expression.Contains("version:b&&b.version", StringComparison.Ordinal))
            {
                value = "{\"ok\":true,\"version\":1}";
            }
            else if (expression.Contains("absent:!window.__steamUi", StringComparison.Ordinal))
            {
                value = "{\"absent\":true}";
            }
            else if (expression.Contains("generation replaced", StringComparison.Ordinal)
                     && expression.Contains("nativeComponents", StringComparison.Ordinal))
            {
                value = "{\"ok\":true}";
            }
            else if (expression.Contains("bridge.probe()", StringComparison.Ordinal))
            {
                // Every gate's probe is its own bridge.probe() answer.
                value = "{\"ok\":true,\"outcome\":\"ready\"}";
            }
            else if (expression.Contains("wsgmDownloadSort", StringComparison.Ordinal))
            {
                if (expression.Contains("bridge.install()", StringComparison.Ordinal))
                {
                    var count = Interlocked.Increment(ref _downloadInstallations);
                    (count == 1 ? FirstDownloadInstall : SecondDownloadInstall).TrySetResult();
                }

                value = "{\"ok\":true}";
            }
            else if (expression.Contains("styleSheets", StringComparison.Ordinal)
                     && expression.Contains("rowClass", StringComparison.Ordinal)
                     && expression.Contains("logoClass", StringComparison.Ordinal))
            {
                value = "{\"ok\":true,\"rowClass\":true,\"logoClass\":true}";
            }
            else if (expression.Contains("document.head.append(style)", StringComparison.Ordinal))
            {
                Volatile.Write(ref _glyphInstallationExpression, expression);
                var count = Interlocked.Increment(ref _glyphInstallations);
                (count == 1 ? FirstGlyphInstall : SecondGlyphInstall).TrySetResult();
                value = "{\"ok\":true}";
            }
            else if (expression.Contains("ruleCount", StringComparison.Ordinal)
                     || expression.Contains("style.'+owned", StringComparison.Ordinal))
            {
                if (expression.Contains("ruleCount", StringComparison.Ordinal))
                {
                    Volatile.Write(ref _glyphVerificationExpression, expression);
                }

                value = "{\"ok\":true}";
            }
            else
            {
                value = "{}";
            }

            return Task.FromResult(new SteamUiEvaluationResult(
                SteamUiDispatch.Answered,
                value,
                null,
                _generations[role]));
        }

        public Task SetRuntimeBindingAsync(
            SteamUiTargetRole role,
            string bindingName,
            bool installed,
            TimeSpan timeout,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (installed)
            {
                BridgeInstalled.TrySetResult();
            }

            return Task.CompletedTask;
        }

        public IReadOnlyList<SteamUiTransportSnapshot> GetSnapshots()
        {
            return
            [
                .. _generations.Select(pair => new SteamUiTransportSnapshot(
                    pair.Key,
                    SteamUiTransportHealth.Ready,
                    pair.Value,
                    "fixture-" + pair.Key,
                    null,
                    0,
                    1))
            ];
        }

        public ValueTask DisposeAsync()
        {
            return ValueTask.CompletedTask;
        }

        internal void AdvanceGeneration(SteamUiTargetRole role)
        {
            var next = _generations[role] with
            {
                Session = _generations[role].Session + 1,
                Document = _generations[role].Document + 1
            };
            _generations[role] = next;
            GenerationChanged?.Invoke(this, Snapshot(role));
        }

        internal void EmitToggleRequest()
        {
            var generation = _generations[SteamUiTargetRole.SharedJsContext];
            var payload = JsonSerializer.Serialize(new
            {
                version = 1,
                type = "request",
                patchId = "wsgm.native-qam.shell",
                command = "toggleQuickAccess",
                sequence = 1,
                actionGeneration = 1,
                contextGeneration = generation.ExecutionContext,
                documentGeneration = generation.Document,
                payload = (object?)null
            });
            var parameters = JsonSerializer.Serialize(new
            {
                name = "__steamUiBridge_v1_7b24d11c",
                payload
            });
            NotificationReceived?.Invoke(this, new SteamUiNotification(
                SteamUiTargetRole.SharedJsContext,
                "Runtime.bindingCalled",
                parameters,
                generation));
        }

        private SteamUiTransportSnapshot Snapshot(SteamUiTargetRole role)
        {
            return new SteamUiTransportSnapshot(
                role,
                SteamUiTransportHealth.Ready,
                _generations[role],
                "fixture-" + role,
                null,
                0,
                1);
        }

        private sealed class Lease : IAsyncDisposable
        {
            public ValueTask DisposeAsync()
            {
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class RoutingTransport : ISteamUiTransport
    {
        private readonly Dictionary<SteamUiTargetRole, SteamUiGenerations> _generations = new()
        {
            [SteamUiTargetRole.SharedJsContext] = new SteamUiGenerations(1, 1, 1, 1, 1, 1),
            [SteamUiTargetRole.MainWindow] = new SteamUiGenerations(1, 1, 1, 1, 1, 1)
        };

        private readonly Lock _responseGate = new();
        private readonly List<JsonElement> _responses = [];

        internal bool BridgeHandshakeSucceeds { get; } = true;

        internal IReadOnlyList<JsonElement> Responses
        {
            get
            {
                lock (_responseGate)
                {
                    return [.. _responses];
                }
            }
        }

        public event EventHandler<SteamUiNotification>? NotificationReceived;

        public event EventHandler<SteamUiTransportSnapshot>? GenerationChanged;

        public ValueTask<IAsyncDisposable> SubscribeAsync(
            SteamUiTargetRole role,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<IAsyncDisposable>(new Lease());
        }

        public Task<SteamUiEvaluationResult> EvaluateAsync(
            SteamUiTargetRole role,
            string expression,
            TimeSpan timeout,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CaptureResponse(expression);
            string value;
            if (!BridgeHandshakeSucceeds
                && expression.Contains("maximumPending", StringComparison.Ordinal))
            {
                value = "{\"ok\":false}";
            }
            else if (expression.Contains("steam_ui_bridge_probe_", StringComparison.Ordinal))
            {
                value = "{\"react\":1}";
            }
            else if (expression.Contains("steam_ui_", StringComparison.Ordinal)
                     && expression.Contains("_probe_", StringComparison.Ordinal))
            {
                value = "{\"performanceActions\":1,\"controllerPresentation\":1,"
                        + "\"tdpAvailability\":1,\"tdpComponent\":1,\"profileProjection\":1,"
                        + "\"tdpPresentation\":1,\"performanceRoot\":1,\"nativeFields\":1,"
                        + "\"nativeLayout\":1,\"localization\":1,\"react\":1}";
            }
            else if (expression.Contains("version:b&&b.version", StringComparison.Ordinal))
            {
                value = "{\"ok\":true,\"version\":1}";
            }
            else if (expression.Contains("absent:!window.__steamUi", StringComparison.Ordinal))
            {
                value = "{\"absent\":true}";
            }
            else if (expression.Contains("generation replaced", StringComparison.Ordinal)
                     && expression.Contains("nativeComponents", StringComparison.Ordinal))
            {
                value = "{\"ok\":true}";
            }
            else if (expression.Contains("bridge.probe()", StringComparison.Ordinal))
            {
                // Every gate's probe is its own bridge.probe() answer.
                value = "{\"ok\":true,\"outcome\":\"ready\"}";
            }
            else
            {
                value = "{\"ok\":true}";
            }

            return Task.FromResult(new SteamUiEvaluationResult(
                SteamUiDispatch.Answered,
                value,
                null,
                _generations[role]));
        }

        public Task SetRuntimeBindingAsync(
            SteamUiTargetRole role,
            string bindingName,
            bool installed,
            TimeSpan timeout,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }

        public IReadOnlyList<SteamUiTransportSnapshot> GetSnapshots()
        {
            return
            [
                .. _generations.Select(pair => new SteamUiTransportSnapshot(
                    pair.Key,
                    SteamUiTransportHealth.Ready,
                    pair.Value,
                    "fixture-" + pair.Key,
                    null,
                    0,
                    1))
            ];
        }

        public ValueTask DisposeAsync()
        {
            return ValueTask.CompletedTask;
        }

        internal void EmitRequest(
            string patchId,
            string command,
            long sequence,
            long actionGeneration,
            object? payload,
            string type = "request")
        {
            var generation = _generations[SteamUiTargetRole.SharedJsContext];
            var envelope = JsonSerializer.Serialize(new
            {
                version = SteamUiBridgeHost.SchemaVersion,
                type,
                patchId,
                command,
                sequence,
                actionGeneration,
                contextGeneration = generation.ExecutionContext,
                documentGeneration = generation.Document,
                payload
            });
            var parameters = JsonSerializer.Serialize(new
            {
                name = "__steamUiBridge_v1_7b24d11c",
                payload = envelope
            });
            NotificationReceived?.Invoke(this, new SteamUiNotification(
                SteamUiTargetRole.SharedJsContext,
                "Runtime.bindingCalled",
                parameters,
                generation));
        }

        internal void AdvanceSharedGeneration()
        {
            const SteamUiTargetRole role = SteamUiTargetRole.SharedJsContext;
            _generations[role] = _generations[role] with
            {
                ExecutionContext = _generations[role].ExecutionContext + 1,
                Document = _generations[role].Document + 1
            };
            var generation = _generations[role];
            GenerationChanged?.Invoke(this, new SteamUiTransportSnapshot(
                role,
                SteamUiTransportHealth.Ready,
                generation,
                "fixture-" + role,
                null,
                0,
                1));
        }

        private void CaptureResponse(string expression)
        {
            const string marker = "JSON.parse(";
            var start = expression.IndexOf(marker, StringComparison.Ordinal);
            if (start < 0)
            {
                return;
            }

            start += marker.Length;
            if (start >= expression.Length || expression[start] != '"')
            {
                return;
            }

            var escaped = false;
            for (var index = start + 1; index < expression.Length; index++)
            {
                var character = expression[index];
                if (!escaped && character == '"')
                {
                    var json = JsonSerializer.Deserialize<string>(expression[start..(index + 1)]);
                    if (json is null)
                    {
                        return;
                    }

                    using var document = JsonDocument.Parse(json);
                    if (!document.RootElement.TryGetProperty("type", out var type)
                        || type.GetString() != "response")
                    {
                        return;
                    }

                    lock (_responseGate)
                    {
                        _responses.Add(document.RootElement.Clone());
                    }

                    return;
                }

                escaped = !escaped && character == '\\';
            }
        }

        private sealed class Lease : IAsyncDisposable
        {
            public ValueTask DisposeAsync()
            {
                return ValueTask.CompletedTask;
            }
        }
    }
}
