using LibHandheld.Contracts;
using LibHandheld.Internal.Capabilities;
using SteamUiToolkit;
using WSGM.Core;
using WSGM.Shell;
using WSGM.Testing;

namespace WSGM.Tests.Shell;

public sealed class PowerButtonCoordinatorTests
{
    public static IEnumerable<object[]> DesktopChoices =>
        Enum.GetValues<PowerButtonShortPress>().Select(value => new object[] { value });

    [Theory]
    [MemberData(nameof(DesktopChoices))]
    public async Task GameModeWaitsForSteamBeforeStandbyRegardlessOfTheDesktopChoice(PowerButtonShortPress choice)
    {
        using var directory = new TemporaryDirectory();
        using var button = Create(directory);
        await button.Completion;
        TaskCompletionSource<SteamSuspendFlowResult> preparation = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource resumed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        List<string> calls = [];
        var services = Services(gameMode: true, calls) with
        {
            RunSteamSuspendFlowAsync = _ =>
            {
                calls.Add("steam");
                return preparation.Task;
            },
            NotifySteamResumedAsync = _ =>
            {
                resumed.TrySetResult();
                return Task.FromResult(true);
            }
        };
        button.ConfigureActions(services);

        var action = button.RunShortPressAsync(services, choice, CancellationToken.None);
        Assert.Equal(["steam"], calls);
        preparation.SetResult(SteamSuspendFlowResult.Completed);
        await action;
        Assert.Equal(["steam", "standby"], calls);

        button.NoteResume();
        await resumed.Task.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task GameModeDisplayOnlyWakeCompletesThePendingSteamResumeOnce()
    {
        using var directory = new TemporaryDirectory();
        using var button = Create(directory);
        await button.Completion;
        List<string> calls = [];
        TaskCompletionSource resumed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var resumeCalls = 0;
        var services = Services(gameMode: true, calls) with
        {
            RunSteamSuspendFlowAsync = _ => Task.FromResult(SteamSuspendFlowResult.Completed),
            NotifySteamResumedAsync = _ =>
            {
                Interlocked.Increment(ref resumeCalls);
                resumed.TrySetResult();
                return Task.FromResult(true);
            }
        };
        button.ConfigureActions(services);
        await button.RunShortPressAsync(services, PowerButtonShortPress.Sleep, CancellationToken.None);
        button.NoteDisplay(off: true);
        button.NoteDisplay(off: false);
        await resumed.Task.WaitAsync(TimeSpan.FromSeconds(2));
        button.NoteDisplay(off: false);
        button.NoteResume();
        Assert.Equal(1, Volatile.Read(ref resumeCalls));
    }

    [Fact]
    public async Task DesktopStillUsesTheConfiguredActionWithoutCallingSteam()
    {
        using var directory = new TemporaryDirectory();
        using var button = Create(directory);
        await button.Completion;
        List<string> calls = [];
        var services = Services(gameMode: false, calls);

        await button.RunShortPressAsync(services, PowerButtonShortPress.Hibernate, CancellationToken.None);
        await button.RunShortPressAsync(services, PowerButtonShortPress.Sleep, CancellationToken.None);
        await button.RunShortPressAsync(services, PowerButtonShortPress.SteamSuspend, CancellationToken.None);
        await button.RunShortPressAsync(services, PowerButtonShortPress.Nothing, CancellationToken.None);

        Assert.Equal(["Hibernate", "standby", "standby"], calls);
    }

    [Fact]
    public async Task StoppingDuringSteamsPreparationDoesNotEnterStandby()
    {
        using var directory = new TemporaryDirectory();
        using var button = Create(directory);
        await button.Completion;
        using var stopped = new CancellationTokenSource();
        List<string> calls = [];
        var services = Services(gameMode: true, calls) with
        {
            RunSteamSuspendFlowAsync = _ =>
            {
                stopped.Cancel();
                return Task.FromResult(SteamSuspendFlowResult.Completed);
            }
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            button.RunShortPressAsync(services, PowerButtonShortPress.Sleep, stopped.Token));

        Assert.Empty(calls);
    }

    [Fact]
    public async Task APressAfterWsgmRequestedStandbyOnlyLightsTheDisplayAndTheNextPressActs()
    {
        using var directory = new TemporaryDirectory();
        var wakes = 0;
        using var button = Create(directory, () => Interlocked.Increment(ref wakes) > 0);
        var standby = Standby(button);
        button.NoteStandbyRequested(true);

        Click(button, "wake");
        Assert.Equal(1, Volatile.Read(ref wakes));
        Assert.Equal(0, standby.Calls);

        Click(button, "next");
        await standby.Entered.Task.WaitAsync(AsyncConditions.TimeLimit);
        Assert.Equal(1, standby.Calls);
        Assert.Equal(1, Volatile.Read(ref wakes));
    }

    [Fact]
    public void AResumeClearsTheStandbyRequestSoTheSettlingPressDoesNotLightTheDisplay()
    {
        using var directory = new TemporaryDirectory();
        var wakes = 0;
        using var button = Create(directory, () => Interlocked.Increment(ref wakes) > 0);
        var standby = Standby(button);
        button.NoteStandbyRequested(true);
        button.NoteResume();

        Click(button, "settling");
        Assert.Equal(0, Volatile.Read(ref wakes));
        Assert.Equal(0, standby.Calls);
    }

    [Fact]
    public void APressOnADarkDisplayLightsItAndRunsNoAction()
    {
        using var directory = new TemporaryDirectory();
        var wakes = 0;
        using var button = Create(directory, () => Interlocked.Increment(ref wakes) > 0);
        var standby = Standby(button);
        button.NoteDisplay(off: true);

        Press(button, "dark");
        Assert.Equal(1, Volatile.Read(ref wakes));
        Release(button, "dark");
        Assert.Equal(1, Volatile.Read(ref wakes));
        Assert.Equal(0, standby.Calls);
    }

    [Fact]
    public void APressWithinTheSettleTimeAfterAWakeNeitherLightsTheDisplayNorActs()
    {
        using var directory = new TemporaryDirectory();
        var wakes = 0;
        using var button = Create(directory, () => Interlocked.Increment(ref wakes) > 0);
        var standby = Standby(button);
        button.NoteDisplay(off: true);
        button.NoteDisplay(off: false);

        Click(button, "settling");
        Assert.Equal(0, Volatile.Read(ref wakes));
        Assert.Equal(0, standby.Calls);
    }

    [Fact]
    public async Task APressThatStartsWhileAShortPressRunsNeverActsEvenWhenReleasedAfterIt()
    {
        using var directory = new TemporaryDirectory();
        var wakes = 0;
        using var button = Create(directory, () => Interlocked.Increment(ref wakes) > 0);
        // Not asynchronous: completing it finishes the running short press inline.
        TaskCompletionSource<bool> gate = new();
        var standby = Standby(button, () => gate.Task);

        Click(button, "first");
        await standby.Entered.Task.WaitAsync(AsyncConditions.TimeLimit);
        Click(button, "during");
        Press(button, "overlapping");
        gate.SetResult(true);
        Release(button, "overlapping");
        Assert.Equal(1, standby.Calls);
        Assert.Equal(0, Volatile.Read(ref wakes));
        await button.ShortPressCompletion.WaitAsync(AsyncConditions.TimeLimit);

        Click(button, "after");
        await AsyncConditions.WaitForAsync(() => standby.Calls >= 2);
        Assert.Equal(2, standby.Calls);
    }

    [Fact]
    public async Task WithHandlingOffAReadableButtonIsNeitherTakenOverNorActedOn()
    {
        using var directory = new TemporaryDirectory();
        var takeOvers = 0;
        var giveBacks = 0;
        using var button = new PowerButtonCoordinator(new ConfigStore(new UserDataContext(directory.Root,
                "WSGM.Tests." + Guid.NewGuid().ToString("N"))), restoreTakeover: _ => { }, wakeDisplay: () => true,
            takeOver: _ => ++takeOvers > 0, giveBack: _ => ++giveBacks > 0);
        var standby = Standby(button);
        button.UpdateHandling(handled: false);

        button.OnControls([CapabilityDescriptors.OemControl("power", "Power", OemControlPlacement.Power)]);
        Click(button, "ignored");
        await button.Completion.WaitAsync(AsyncConditions.TimeLimit);

        Assert.True(button.Readable);
        Assert.False(button.Active);
        Assert.Equal(0, takeOvers);
        Assert.Equal(0, giveBacks);
        Assert.Equal(0, standby.Calls);
    }

    [Fact]
    public async Task TurningHandlingOffGivesTheButtonBackAndTurningItOnTakesItOverAgain()
    {
        using var directory = new TemporaryDirectory();
        var takeOvers = 0;
        var giveBacks = 0;
        using var button = new PowerButtonCoordinator(new ConfigStore(new UserDataContext(directory.Root,
                "WSGM.Tests." + Guid.NewGuid().ToString("N"))), restoreTakeover: _ => { }, wakeDisplay: () => true,
            takeOver: _ => ++takeOvers > 0, giveBack: _ => ++giveBacks > 0);
        var standby = Standby(button);
        button.OnControls([CapabilityDescriptors.OemControl("power", "Power", OemControlPlacement.Power)]);
        await button.Completion.WaitAsync(AsyncConditions.TimeLimit);
        Assert.True(button.Active);

        button.UpdateHandling(handled: false);
        Click(button, "while-off");
        await button.Completion.WaitAsync(AsyncConditions.TimeLimit);
        Assert.False(button.Active);
        Assert.True(button.Readable);
        Assert.Equal(1, giveBacks);
        Assert.Equal(0, standby.Calls);

        button.UpdateHandling(handled: true);
        await button.Completion.WaitAsync(AsyncConditions.TimeLimit);
        Assert.True(button.Active);
        Assert.Equal(2, takeOvers);
        Click(button, "while-on");
        await standby.Entered.Task.WaitAsync(AsyncConditions.TimeLimit);
        Assert.Equal(1, standby.Calls);
    }

    private static PowerButtonCoordinator Create(TemporaryDirectory directory)
    {
        return new PowerButtonCoordinator(new ConfigStore(new UserDataContext(directory.Root,
            "WSGM.Tests." + Guid.NewGuid().ToString("N"))), restoreTakeover: _ => { });
    }

    /// <summary>A coordinator following a device that publishes one power button, with Windows left untouched.</summary>
    private static PowerButtonCoordinator Create(TemporaryDirectory directory, Func<bool> wakeDisplay)
    {
        var button = new PowerButtonCoordinator(new ConfigStore(new UserDataContext(directory.Root,
                "WSGM.Tests." + Guid.NewGuid().ToString("N"))), restoreTakeover: _ => { }, wakeDisplay,
            takeOver: _ => true, giveBack: _ => true);
        button.OnControls([CapabilityDescriptors.OemControl("power", "Power", OemControlPlacement.Power)]);
        return button;
    }

    /// <summary>Configures the desktop Sleep action and counts the standby requests it makes.</summary>
    private static StandbyProbe Standby(PowerButtonCoordinator button, Func<Task<bool>>? enter = null)
    {
        StandbyProbe probe = new();
        button.UpdateConfiguration(PowerButtonShortPress.Sleep);
        button.ConfigureActions(Services(gameMode: false, []) with
        {
            EnterStandbyAsync = () =>
            {
                probe.Enter();
                return enter?.Invoke() ?? Task.FromResult(true);
            }
        });
        return probe;
    }

    private static void Click(PowerButtonCoordinator button, string press)
    {
        Press(button, press);
        Release(button, press);
    }

    private static void Press(PowerButtonCoordinator button, string press)
    {
        button.OnEvent(new OemControlEvent("power", OemPressKind.Short, DateTimeOffset.UtcNow, press,
            OemControlEdge.Pressed));
    }

    private static void Release(PowerButtonCoordinator button, string press)
    {
        button.OnEvent(new OemControlEvent("power", OemPressKind.Short, DateTimeOffset.UtcNow, press,
            OemControlEdge.Released));
    }

    private sealed class StandbyProbe
    {
        private int _calls;

        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Calls => Volatile.Read(ref _calls);

        internal void Enter()
        {
            Interlocked.Increment(ref _calls);
            Entered.TrySetResult();
        }
    }

    private static PowerButtonServices Services(bool gameMode, List<string> calls)
    {
        return new PowerButtonServices
        {
            InGameMode = () => gameMode,
            OpenSteamPowerMenuAsync = _ => Task.FromResult(true),
            ToggleDesktopPowerMenuAsync = _ => Task.FromResult(true),
            CloseDesktopPowerMenuAsync = _ => Task.FromResult(false),
            RunSteamSuspendFlowAsync = _ => throw new InvalidOperationException("Unexpected Steam suspend"),
            NotifySteamResumedAsync = _ => Task.FromResult(true),
            EnterStandbyAsync = () =>
            {
                calls.Add("standby");
                return Task.FromResult(true);
            },
            RequestPowerAction = action => calls.Add(action.ToString())
        };
    }
}
