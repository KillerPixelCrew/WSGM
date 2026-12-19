using WSGM.Core;

namespace WSGM.Tests.Core;

public sealed class ConsoleToolTests
{
    [Fact]
    public async Task RunAsync_WaitFaultAfterStart_KillsOwnedTreeAndReturnsUnknown()
    {
        var process = new FaultingConsoleToolProcess();

        var run = ConsoleTool.RunAsync(
            "inert-test-tool.exe",
            "/Run",
            DateTimeOffset.UtcNow + TimeSpan.FromMinutes(1),
            _ => process,
            CancellationToken.None);

        await process.KillRequested.Task.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.False(run.IsCompleted);
        process.CompleteExit();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(ConsoleToolRunOutcome.Unknown, result.Outcome);
        Assert.Equal(1, process.KillCalls);
        Assert.Equal(2, process.WaitCalls);
        Assert.True(process.Disposed);
    }

    [Fact]
    public async Task RunAsync_CancellationWhileConfirmingKilledProcessExitIsPreserved()
    {
        var process = new FaultingConsoleToolProcess();
        using var cancellation = new CancellationTokenSource();

        var run = ConsoleTool.RunAsync(
            "inert-test-tool.exe",
            "/Create",
            DateTimeOffset.UtcNow + TimeSpan.FromMinutes(1),
            _ => process,
            cancellation.Token);

        await process.KillRequested.Task.WaitAsync(TimeSpan.FromSeconds(1));
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Equal(1, process.KillCalls);
        Assert.True(process.Disposed);
    }

    [Fact]
    public async Task RunAsync_DeadlineKill_WaitsForTheProcessToExitBeforeReturning()
    {
        var process = new SlowExitConsoleToolProcess();

        var result = await ConsoleTool.RunAsync(
            "inert-test-tool.exe",
            "--version",
            DateTimeOffset.UtcNow + TimeSpan.FromMilliseconds(50),
            _ => process,
            CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        // The caller deletes files the tool held, so it must not continue while the tool is exiting.
        Assert.Equal(ConsoleToolRunOutcome.Unknown, result.Outcome);
        Assert.Equal(1, process.KillCalls);
        Assert.True(process.Exited);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("/run", "/run")]
    [InlineData("/run /quiet", "/run")]
    [InlineData("  /run", "")]
    public void FirstTokenReturnsTheLeadingSpaceDelimitedToken(string arguments, string expected)
    {
        Assert.Equal(expected, ConsoleTool.FirstToken(arguments));
    }

    // A window-owning tool: it never exits by itself and takes a moment to exit once killed.
    private sealed class SlowExitConsoleToolProcess : IConsoleToolProcess
    {
        private readonly TaskCompletionSource _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal int KillCalls { get; private set; }

        internal bool Exited => _exit.Task.IsCompleted;

        public int ExitCode => throw new InvalidOperationException("No exit code is available.");

        public Task<string> ReadOutputAsync()
        {
            return Task.FromResult("");
        }

        public Task WaitForExitAsync(CancellationToken cancellationToken)
        {
            return _exit.Task.WaitAsync(cancellationToken);
        }

        public void KillTree()
        {
            KillCalls++;
            _ = Task.Delay(TimeSpan.FromMilliseconds(300)).ContinueWith(_ => _exit.TrySetResult(),
                TaskScheduler.Default);
        }

        public void Dispose()
        {
        }
    }

    private sealed class FaultingConsoleToolProcess : IConsoleToolProcess
    {
        private readonly TaskCompletionSource _exit = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        internal int KillCalls { get; private set; }

        internal int WaitCalls { get; private set; }

        internal bool Disposed { get; private set; }

        internal TaskCompletionSource KillRequested { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public int ExitCode => throw new InvalidOperationException("No exit code is available.");

        public Task<string> ReadOutputAsync()
        {
            return Task.FromResult("");
        }

        public Task WaitForExitAsync(CancellationToken cancellationToken)
        {
            WaitCalls++;
            return WaitCalls == 1
                ? Task.FromException(new InvalidOperationException("Injected wait failure."))
                : _exit.Task.WaitAsync(cancellationToken);
        }

        public void KillTree()
        {
            KillCalls++;
            KillRequested.TrySetResult();
        }

        public void Dispose()
        {
            Disposed = true;
        }

        internal void CompleteExit()
        {
            _exit.TrySetResult();
        }
    }
}
