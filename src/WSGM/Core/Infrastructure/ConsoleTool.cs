using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace WSGM.Core;

/// <summary>
///     One home for the "run a hidden console tool and wait" pattern
///     (schtasks, powercfg, powershell one-shots), so every caller gets the same
///     exit-code and timeout checks. The absolute-deadline path preserves a timeout as
///     unknown after process start, because a side-effecting command may already have crossed its
///     dispatch boundary even though reading ExitCode from the still-running process is impossible.
/// </summary>
internal static class ConsoleTool
{
    // How long a killed tool's output pipes may take to close before the
    // captured output is given up on.
    private const int DrainTimeoutMs = 2000;

    // How long a tool killed at its deadline may take to exit before the caller continues.
    private static readonly TimeSpan KillGrace = TimeSpan.FromSeconds(10);

    /// <summary>Runs an owned console process with a relative wait budget and bounded output capture.</summary>
    /// <param name="exe">Executable path; use <see cref="System32" /> for Windows utilities.</param>
    /// <param name="arguments">Already-quoted command line passed to the executable.</param>
    /// <param name="timeoutMs">Budget in milliseconds; a nonpositive budget prevents process start.</param>
    /// <param name="cancellationToken">Cancels the operation and requests termination of a started process tree.</param>
    /// <param name="workingDirectory">The tool's current directory, or the Windows system directory.</param>
    /// <param name="environment">Overrides applied only to the child process.</param>
    /// <param name="failureExpected">Whether a nonzero exit is a normal answer the caller reads, not a warning.</param>
    /// <returns>The observed outcome; timeout after process start is unknown, not proof of no effects.</returns>
    /// <exception cref="OperationCanceledException">The caller canceled the operation.</exception>
    internal static Task<ConsoleToolResult> RunAsync(string exe, string arguments, int timeoutMs = 15_000,
        CancellationToken cancellationToken = default, string? workingDirectory = null,
        IReadOnlyDictionary<string, string>? environment = null, bool failureExpected = false)
    {
        return RunAsync(exe, arguments, DateTimeOffset.UtcNow.AddMilliseconds(timeoutMs), cancellationToken,
            workingDirectory, environment, failureExpected);
    }

    /// <summary>
    ///     Runs a hidden console tool within a caller-owned absolute deadline. Expiry or cancellation
    ///     requests process-tree termination; termination itself may remain unverified. Sequential
    ///     recovery commands share the same budget.
    /// </summary>
    /// <param name="exe">The executable to run.</param>
    /// <param name="arguments">Its command line.</param>
    /// <param name="deadline">The shared absolute deadline for the surrounding workflow.</param>
    /// <param name="cancellationToken">Cancels the command and requests termination of its process tree.</param>
    /// <param name="workingDirectory">The tool's current directory, or the Windows system directory.</param>
    /// <param name="environment">Overrides applied only to the child process.</param>
    /// <param name="failureExpected">Whether a nonzero exit is a normal answer the caller reads, not a warning.</param>
    /// <returns>
    ///     Whether the tool did not start, completed successfully, completed with a known
    ///     failure, or crossed process start without a verifiable result.
    /// </returns>
    internal static Task<ConsoleToolResult> RunAsync(
        string exe,
        string arguments,
        DateTimeOffset deadline,
        CancellationToken cancellationToken, string? workingDirectory = null,
        IReadOnlyDictionary<string, string>? environment = null, bool failureExpected = false)
    {
        return RunAsync(
            exe,
            arguments,
            deadline,
            static startInfo =>
            {
                var process = Process.Start(startInfo);
                return process is null ? null : new SystemConsoleToolProcess(process);
            },
            cancellationToken, workingDirectory, environment, failureExpected);
    }

