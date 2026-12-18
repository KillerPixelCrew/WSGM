using System.Diagnostics;
using WSGM.Core;
using WSGM.Device.Sdk.Lifecycle;
using WSGM.Input;
using WSGM.Shell;
using WSGM.Tests.Fakes;
using WSGM.Tests.Input;
using static WSGM.Tests.Builders.ControllerBuilders;
using CanonicalButtons = LibHandheld.Contracts.CanonicalButtons;
using CanonicalControllerSample = LibHandheld.Contracts.CanonicalControllerSample;
using PhysicalDeviceIdentity = LibHandheld.Contracts.PhysicalDeviceIdentity;

namespace WSGM.Tests.Shell;

public sealed class ControllerManagerTests
{
    private const string HostApplication = @"C:\Program Files\WSGM\WSGM.exe";

    [Fact]
    public async Task ModernStandbyUnplugsOnlyTheVirtualPadAndRestoresTheCurrentGameTarget()
    {
        Harness harness = new();
        await using var manager = harness.Manager;
        var selection = Enabled(ManagedControllerTarget.Xbox360,
            Override("steam:70", ManagedControllerTarget.DualShock4));
        await manager.StartAsync(selection, [Device()], null, null, CancellationToken.None);
        Assert.True(await manager.Forwarding.RouteAsync(Sample(CanonicalButtons.A), CancellationToken.None));

        await manager.SetDisplaySleepingAsync(true, true, selection, null, null, CancellationToken.None);
        await manager.ApplyRunningApplicationAsync(Running(applicationId: "steam:70"), CancellationToken.None);
        await manager.StartAsync(selection, [Device()], "steam:70", null, CancellationToken.None);
        Assert.Contains("remove:1", harness.Backend.Operations);
        Assert.Single(harness.Backend.Operations, operation => operation.StartsWith("create:"));
        Assert.Contains(Device().InstancePath, harness.HidHide.Devices);
        Assert.False(await manager.Forwarding.RouteAsync(Sample(CanonicalButtons.A), CancellationToken.None));

        await manager.SetDisplaySleepingAsync(false, true, selection, "steam:70", null, CancellationToken.None);
        await manager.SetDisplaySleepingAsync(false, true, selection, "steam:70", null, CancellationToken.None);

        Assert.Contains(Device().InstancePath, harness.HidHide.Devices);
        Assert.Equal(ControllerManagementState.Active, manager.State);
        Assert.Equal(ManagedControllerTarget.DualShock4, manager.Snapshot().Target);
        Assert.Single(harness.Backend.Operations, operation => operation == "create:2:neutral");
        Assert.True(await manager.Forwarding.RouteAsync(Sample(CanonicalButtons.None), CancellationToken.None));
    }

    [Fact]
    public async Task ManagementReleasedDuringModernStandbyDoesNotReattachOnWake()
    {
        Harness harness = new();
        await using var manager = harness.Manager;
        var selection = Enabled(ManagedControllerTarget.Xbox360);
        await StartActiveAsync(manager);
        await manager.SetDisplaySleepingAsync(true, true, selection, null, null, CancellationToken.None);
        await manager.ReleaseAsync(HandoffScope.FullDeactivation, _ => Task.CompletedTask, Deadline.Never,
            CancellationToken.None);

        await manager.SetDisplaySleepingAsync(false, false, selection, null, null, CancellationToken.None);

        Assert.Equal(ControllerManagementState.Off, manager.State);
        Assert.Single(harness.Backend.Operations, operation => operation.StartsWith("create:"));
        Assert.False(harness.HidHide.Active);
    }

    [Fact]
    public async Task UnconfirmedModernStandbyRemovalDoesNotCreateASecondControllerOnWake()
    {
        Harness harness = new();
        await using var manager = harness.Manager;
        var selection = Enabled(ManagedControllerTarget.Xbox360);
        await StartActiveAsync(manager);
        harness.Backend.RemovalConfirmed = false;
        List<string> faults = [];
        manager.TargetLost += faults.Add;

        await manager.SetDisplaySleepingAsync(true, true, selection, null, null, CancellationToken.None);
        Assert.Empty(faults);
        await manager.SetDisplaySleepingAsync(false, true, selection, null, null, CancellationToken.None);

        Assert.Single(faults);
        Assert.Equal(ControllerManagementState.Faulted, manager.State);
        Assert.Single(harness.Backend.Operations, operation => operation.StartsWith("create:"));
    }

    [Fact]
    public async Task MotionIsWantedWhileADeckConsumerAsks()
    {
        Harness harness = new();
        await using var manager = harness.Manager;
        List<bool> changes = [];
        manager.MotionWantedChanged += changes.Add;

        await manager.StartAsync(Enabled(ManagedControllerTarget.SteamDeckComposite), [Device()], null, null,
            CancellationToken.None);
        Assert.False(manager.MotionWanted);
        harness.Backend.RequestMotion(true);
        Assert.True(manager.MotionWanted);
        harness.Backend.RequestMotion(false);
        Assert.False(manager.MotionWanted);

        Assert.Equal([true, false], changes);
    }

    [Theory]
    [InlineData(ManagedControllerTarget.DualShock4)]
    [InlineData(ManagedControllerTarget.DualSense)]
    [InlineData(ManagedControllerTarget.DualSenseEdge)]
    public async Task ActivePlayStationTargetsWantMotionWithoutAConsumerRequest(ManagedControllerTarget target)
    {
        Harness harness = new();
        await using var manager = harness.Manager;

        await manager.StartAsync(Enabled(target), [Device()], null, null, CancellationToken.None);

        Assert.Equal(target, manager.Snapshot().Target);
        Assert.True(manager.MotionWanted);
        harness.Backend.RequestMotion(false);
        Assert.True(manager.MotionWanted);
    }

    [Fact]
    public async Task AnXboxTargetNeverWantsMotion()
    {
        Harness harness = new();
        await using var manager = harness.Manager;
        await StartActiveAsync(manager);

        harness.Backend.RequestMotion(true);

        Assert.False(manager.MotionWanted);
    }

    [Fact]
    public async Task AThrowingStatusSubscriberCannotKeepTheReleaseGateHeld()
    {
        Harness harness = new();
        await using var manager = harness.Manager;
        await StartActiveAsync(manager);
        Action<ControllerManagerStatus> throwing = _ => throw new InvalidOperationException("fixture status failure");
        manager.StatusChanged += throwing;
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => manager.ReleaseAsync(
                HandoffScope.FullDeactivation, _ => Task.CompletedTask,
                Deadline.After(TimeSpan.FromSeconds(1)), CancellationToken.None));
        }
        finally
        {
            manager.StatusChanged -= throwing;
        }

        var releasedAgain = false;
        await manager.ReleaseAsync(HandoffScope.FullDeactivation, _ =>
        {
            releasedAgain = true;
            return Task.CompletedTask;
        }, Deadline.After(TimeSpan.FromSeconds(1)), CancellationToken.None);

        Assert.True(releasedAgain);
        Assert.False(harness.HidHide.Active);
    }

    [Fact]
    public async Task ATargetFaultReleasePublishesOneFaultedStatusAndShowsThePadOnce()
    {
        Harness harness = new();
        await using var manager = harness.Manager;
        await StartActiveAsync(manager);
        harness.HidHide.Calls.Clear();
        List<ControllerManagerStatus> statuses = [];
        manager.StatusChanged += statuses.Add;

        await manager.ReleaseAsync(HandoffScope.ControllerOnly, _ => Task.CompletedTask,
            Deadline.After(TimeSpan.FromSeconds(1)), CancellationToken.None, faultDetail: "fixture target lost");

        var status = Assert.Single(statuses);
        Assert.Equal(ControllerManagementState.Faulted, status.State);
        Assert.Equal("fixture target lost", status.Detail);
        Assert.Equal(1, harness.HidHide.Calls.Count(call => call == "cloak:False"));
    }

    [Fact]
    public async Task TheSameTargetKindPublishesTheNewProfileSourceWithoutAStatusTransition()
    {
        Harness harness = new();
        await using var manager = harness.Manager;
        await manager.StartAsync(Enabled(ManagedControllerTarget.Xbox360,
            Override("steam:70", ManagedControllerTarget.Xbox360)), [Device()], null, null, CancellationToken.None);
        var notifications = 0;
        manager.StatusChanged += _ => notifications++;

        await manager.ApplyRunningApplicationAsync(Running(applicationId: "steam:70"), CancellationToken.None);

        var status = manager.Snapshot();
        Assert.Equal(ControllerManagementState.Active, status.State);
        Assert.Equal(ManagedControllerTarget.Xbox360, status.Target);
        Assert.Equal(ProfileSource.Game, status.TargetSource);
        Assert.Equal("steam:70", status.ApplicationId);
        Assert.Equal(0, notifications);
        Assert.DoesNotContain("remove:1", harness.Backend.Operations);
    }

    [Fact]
    public async Task AnExpiredDisposalDeadlineStillShowsThePhysicalController()
    {
        Harness harness = new();
        await using var manager = harness.Manager;
        await StartActiveAsync(manager);

        await manager.DisposeAsync(Deadline.Expired);

        Assert.False(harness.HidHide.Active);
        Assert.Null(harness.Store.Ledger);
        Assert.Equal(ControllerManagementState.Off, manager.State);
    }

    [Fact]
    public async Task CancelledReleaseStillShowsThePhysicalControllerAndTurnsManagementOff()
    {
        Harness harness = new();
        await using var manager = harness.Manager;
        await StartActiveAsync(manager);
        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();

        await manager.ReleaseAsync(HandoffScope.FullDeactivation, _ => Task.CompletedTask,
            Deadline.Expired, cancelled.Token);

        Assert.False(harness.HidHide.Active);
        Assert.Empty(harness.HidHide.Devices);
        Assert.Null(harness.Store.Ledger);
        Assert.Equal(ControllerManagementState.Off, manager.State);
    }

    [Fact]
    public async Task DisposalStillShowsTheControllerWhenTheBackendThrows()
    {
        Harness harness = new();
        var manager = harness.Manager;
        await StartActiveAsync(manager);
        harness.Backend.DisposeFailure = new InvalidOperationException("backend disposal failed");

        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.DisposeAsync().AsTask());

        Assert.False(harness.HidHide.Active);
        Assert.Null(harness.Store.Ledger);
        Assert.Equal(ControllerManagementState.Off, manager.State);
    }

    [Fact]
    public async Task InterruptedCycleRecoveryShowsOnlyOwnedEntriesOnce()
    {
        Harness harness = new(existingDevices: ["another-owner"]);
        await using var manager = harness.Manager;
        await harness.Store.SaveAsync(new HidHideOwnershipLedger
        {
            Deltas = [new HidHideOwnedDelta { EntryKind = HidHideEntryKind.Device, Value = "crash-pad" }]
        }, CancellationToken.None);
        harness.HidHide.Devices.Add("crash-pad");

        await manager.RecoverPhysicalControllerAsync("integration off", CancellationToken.None);
        var writes = harness.HidHide.ListWrites;
        await manager.RecoverPhysicalControllerAsync("integration off", CancellationToken.None);

        Assert.Equal(writes, harness.HidHide.ListWrites);
        Assert.False(harness.HidHide.Active);
        Assert.Equal(["another-owner"], harness.HidHide.Devices);
        Assert.Null(harness.Store.Ledger);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARefusedSyntheticPulseDoesNotLatchIntoTheNextLiveSample(bool throws)
    {
        Harness harness = new();
        await using var manager = harness.Manager;
        await StartActiveAsync(manager);
        Assert.True(await manager.Forwarding.RouteAsync(Sample(CanonicalButtons.A), CancellationToken.None));
        if (throws)
        {
            harness.Backend.NextPublishFailure = new InvalidOperationException("route refused");
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                manager.Forwarding.PulseRearButtonAsync(1, CancellationToken.None));
        }
        else
        {
            harness.Backend.RejectNextPublish = true;
            Assert.False(await manager.Forwarding.PulseRearButtonAsync(1, CancellationToken.None));
        }

        await StartActiveAsync(manager);
        Assert.True(await manager.Forwarding.RouteAsync(Sample(CanonicalButtons.B), CancellationToken.None));

        Assert.Equal(CanonicalButtons.B, harness.Backend.LastPublished?.Buttons);
    }

    [Fact]
    public async Task DisabledSelectionStartsOffAndTouchesNoHidHideOrBackendState()
    {
        Harness harness = new();
        await using var manager = harness.Manager;

        var status = await manager.StartAsync(
            Disabled("Controller management is off."),
            [Device()],
            null,
            null,
            CancellationToken.None);

        Assert.Equal(ControllerManagementState.Off, status.State);
        Assert.Equal("Controller management is off.", status.Detail);
        Assert.False(manager.Forwarding.UiPad.IsActive);
        Assert.Null(status.Target);
        Assert.Empty(harness.Backend.Operations);
        Assert.Equal(0, harness.HidHide.Reads);
        Assert.Null(harness.Store.Ledger);
        Assert.Empty(harness.PriorityWrites);
    }

    [Fact]
    public async Task ASteamDeckPadSteamNeverOpenedIsReplugged()
    {
        // Device log, Atlas 8, 2026-11-02: a lease taken while Steam was starting blocked its first open
        // of the pad, and Steam never opened it again until it saw the pad arrive.
        Harness harness = new();
        await using var manager = harness.Manager;
        await manager.StartAsync(Enabled(ManagedControllerTarget.SteamDeckComposite), [Device()], null, null,
            CancellationToken.None);

        Assert.True(await manager.Forwarding.ReplugUnopenedTargetAsync(CancellationToken.None));

        Assert.Contains("remove:1", harness.Backend.Operations);
        Assert.Contains("create:2:neutral", harness.Backend.Operations);
        Assert.Equal(ManagedControllerTarget.SteamDeckComposite, manager.Snapshot().Target);
    }

    [Fact]
    public async Task AnXboxPadWithoutOutputIsNotReplugged()
    {
        // Nothing may ever rumble an Xbox pad, so missing output proves nothing about Steam there.
        Harness harness = new();
        await using var manager = harness.Manager;
        await manager.StartAsync(Enabled(ManagedControllerTarget.Xbox360), [Device()], null, null,
            CancellationToken.None);

        Assert.False(await manager.Forwarding.ReplugUnopenedTargetAsync(CancellationToken.None));

        Assert.DoesNotContain("remove:1", harness.Backend.Operations);
    }

    [Fact]
    public async Task EnabledSelectionHidesTheDeviceAndCreatesTheSelectedTarget()
    {
        Harness harness = new();
        await using var manager = harness.Manager;

        var status = await manager.StartAsync(
            Enabled(ManagedControllerTarget.Xbox360),
            [Device()],
            null,
            null,
            CancellationToken.None);

        Assert.Equal(ControllerManagementState.Active, status.State);
        Assert.Equal(ManagedControllerTarget.Xbox360, status.Target);
        Assert.Equal(ProfileSource.Global, status.TargetSource);
        Assert.True(manager.Forwarding.UiPad.IsActive);
        Assert.Contains("create:1:neutral", harness.Backend.Operations);
        Assert.Equal([ProcessPriorityClass.High], harness.PriorityWrites);
        Assert.Contains(HostApplication, harness.HidHide.Applications);
        Assert.Contains(Device().InstancePath, harness.HidHide.Devices);
    }

    [Fact]
    public async Task AnApplicationOverrideChoosesTheTargetAtStart()
    {
        Harness harness = new();
        await using var manager = harness.Manager;

        var status = await manager.StartAsync(
            Enabled(
                ManagedControllerTarget.SteamDeckComposite,
                Override("steam:70", ManagedControllerTarget.DualShock4)),
            [Device()],
            "steam:70",
            null,
            CancellationToken.None);

        Assert.Equal(ManagedControllerTarget.DualShock4, status.Target);
        Assert.Equal(ProfileSource.Game, status.TargetSource);
        Assert.Equal("steam:70", status.ApplicationId);
    }

    [Fact]
    public async Task AnUnavailableBackendCreatesNoTargetAndLeavesThePadVisible()
    {
        const string unavailableDetail = "The controller backend is not usable on this system.";
        Harness harness = new()
        {
            Backend =
            {
                Health = new ControllerBackendHealth(false, unavailableDetail, [])
            }
        };
        await using var manager = harness.Manager;

        var status = await manager.StartAsync(
            Enabled(ManagedControllerTarget.Xbox360),
            [Device()],
            null,
            null,
            CancellationToken.None);

        Assert.Equal(ControllerManagementState.Unavailable, status.State);
        Assert.Equal(unavailableDetail, status.Detail);
        Assert.False(manager.Forwarding.UiPad.IsActive);
        Assert.Empty(harness.HidHide.Devices);
        Assert.False(harness.HidHide.Active);
        Assert.DoesNotContain(harness.Backend.Operations, operation => operation.StartsWith("create"));
        Assert.Empty(harness.PriorityWrites);
    }

    [Fact]
    public async Task ARefusedHideCreatesNoTargetAndTakesBackWhatWentThrough()
    {
        Harness harness = new() { HidHide = { WriteError = 5 } };
        await using var manager = harness.Manager;

        var status = await manager.StartAsync(
            Enabled(ManagedControllerTarget.Xbox360),
            [Device()],
            null,
            null,
            CancellationToken.None);

        Assert.Equal(ControllerManagementState.Unavailable, status.State);
        Assert.DoesNotContain(harness.Backend.Operations, operation => operation.StartsWith("create"));
    }

    [Fact]
    public async Task ABackendWithoutTheSelectedTargetReportsThatExactReason()
    {
        Harness harness = new(ManagedControllerTarget.Xbox360);
        await using var manager = harness.Manager;

        var status = await manager.StartAsync(
            Enabled(ManagedControllerTarget.DualShock4),
            [Device()],
            null,
            null,
            CancellationToken.None);

        Assert.Equal(ControllerManagementState.Unavailable, status.State);
        Assert.Contains("DualShock4", status.Detail);
        Assert.Empty(harness.HidHide.Devices);
    }

    [Fact]
    public async Task ARunningApplicationOverrideReplacesTheTargetExactlyOnce()
    {
        Harness harness = new();
        await using var manager = harness.Manager;
        await manager.StartAsync(
            Enabled(
                ManagedControllerTarget.SteamDeckComposite,
                Override("steam:70", ManagedControllerTarget.DualShock4)),
            [Device()],
            null,
            null,
            CancellationToken.None);

        var status = await manager.ApplyRunningApplicationAsync(
            Running(applicationId: "steam:70"),
            CancellationToken.None);

        Assert.Equal(ManagedControllerTarget.DualShock4, status.Target);
        Assert.Equal(ProfileSource.Game, status.TargetSource);
        // The old target is removed before the replacement is created, so the two are never
        // enumerated at the same time.
        List<string> operations = [.. harness.Backend.Operations];
        Assert.InRange(
            operations.IndexOf("remove:1"),
            0,
            operations.IndexOf("create:2:neutral") - 1);
        Assert.Equal([ProcessPriorityClass.High], harness.PriorityWrites);
    }

    [Fact]
    public async Task AnApplicationWithNoOverrideKeepsTheGlobalTargetWithoutReplacement()
    {
        Harness harness = new();
        await using var manager = harness.Manager;
        await manager.StartAsync(
            Enabled(
                ManagedControllerTarget.SteamDeckComposite,
                Override("steam:70", ManagedControllerTarget.DualShock4)),
            [Device()],
            null,
            null,
            CancellationToken.None);

        var status = await manager.ApplyRunningApplicationAsync(
            Running(applicationId: "steam:220"),
            CancellationToken.None);

        Assert.Equal(ManagedControllerTarget.SteamDeckComposite, status.Target);
        Assert.DoesNotContain("remove:1", harness.Backend.Operations);
    }

    [Fact]
    public async Task ADisabledSelectionIsNotReconciledIntoAnUnorderedTargetRemoval()
    {
        Harness harness = new();
        await using var manager = harness.Manager;
        await StartActiveAsync(manager);

        var status = await manager.ApplySelectionAsync(
            Disabled("Controller management is off."),
            null,
            null,
            CancellationToken.None);

        Assert.Equal(ControllerManagementState.Active, status.State);
        Assert.DoesNotContain("remove:1", harness.Backend.Operations);
    }

    [Fact]
    public async Task StartingAgainKeepsATargetOfTheSameKind()
    {
        // As HC keeps its virtual controller across sleep and reconnects: recreating it made Steam see
        // the pad unplug and re-attach on every wake.
        Harness harness = new();
        await using var manager = harness.Manager;
        await StartActiveAsync(manager);
        var hideWrites = harness.HidHide.ListWrites;

        await StartActiveAsync(manager);

        Assert.Single(harness.Backend.Operations, operation => operation.StartsWith("create:"));
        Assert.DoesNotContain(harness.Backend.Operations, operation => operation.StartsWith("remove:"));
        Assert.Equal(hideWrites, harness.HidHide.ListWrites);
        Assert.True(await manager.Forwarding.RouteAsync(Sample(CanonicalButtons.A), CancellationToken.None));
    }

    [Fact]
    public async Task SamplesReachTheVirtualTargetWhileNoSurfaceHoldsCapture()
    {
        Harness harness = new();
        await using var manager = harness.Manager;
        await StartActiveAsync(manager);

        Assert.True(await manager.Forwarding.RouteAsync(Sample(CanonicalButtons.A), CancellationToken.None));
        Assert.Contains("publish:1:live", harness.Backend.Operations);
    }

    [Fact]
    public async Task EverySampleReachesTheUiPadWhateverTheCapture()
    {
        Harness harness = new();
        await using var manager = harness.Manager;
        await StartActiveAsync(manager);

        await manager.Forwarding.RouteAsync(Sample(CanonicalButtons.A), CancellationToken.None);
        Assert.Equal(GamepadButtons.A, manager.Forwarding.UiPad.Buttons);

        await manager.Forwarding.ClaimUiAsync("overlay", CancellationToken.None);
        await manager.Forwarding.RouteAsync(Sample(CanonicalButtons.QuickAccess), CancellationToken.None);
        Assert.Equal(GamepadButtons.QuickAccess, manager.Forwarding.UiPad.Buttons);
    }

    [Fact]
    public async Task BridgedExternalControllersJoinTheHandheldOnTheTarget()
    {
        Harness harness = new();
        await using var manager = harness.Manager;
        await StartActiveAsync(manager);
        await manager.Forwarding.RouteAsync(Sample(CanonicalButtons.A), CancellationToken.None);

        manager.Forwarding.SubmitExternal(Sample(CanonicalButtons.B) with { RightTrigger = 0.75f });
        Assert.True(await manager.Forwarding.RouteExternalAsync(CancellationToken.None));
        Assert.Equal(CanonicalButtons.A | CanonicalButtons.B, harness.Backend.LastPublished?.Buttons);
        Assert.Equal(0.75f, harness.Backend.LastPublished?.RightTrigger);

        // A handheld sample keeps the external state instead of erasing it.
        Assert.True(await manager.Forwarding.RouteAsync(Sample(CanonicalButtons.None), CancellationToken.None));
        Assert.Equal(CanonicalButtons.B, harness.Backend.LastPublished?.Buttons);

        // A bridge that stops leaves nothing it held on the target.
        manager.Forwarding.SubmitExternal(null);
        Assert.True(await manager.Forwarding.RouteExternalAsync(CancellationToken.None));
        Assert.Equal(CanonicalButtons.None, harness.Backend.LastPublished?.Buttons);
        Assert.Equal(0f, harness.Backend.LastPublished?.RightTrigger);
        Assert.Equal(default(GamepadButtons), manager.Forwarding.UiPad.Buttons);
    }

    [Fact]
    public async Task BridgedExternalControllersStayOutOfTheGameWhileWsgmHoldsTheController()
    {
        Harness harness = new();
        await using var manager = harness.Manager;
        await StartActiveAsync(manager);
        await manager.Forwarding.RouteAsync(Sample(CanonicalButtons.None), CancellationToken.None);
        await manager.Forwarding.ClaimUiAsync("overlay", CancellationToken.None);

        manager.Forwarding.SubmitExternal(Sample(CanonicalButtons.A));

        Assert.False(await manager.Forwarding.RouteExternalAsync(CancellationToken.None));
        Assert.Equal("publish:1:neutral", harness.Backend.Operations[^1]);
        // The overlay reads external pads through SDL itself; the managed pad stays the handheld's.
        Assert.Equal(default(GamepadButtons), manager.Forwarding.UiPad.Buttons);
    }

    [Fact]
    public async Task CapturedSamplesLeaveTheTargetNeutral()
    {
        Harness harness = new();
        await using var manager = harness.Manager;
        await StartActiveAsync(manager);

        await manager.Forwarding.RouteAsync(Sample(CanonicalButtons.A), CancellationToken.None);
        await manager.Forwarding.ClaimUiAsync("overlay", CancellationToken.None);
        var routed = await manager.Forwarding.RouteAsync(Sample(CanonicalButtons.Y), CancellationToken.None);

        Assert.False(routed);
        List<string> operations = [.. harness.Backend.Operations];
        Assert.Equal("publish:1:neutral", operations[^1]);
    }

    [Fact]
    public async Task ForwardingResumesOnlyAfterEveryHeldControlIsReleased()
    {
        Harness harness = new();
        await using var manager = harness.Manager;
        await StartActiveAsync(manager);

        await manager.Forwarding.RouteAsync(Sample(CanonicalButtons.Guide), CancellationToken.None);
        await manager.Forwarding.ClaimUiAsync("overlay", CancellationToken.None);
        manager.Forwarding.ReleaseUi("overlay");

        Assert.False(await manager.Forwarding.RouteAsync(Sample(CanonicalButtons.Guide), CancellationToken.None));
        Assert.True(await manager.Forwarding.RouteAsync(Sample(CanonicalButtons.None), CancellationToken.None));
    }

    [Fact]
    public async Task AControlPressedInsideTheSurfaceCannotLeakIntoTheGameWhenItCloses()
    {
        Harness harness = new();
        await using var manager = harness.Manager;
        await StartActiveAsync(manager);

        await manager.Forwarding.ClaimUiAsync("overlay", CancellationToken.None);
        Assert.False(await manager.Forwarding.RouteAsync(Sample(CanonicalButtons.A), CancellationToken.None));
        manager.Forwarding.ReleaseUi("overlay");

        Assert.False(await manager.Forwarding.RouteAsync(Sample(CanonicalButtons.A), CancellationToken.None));
        Assert.True(await manager.Forwarding.RouteAsync(Sample(CanonicalButtons.None), CancellationToken.None));
    }

    [Fact]
    public async Task NestedSurfacesKeepCaptureUntilTheLastOneCloses()
    {
        Harness harness = new();
        await using var manager = harness.Manager;
        await StartActiveAsync(manager);

        await manager.Forwarding.ClaimUiAsync("overlay", CancellationToken.None);
        await manager.Forwarding.ClaimUiAsync("taskbar", CancellationToken.None);
        manager.Forwarding.ReleaseUi("taskbar");

        Assert.False(await manager.Forwarding.RouteAsync(Sample(CanonicalButtons.None), CancellationToken.None));
        manager.Forwarding.ReleaseUi("overlay");
        Assert.True(await manager.Forwarding.RouteAsync(Sample(CanonicalButtons.None), CancellationToken.None));
    }

    [Fact]
    public async Task ASleepKeepsTheTargetAndTheHiddenPadAndOnlyStopsForwarding()
    {
        Harness harness = new();
        await using var manager = harness.Manager;
        await StartActiveAsync(manager);
        await manager.Forwarding.RouteAsync(Sample(CanonicalButtons.A), CancellationToken.None);

        await manager.Forwarding.BlockForwardingAsync("system sleep", CancellationToken.None);

        Assert.False(await manager.Forwarding.RouteAsync(Sample(CanonicalButtons.None), CancellationToken.None));
        Assert.Single(harness.Backend.Operations, operation => operation == "publish:1:neutral");
        Assert.DoesNotContain(harness.Backend.Operations, operation => operation.StartsWith("remove:"));
        Assert.Contains(Device().InstancePath, harness.HidHide.Devices);
        Assert.Equal(ControllerManagementState.Active, manager.State);
    }

    [Fact]
    public async Task TheWakeReopensForwardingWithoutThePluginRepublishing()
    {
        // The wake failure this replaced: the Deck target stayed in Steam but received nothing,
        // because only a republished pad reopened forwarding.
        Harness harness = new();
        await using var manager = harness.Manager;
        await StartActiveAsync(manager);
        await manager.Forwarding.BlockForwardingAsync("system sleep", CancellationToken.None);

        await manager.Forwarding.ResumeForwardingAsync("system wake", CancellationToken.None);

        Assert.True(await manager.Forwarding.RouteAsync(Sample(CanonicalButtons.A), CancellationToken.None));
        Assert.Single(harness.Backend.Operations, operation => operation.StartsWith("create:"));
    }

    [Fact]
    public async Task ARepublishedPadAfterTheWakeAlsoReopensForwarding()
    {
        Harness harness = new();
        await using var manager = harness.Manager;
        await StartActiveAsync(manager);
        await manager.Forwarding.BlockForwardingAsync("system sleep", CancellationToken.None);

        await StartActiveAsync(manager);

        Assert.True(await manager.Forwarding.RouteAsync(Sample(CanonicalButtons.A), CancellationToken.None));
    }

    [Fact]
    public async Task ReleaseRemovesTheTargetAfterThePluginAndThenShowsThePad()
    {
        Harness harness = new(
            existingApplications: [@"C:\External\Manager.exe"],
            existingDevices: ["HID\\EXTERNAL"]);
        await using var manager = harness.Manager;
        await StartActiveAsync(manager);
        var targetRemovedBeforePlugin = true;
        IReadOnlyList<string> hiddenAtPluginRelease = [];

        await manager.ReleaseAsync(
            HandoffScope.ControllerOnly,
            _ =>
            {
                targetRemovedBeforePlugin = harness.Backend.Operations.Contains("remove:1");
                hiddenAtPluginRelease = [.. harness.HidHide.Devices];
                return Task.CompletedTask;
            },
            Deadline.Never,
            CancellationToken.None);

        // While the plugin is still letting go, the physical device stays hidden and WSGM's target
        // still exists. Showing it earlier would expose a device the plugin is still holding.
        Assert.False(targetRemovedBeforePlugin);
        Assert.Contains(Device().InstancePath, hiddenAtPluginRelease);
        Assert.Contains("remove:1", harness.Backend.Operations);
        Assert.Equal([@"C:\External\Manager.exe"], harness.HidHide.Applications);
        Assert.Equal(["HID\\EXTERNAL"], harness.HidHide.Devices);
        Assert.False(harness.HidHide.Active);
        Assert.Null(harness.Store.Ledger);
        Assert.Equal(ControllerManagementState.Idle, manager.State);
        Assert.False(manager.Forwarding.UiPad.IsActive);
    }

    [Fact]
    public async Task AFailedPluginReleaseStillRemovesWsgmState()
    {
        Harness harness = new();
        await using var manager = harness.Manager;
        await StartActiveAsync(manager);

        await manager.ReleaseAsync(
            HandoffScope.FullDeactivation,
            _ => Task.FromException(new TimeoutException("The plugin never answered.")),
            Deadline.Never,
            CancellationToken.None);

        Assert.Contains("remove:1", harness.Backend.Operations);
        Assert.Null(harness.Store.Ledger);
        Assert.Equal(ControllerManagementState.Off, manager.State);
    }

    [Fact]
    public async Task AReleaseThatKeepsThePadHiddenLeavesHidHideAlone()
    {
        Harness harness = new();
        await using var manager = harness.Manager;
        await StartActiveAsync(manager);

        await manager.ReleaseAsync(HandoffScope.ControllerOnly, _ => Task.CompletedTask, Deadline.Never,
            CancellationToken.None,
            true);

        Assert.Contains(Device().InstancePath, harness.HidHide.Devices);
        Assert.NotNull(harness.Store.Ledger);

        await manager.ShowPhysicalControllerAsync("restart gave up", CancellationToken.None);
        Assert.Empty(harness.HidHide.Devices);
    }

    [Fact]
    public async Task SamplesAreRefusedAfterReleaseUntilManagementStartsAgain()
    {
        Harness harness = new();
        await using var manager = harness.Manager;
        await StartActiveAsync(manager);
        await manager.ReleaseAsync(HandoffScope.ControllerOnly, _ => Task.CompletedTask, Deadline.Never,
            CancellationToken.None);

        Assert.False(await manager.Forwarding.RouteAsync(Sample(CanonicalButtons.A), CancellationToken.None));
        Assert.Equal([ProcessPriorityClass.High, ProcessPriorityClass.Normal], harness.PriorityWrites);

        await StartActiveAsync(manager);
        Assert.True(await manager.Forwarding.RouteAsync(Sample(CanonicalButtons.None), CancellationToken.None));
        Assert.Equal(
            [ProcessPriorityClass.High, ProcessPriorityClass.Normal, ProcessPriorityClass.High],
            harness.PriorityWrites);
    }

    [Fact]
    public async Task DisposeRemovesTheTargetAndThenWsgmOwnedHidHideEntries()
    {
        Harness harness = new();
        var manager = harness.Manager;
        await StartActiveAsync(manager);

        await manager.DisposeAsync();

        Assert.Contains("remove:1", harness.Backend.Operations);
        Assert.Empty(harness.HidHide.Applications);
        Assert.Empty(harness.HidHide.Devices);
        Assert.False(harness.HidHide.Active);
        Assert.Null(harness.Store.Ledger);
    }

    [Fact]
    public async Task DisposeIsIdempotent()
    {
        Harness harness = new();
        var manager = harness.Manager;
        await StartActiveAsync(manager);

        await manager.DisposeAsync();
        await manager.DisposeAsync();

        Assert.Single(harness.Backend.Operations, operation => operation == "remove:1");
        Assert.Equal([ProcessPriorityClass.High, ProcessPriorityClass.Normal], harness.PriorityWrites);
    }

    [Fact]
    public async Task TargetLossRestoresPriorityAndHandsTheUiBackToSdl()
    {
        Harness harness = new();
        await using var manager = harness.Manager;
        await StartActiveAsync(manager);

        harness.Backend.LoseTarget();

        Assert.Equal(ControllerManagementState.Faulted, manager.State);
        Assert.False(manager.Forwarding.UiPad.IsActive);
        Assert.Equal([ProcessPriorityClass.High, ProcessPriorityClass.Normal], harness.PriorityWrites);
    }

    [Fact]
    public async Task TheNativeTargetCreatesNoVirtualPadAndHidesNothing()
    {
        Harness harness = new();
        await using var manager = harness.Manager;

        var status = await manager.StartAsync(
            Enabled(ManagedControllerTarget.SteamDeckComposite) with
            {
                NativeTarget = ManagedControllerTarget.SteamDeckComposite
            },
            [Device()],
            null,
            null,
            CancellationToken.None);

        Assert.Equal(ControllerManagementState.Native, status.State);
        Assert.Equal(ManagedControllerTarget.SteamDeckComposite, status.Target);
        Assert.Equal(ControllerManager.NativeDetail, status.Detail);
        Assert.DoesNotContain(harness.Backend.Operations,
            operation => operation.StartsWith("create:", StringComparison.Ordinal));
        Assert.DoesNotContain(Device().InstancePath, harness.HidHide.Devices);
        Assert.False(manager.Forwarding.UiPad.IsActive);
        Assert.Empty(harness.PriorityWrites);
        Assert.Contains(ManagedControllerTarget.Xbox360, manager.SupportedTargets);
    }

    [Fact]
    public async Task LeavingTheNativeTargetWaitsForTheHandheldToHandOverThePad()
    {
        Harness harness = new();
        await using var manager = harness.Manager;
        var native = Enabled(ManagedControllerTarget.SteamDeckComposite) with
        {
            NativeTarget = ManagedControllerTarget.SteamDeckComposite
        };
        Assert.Equal(ControllerManagementState.Native,
            (await manager.ApplySelectionAsync(native, null, null, CancellationToken.None)).State);

        var status = await manager.ApplySelectionAsync(
            Enabled(ManagedControllerTarget.DualShock4) with
            {
                NativeTarget = ManagedControllerTarget.SteamDeckComposite
            },
            null,
            null,
            CancellationToken.None);

        Assert.Equal(ControllerManagementState.Idle, status.State);
        Assert.Equal(ManagedControllerTarget.DualShock4, status.Target);
        Assert.DoesNotContain(harness.Backend.Operations,
            operation => operation.StartsWith("create:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TurningManagementOffWhileNativeReportsOff()
    {
        Harness harness = new();
        await using var manager = harness.Manager;
        await manager.ApplySelectionAsync(
            Enabled(ManagedControllerTarget.SteamDeckComposite) with
            {
                NativeTarget = ManagedControllerTarget.SteamDeckComposite
            },
            null,
            null,
            CancellationToken.None);

        var status = await manager.ApplySelectionAsync(Disabled("Controller management is off."), null, null,
            CancellationToken.None);

        Assert.Equal(ControllerManagementState.Off, status.State);
        Assert.Equal("Controller management is off.", status.Detail);
    }

    private static async Task StartActiveAsync(ControllerManager manager)
    {
        var status = await manager.StartAsync(
            Enabled(ManagedControllerTarget.Xbox360),
            [Device()],
            null,
            null,
            CancellationToken.None);
        Assert.Equal(ControllerManagementState.Active, status.State);
    }

    private static ControllerSelection Enabled(
        ManagedControllerTarget target,
        params GameProfile[] overrides)
    {
        return new ControllerSelection(true,
            new ProfileConfig { Global = new ProfileValues { ControllerTarget = target }, Games = [.. overrides] },
            "Controller management is off.");
    }

    private static ControllerSelection Disabled(string detail)
    {
        return new ControllerSelection(false, new ProfileConfig(), detail);
    }

    private static PhysicalDeviceIdentity Device()
    {
        return new PhysicalDeviceIdentity
        {
            InstancePath = @"HID\VID_0DB0&PID_1901\7&CLAW",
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

    private sealed class Harness
    {
        internal Harness(
            ManagedControllerTarget? onlyTarget = null,
            IEnumerable<string>? existingApplications = null,
            IEnumerable<string>? existingDevices = null)
        {
            Backend = onlyTarget is { } kind
                ? new DeterministicFakeControllerBackend(kind)
                : new DeterministicFakeControllerBackend();
            HidHide = new FakeHidHideControl(existingApplications, existingDevices);
            Store = new InMemoryHidHideOwnershipStore();
            Manager = new ControllerManager(
                Backend,
                new DeterministicFakeHapticSink(),
                new HidHideOwnership(HidHide, Store),
                HostApplication,
                new ControllerProcessPriority(
                    () => Priority,
                    priority =>
                    {
                        Priority = priority;
                        PriorityWrites.Add(priority);
                    },
                    _ => { },
                    _ => { }));
        }

        private ProcessPriorityClass Priority { get; set; } = ProcessPriorityClass.Normal;

        internal List<ProcessPriorityClass> PriorityWrites { get; } = [];

        internal DeterministicFakeControllerBackend Backend { get; }

        internal FakeHidHideControl HidHide { get; }

        internal InMemoryHidHideOwnershipStore Store { get; }

        internal ControllerManager Manager { get; }
    }
}