    /// <summary>
    ///     Runs through an injected process owner so process-start, wait-fault, and cleanup
    ///     boundaries can be verified without invoking a live console tool.
    /// </summary>
    /// <param name="exe">Executable path passed to the process factory.</param>
    /// <param name="arguments">Already-quoted command line.</param>
    /// <param name="deadline">Absolute UTC deadline shared by launch, wait, and output capture.</param>
    /// <param name="startProcess">Factory transferring ownership of a started process, or returning null when none started.</param>
    /// <param name="cancellationToken">Cancels the operation; a started process tree receives a termination request.</param>
    /// <param name="workingDirectory">The tool's current directory, or the Windows system directory.</param>
    /// <param name="environment">Overrides applied only to the child process.</param>
    /// <param name="failureExpected">Whether a nonzero exit is a normal answer the caller reads, not a warning.</param>
    /// <returns>The dispatch-aware outcome; process start or wait failures are logged and classified.</returns>
    /// <exception cref="ArgumentNullException">The process factory is null.</exception>
    /// <exception cref="OperationCanceledException">The caller canceled the operation.</exception>
    internal static async Task<ConsoleToolResult> RunAsync(
        string exe,
        string arguments,
        DateTimeOffset deadline,
        Func<ProcessStartInfo, IConsoleToolProcess?> startProcess,
        CancellationToken cancellationToken, string? workingDirectory = null,
        IReadOnlyDictionary<string, string>? environment = null, bool failureExpected = false)
    {
        ArgumentNullException.ThrowIfNull(startProcess);
        var what = $"{exe} {FirstToken(arguments)}";
        var processStarted = false;
        cancellationToken.ThrowIfCancellationRequested();
        if (deadline <= DateTimeOffset.UtcNow)
        {
            Log.Warn($"{what} was not started because the shared deadline expired.");
            return new ConsoleToolResult(ConsoleToolRunOutcome.NotStarted, null, "");
        }

        try
        {
            var startInfo = new ProcessStartInfo(exe, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = workingDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.System)
            };
            if (environment is not null)
            {
                foreach (var (key, value) in environment)
                {
                    startInfo.Environment[key] = value;
                }
            }

            using var process = startProcess(startInfo);
            if (process is null)
            {
                Log.Warn($"{what} did not start.");
                return new ConsoleToolResult(ConsoleToolRunOutcome.NotStarted, null, "");
            }

            processStarted = true;

            var remaining = deadline - DateTimeOffset.UtcNow;
            using var waitCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            waitCancellation.CancelAfter(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero);
            try
            {
                await process.WaitForExitAsync(waitCancellation.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                Log.Warn($"{what} did not finish before the shared deadline — killing it.");
                TryKill(process, what);
                await WaitForKilledProcessAsync(
                    process,
                    what,
                    deadline,
                    cancellationToken).ConfigureAwait(false);
                return new ConsoleToolResult(ConsoleToolRunOutcome.Unknown, null,
                    await ReadOutputAsync(process, deadline).ConfigureAwait(false));
            }
            catch (OperationCanceledException)
            {
                TryKill(process, what);
                throw;
            }
            catch (Exception ex)
            {
                // Disposing Process closes only our handle; it does not terminate the process.
                // Once start crossed the side-effect boundary, an unobservable wait must still
                // retire the exact tool tree before the caller continues with later recovery work.
                // Kill is asynchronous, so wait for the exact process under the same deadline;
                // otherwise a following schtasks /Delete can race a still-finishing /Create.
                Log.Warn($"{what} wait failed after process start — killing it: {ex.Message}");
                TryKill(process, what);
                await WaitForKilledProcessAsync(
                    process,
                    what,
                    deadline,
                    cancellationToken).ConfigureAwait(false);
                return new ConsoleToolResult(ConsoleToolRunOutcome.Unknown, null,
                    await ReadOutputAsync(process, deadline).ConfigureAwait(false));
            }

            if (process.ExitCode == 0)
            {
                return new ConsoleToolResult(ConsoleToolRunOutcome.Succeeded, process.ExitCode,
                    await ReadOutputAsync(process, deadline).ConfigureAwait(false));
            }

            if (!failureExpected)
            {
                Log.Warn($"{what} exited with {process.ExitCode}.");
            }

            return new ConsoleToolResult(ConsoleToolRunOutcome.Failed, process.ExitCode,
                await ReadOutputAsync(process, deadline).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Warn($"{what} failed: {ex.Message}");
            return new ConsoleToolResult(
                processStarted ? ConsoleToolRunOutcome.Unknown : ConsoleToolRunOutcome.NotStarted, null, "");
        }
    }

    private static async Task<string> ReadOutputAsync(IConsoleToolProcess process, DateTimeOffset deadline)
    {
        var output = process.ReadOutputAsync();
        Log.Observe(output, "Console output capture");
        var remaining = deadline - DateTimeOffset.UtcNow;
        try
        {
            if (output.IsCompleted)
            {
                return await output.ConfigureAwait(false);
            }

            return remaining > TimeSpan.Zero
                ? await output
                    .WaitAsync(TimeSpan.FromMilliseconds(Math.Min(DrainTimeoutMs, remaining.TotalMilliseconds)))
                    .ConfigureAwait(false)
                : "";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Warn($"Console output could not be drained: {ex.Message}");
            return "";
        }
    }

    /// <summary>
    ///     Absolute System32 path for a Windows console tool. A relative exe
    ///     name is resolved from the application directory first, which for a per-user
    ///     install is user-writable — an elevated caller must never search it.
    /// </summary>
    /// <param name="exeName">Trusted utility file name without directory components.</param>
    /// <returns>The utility path under the Windows system directory; existence is not checked.</returns>
    public static string System32(string exeName)
    {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), exeName);
    }

    /// <summary>Extracts the short command identifier used in diagnostics.</summary>
    /// <param name="arguments">Non-null command line.</param>
    /// <returns>Text before the first space, or the whole string; this is not a command-line parser.</returns>
    internal static string FirstToken(string arguments)
    {
        var space = arguments.IndexOf(' ');
        return space < 0 ? arguments : arguments[..space];
    }

    private static void TryKill(IConsoleToolProcess process, string what)
    {
        try
        {
            // Kill is safe to attempt unconditionally: an already-exited Process reports
            // InvalidOperationException, while querying HasExited first can itself fail and
            // must not turn a wait fault into an unretired side-effecting process.
            process.KillTree();
        }
        catch (InvalidOperationException)
        {
            // The process already exited before the kill reached it.
        }
        catch (Exception ex)
        {
            Log.Warn($"{what} could not be killed: {ex.Message}");
        }
    }

    private static async Task WaitForKilledProcessAsync(
        IConsoleToolProcess process,
        string what,
        DateTimeOffset deadline,
        CancellationToken cancellationToken)
    {
        // A tool killed at the deadline is still exiting when the deadline has passed. Returning at once
        // let callers delete or replace files the process still held: an emulator update probe that
        // opened Eden's window failed with access denied instead of its real result.
        var remaining = deadline - DateTimeOffset.UtcNow;
        if (remaining < KillGrace)
        {
            remaining = KillGrace;
        }

        using var exitCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        exitCancellation.CancelAfter(remaining);
        try
        {
            await process.WaitForExitAsync(exitCancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            Log.Warn($"{what} termination could not be confirmed before the shared deadline.");
            await DelayUntilDeadlineAsync(deadline, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // A second wait fault still must not let a later side-effecting command run beside this
            // process. Consume the remaining shared budget; its caller will then skip cleanup.
            Log.Warn($"{what} termination wait failed: {ex.Message}");
            await DelayUntilDeadlineAsync(deadline, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task DelayUntilDeadlineAsync(
        DateTimeOffset deadline,
        CancellationToken cancellationToken)
    {
        TimeSpan remaining;
        while ((remaining = deadline - DateTimeOffset.UtcNow) > TimeSpan.Zero)
        {
            await Task.Delay(remaining, cancellationToken).ConfigureAwait(false);
        }
    }

    private sealed class SystemConsoleToolProcess : IConsoleToolProcess
    {
        private readonly Process _process;
        private readonly Task<string> _stderr;
        private readonly Task<string> _stdout;

        internal SystemConsoleToolProcess(Process process)
        {
            _process = process;
            _stdout = process.StandardOutput.ReadToEndAsync();
            _stderr = process.StandardError.ReadToEndAsync();
        }

        public int ExitCode => _process.ExitCode;

        public async Task<string> ReadOutputAsync()
        {
            await Task.WhenAll(_stdout, _stderr).ConfigureAwait(false);
            return _stdout.Result + _stderr.Result;
        }

        public Task WaitForExitAsync(CancellationToken cancellationToken)
        {
            return _process.WaitForExitAsync(cancellationToken);
        }

        public void KillTree()
        {
            _process.Kill(true);
        }

        public void Dispose()
        {
            _process.Dispose();
        }
    }
}
