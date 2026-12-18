using System;
using System.IO;
using System.Threading;
using Microsoft.Win32;
using WSGM.Core;

namespace WSGM.PackagedLaunch;

/// <summary>
///     The launcher Steam starts for an imported Xbox, UWP or MSIX game.
/// </summary>
/// <remarks>
///     <para>
///         Steam launches this, Windows activates the packaged game somewhere outside Steam's launch
///         tree, and this process stays alive for the whole session so Steam keeps the shortcut in a
///         running state. It holds the game's processes in a kill-on-close job, so stopping the
///         shortcut in Steam actually stops the game.
///     </para>
///     <para>
///         Composition only: parse, recover, activate, classify, choose a route, supervise, exit.
///         Every decision worth arguing about lives in a type of its own, and the two that decide
///         whether anything is written into the game — <see cref="LaunchRouteSelector" /> and
///         <see cref="GameSessionExitDecision" /> — are pure.
///     </para>
/// </remarks>
internal static class Program
{
    private const int ExitBadArguments = 2;

    /// <summary>
    ///     The game could not be started: activation failed, or in follow mode the launcher program
    ///     did not start.
    /// </summary>
    internal const int ExitActivationFailed = 3;

    private const int ExitRefused = 4;

    /// <summary>A package is still recorded as exempt after a recovery sweep.</summary>
    private const int ExitRecoveryIncomplete = 7;

    // Held for the process lifetime: the delegate is passed to Windows, and letting it be collected
    // would leave a dangling callback for the one event this exists to catch.
    private static NativeMethods.ConsoleCtrlHandler? _consoleHandler;

    [STAThread]
    internal static int Main(string[] args)
    {
        // A follow request carries another program's arguments verbatim, which the argument array
        // Windows split has already lost, so it is parsed from the raw command line.
        if (args.Length > 0 && args[0] == "--follow")
        {
            return Follow();
        }

        if (!PackagedLaunchCommand.TryParse(args, out var command, out var error))
        {
            Console.Error.WriteLine(error);
            Console.Error.WriteLine();
            Console.Error.WriteLine(PackagedLaunchCommand.Usage);
            PackagedLaunchLog.Error($"Refused the command line: {error}");
            return ExitBadArguments;
        }

        switch (command.Action)
        {
            case PackagedLaunchAction.Managed:
                HideConsole();
                return ManagedContentLaunch.Run(command.ManagedIdentity!);
            case PackagedLaunchAction.Help:
                Console.WriteLine(PackagedLaunchCommand.Usage);
                return 0;
            case PackagedLaunchAction.Recover:
                return Recover();
            case PackagedLaunchAction.Activate:
                return Activate(command.ActivateAumid!);
            default:
                return Launch(command.Request!);
        }
    }

    /// <summary>Activates a packaged application for a Program entry and exits; nothing is supervised.</summary>
    /// <param name="aumid">The application to activate.</param>
    /// <returns>Zero when Windows activated it.</returns>
    private static int Activate(string aumid)
    {
        HideConsole();
        PackagedLaunchLog.Info($"Activating {aumid}, {PrivilegeJournal.Elevation()}.");
        if (XboxAppExperience.Applies(aumid))
        {
            SelectXboxAppExperience();
        }

        var result = PackageActivation.Activate(aumid, null);
        if (result.Succeeded)
        {
            PackagedLaunchLog.Info($"{aumid}: {result.Detail}");
            return 0;
        }

        PackagedLaunchLog.Error(result.Detail);
        return ExitActivationFailed;
    }

    /// <summary>Keeps the Xbox app in its own Win32 dashboard instead of the UWP app Game Mode cannot show.</summary>
    /// <remarks>
    ///     This runs as the normal user, so the value lands in that user's hive, where the Xbox app reads
    ///     it. A failed write is logged and activation still proceeds; the app then makes its own choice.
    /// </remarks>
    private static void SelectXboxAppExperience()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(XboxAppExperience.SettingsKey, true);
            if (!XboxAppExperience.NeedsSelection(key.GetValue(XboxAppExperience.SelectorValue)))
            {
                return;
            }

            key.SetValue(XboxAppExperience.SelectorValue, XboxAppExperience.NewExperience,
                RegistryValueKind.DWord);
            PackagedLaunchLog.Info(
                $"Selected the Xbox app's own dashboard ({XboxAppExperience.SelectorValue}=1). "
                + "Xbox app 2612.1001.23.0 or later honors it; older versions open the UWP app, "
                + "which Game Mode cannot show.");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException
                                       or IOException)
        {
            PackagedLaunchLog.Warn($"Could not select the Xbox app's own dashboard: {ex.GetType().Name}.");
        }
    }

    /// <summary>Starts another launcher's game and supervises it until it exits.</summary>
    /// <remarks>
    ///     The line comes from <c>GetCommandLineW</c>. <see cref="Environment.CommandLine" /> is not the
    ///     raw line: .NET rebuilds it from the argument array Windows already split, so a folder ending
    ///     in a backslash has swallowed its closing quote by then, and a launcher argument such as
    ///     <c>--exec="launch Pro"</c> comes back re-quoted.
    /// </remarks>
    private static int Follow()
    {
        if (!PackagedLaunchCommand.TryParseFollow(RawCommandLine.Arguments(NativeMethods.CommandLine()),
                out var request, out var error))
        {
            Console.Error.WriteLine(error);
            Console.Error.WriteLine();
            Console.Error.WriteLine(PackagedLaunchCommand.Usage);
            PackagedLaunchLog.Error($"Refused the command line: {error}");
            return ExitBadArguments;
        }

        HideConsole();
        if (request.Directory.Length > 0 && !ManagedContentLaunch.FollowedFolderPresent(request.Directory))
        {
            return ExitActivationFailed;
        }

        using CancellationTokenSource cancellation = new();
        var shutdown = new ShutdownRequest(cancellation.Cancel);
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            shutdown.Request();
        };
        return FollowSession.Run(request, cancellation.Token);
    }

    /// <summary>Releases package exemptions left behind by a launcher that was killed.</summary>
    /// <returns>
    ///     Zero when the journal is empty afterwards. Anything else means a package is still exempt,
    ///     either because a launcher is running it or because its release failed, and uninstall
    ///     refuses on that answer rather than deleting the only record that could put it back.
    /// </returns>
    private static int Recover()
    {
        var journal = Journal();
        var released = PackageDebugExemption.ReleaseAbandoned(journal);
        PackagedLaunchLog.Info(released == 0
            ? "Package lifetime recovery: nothing released."
            : $"Package lifetime recovery: released {released} stale exemption(s).");
        if (journal.IsSettled())
        {
            return 0;
        }

        PackagedLaunchLog.Warn(
            "Package lifetime recovery: an exemption is still recorded, for a running game or a "
            + "release that failed.");
        return ExitRecoveryIncomplete;
    }

    private static int Launch(PackagedLaunchRequest request)
    {
        PackagedLaunchLog.Info(
            $"Launching {request.Aumid} as {(request.Mode is PackagedLaunchMode.SteamOverlay
                ? "steam-overlay"
                : "controller-only")}"
            + $"{(request.Multiplayer ? ", marked multiplayer" : "")}"
            + $"{(request.AcknowledgedBanRisk ? ", ban risk acknowledged" : "")}, "
            + $"{PrivilegeJournal.Elevation()}.");

        // A console under Big Picture steals the foreground, and foreground attribution is what
        // Steam Input follows. The subsystem stays Console because a windowless wrapper is treated
        // by Steam as a game and hooked; the window is simply hidden once the log is open.
        HideConsole();

        // Before activating anything: a previous launcher that Steam killed may have left this or
        // another package permanently exempt from lifetime management.
        PackageDebugExemption.ReleaseAbandoned(Journal());

        using CancellationTokenSource cancellation = new();
        var shutdown = new ShutdownRequest(cancellation.Cancel);
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            shutdown.Request();
        };

        // Before activation, so Steam's desktop layout never reaches the game's first frames. Disposed when
        // this method returns, which is after the session, whatever its outcome.
        using var inputLease = PackagedInputLeasePolicy.HoldsLease(Requested(request.Mode))
            ? ControllerOnlyInputLease.TryAcquire()
            : null;

        var activation = PackageActivation.Activate(request.Aumid, request.GameArguments);
        PackagedLaunchLog.Info(activation.Detail);
        if (!activation.Succeeded)
        {
            PackagedLaunchLog.Error(
                "Activation failed, so this wrapper is exiting rather than leaving Steam showing a "
                + "game that never started.");
            return ExitActivationFailed;
        }

        var seed = activation.SeedProcessId > 0
            ? ProcessInspector.Describe(activation.SeedProcessId)
            : null;
        var packageFullName = activation.SeedProcessId > 0
            ? PackageIdentity.FullNameOf(activation.SeedProcessId)
            : null;
        packageFullName ??= PackageIdentity.ResolveFullName(request.PackageFamilyName);

        var installPath = packageFullName is null ? null : PackageIdentity.InstallPathOf(packageFullName);
        var (runtime, evidence) = seed is null
            ? (PackagedRuntime.Unknown, "Activation returned no process to classify.")
            : PackageIdentity.Classify(seed, installPath);
        PackagedLaunchLog.Info($"Runtime: {runtime}. {evidence}");

        var decision = LaunchRouteSelector.Select(Requested(request.Mode), runtime);
        PackagedLaunchLog.Info($"Route: {decision.Route}. {decision.Reason}");

        using GameSessionJob job = new();
        using PackageDebugExemption exemption = new(Journal());
        InstallShutdownHandlers(shutdown);

        // After activation on purpose: IPackageDebugSettings takes a running package out of
        // lifetime management, and nothing can suspend a game in the seconds before this runs.
        // A package that could not be exempted can be suspended the moment the overlay or Alt-Tab
        // takes the foreground, so the session reports degraded rather than a clean completion.
        var exempted = false;
        if (packageFullName is { } fullName)
        {
            exempted = exemption.Request(fullName, Environment.ProcessId,
                ProcessInspector.StartedAt(Environment.ProcessId));
        }
        else
        {
            PackagedLaunchLog.Warn(
                $"No installed package matches {request.PackageFamilyName}, so it cannot be exempted "
                + "from lifetime management and may be suspended when it loses the foreground.");
        }

        PrivilegeJournal privileges = new();
        GameInjector injector = new(privileges);
        var degraded = decision.Degraded || !exempted;

        // Before the game exists. The helper activation returned is the only place Steam's handoff
        // can still be influenced; once the game is running it is too late for this route.
        if (decision.Route is LaunchRoute.PackagedWin32Overlay)
        {
            var prepared = new PackagedWin32OverlayRoute(injector).Prepare(activation.SeedProcessId);
            PackagedLaunchLog.Info(prepared.Detail);
            if (!prepared.Succeeded)
            {
                // The game still launches. The user asked to play, and Steam's running state and
                // containment are worth keeping even when the overlay is not.
                degraded = true;
            }
        }

        AppContainerOverlayRoute? appContainer = null;
        if (decision.Route is LaunchRoute.AppContainerOverlay)
        {
            appContainer = new AppContainerOverlayRoute(injector);
            var prepared = appContainer.Prepare(activation.SeedProcessId, request.Diagnostics);
            PackagedLaunchLog.Info(prepared.Detail);
            degraded |= prepared.Degraded || !prepared.Succeeded;
        }

        // For every AppContainer title, whatever the route and whether or not its setup worked. It
        // writes nothing into the game: it is this wrapper's own window, the only one Steam can
        // activate to resume the game, and it raises the game's CoreWindow over
        // ApplicationFrameHost's frame because the foreground window's owner is what Steam Input
        // follows.
        GameForegroundProxy? proxy = null;
        if (runtime is PackagedRuntime.AppContainer && activation.SeedProcessId > 0)
        {
            proxy = new GameForegroundProxy();
            proxy.SetTarget(activation.SeedProcessId);
        }

        var reported = false;
        var rendererChecked = false;

        // Declared before it is built so the observation callback can mark the session degraded:
        // the callback only ever runs from inside Run, long after the assignment.
        GameSessionSupervisor? supervisor = null;
        supervisor = new GameSessionSupervisor(request.PackageFamilyName, job, facts =>
        {
            if (request.ReportPrivileges && !reported)
            {
                reported = true;
                PrivilegeJournal.ReportAccess(facts.Id);
            }

            // The one reconciliation SetTarget does can land before the game's CoreWindow is inside
            // the foreground frame, and attaching it raises no further foreground event. Without
            // this, Steam Input keeps following ApplicationFrameHost until the user alt-tabs. The
            // target stays the process activation returned: a later process of the same package can
            // be a helper with no CoreWindow, and retargeting to it would break the repair.
            proxy?.ReconcileForeground();

            // Observation, not repair. Whether Steam's handoff reached the process that owns the
            // swap chain is the one thing this route cannot assume, and a game without the renderer
            // is reported rather than written to.

            if (decision.Route is LaunchRoute.PackagedWin32Overlay && !rendererChecked
                                                                   && !GameSessionJob.IsLaunchHelper(facts))
            {
                rendererChecked = true;
                if (PackagedWin32OverlayRoute.RendererReached(facts))
                {
                    PackagedLaunchLog.Info(
                        $"Steam's renderer is present in {facts.Name} ({facts.Id}).");
                }
                else
                {
                    PackagedLaunchLog.Warn(
                        $"Steam's renderer is not in {facts.Name} ({facts.Id}). The overlay will not "
                        + "draw for this title, and nothing is injected to force it.");
                    supervisor!.Degraded = true;
                }
            }
        })
        {
            Degraded = degraded
        };

        int outcomeCode;
        try
        {
            var outcome = supervisor.Run(activation.SeedProcessId, cancellation.Token);
            if (outcome is GameSessionOutcome.Cancelled)
            {
                // The job is kill-on-close and this method is about to close it. A cancellation
                // says the game is left running, so the containment has to be let go first.
                job.Abandon();
            }

            // While the game is still alive: the bridge's own counters live in its address space.
            if (outcome is not GameSessionOutcome.Completed and not GameSessionOutcome.Degraded)
            {
                appContainer?.Report(activation.SeedProcessId);
            }

            PackagedLaunchLog.Info(Describe(outcome));
            outcomeCode = GameSessionExitDecision.ExitCode(outcome);
        }
        finally
        {
            proxy?.Dispose();
            appContainer?.Dispose();
        }

        return outcomeCode;
    }

    /// <summary>Maps the shortcut's vocabulary to the launcher's own.</summary>
    /// <remarks>Exhaustive on purpose: a mode added to the contract stops this compiling.</remarks>
    private static RequestedInputMode Requested(PackagedLaunchMode mode)
    {
        return mode switch
        {
            PackagedLaunchMode.SteamOverlay => RequestedInputMode.SteamOverlay,
            PackagedLaunchMode.ControllerOnly => RequestedInputMode.ControllerOnly,
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown launch mode.")
        };
    }

    private static string Describe(GameSessionOutcome outcome)
    {
        return outcome switch
        {
            GameSessionOutcome.Completed => "The game exited; releasing Steam's running state.",
            GameSessionOutcome.Degraded =>
                "The game exited. The session ran without everything that was asked of it.",
            GameSessionOutcome.NeverAppeared =>
                "No process carrying this package appeared, so there is nothing to supervise.",
            GameSessionOutcome.Cancelled => "Stop requested; leaving the game running and exiting.",
            _ => "The session ended."
        };
    }

    private static PackageDebugRecoveryRecord Journal()
    {
        return new PackageDebugRecoveryRecord(
            PackageDebugRecoveryRecord.DefaultPath,
            static (processId, startedUtc) =>
            {
                if (processId == Environment.ProcessId)
                {
                    return true;
                }

                var started = ProcessInspector.StartedAt(processId);
                if (started is null)
                {
                    return false;
                }

                // A live process id proves nothing on its own: Windows reuses them, and the record
                // is only this process's if it started when the record says it did.
                return startedUtc is null
                       || Math.Abs((started.Value - startedUtc.Value).TotalSeconds) < 2;
            });
    }

    private static void HideConsole()
    {
        var window = NativeMethods.GetConsoleWindow();
        if (window == IntPtr.Zero)
        {
            return;
        }

        NativeMethods.ShowWindow(window, NativeMethods.SwHide);
        PackagedLaunchLog.SuppressConsole();
    }

    /// <summary>Requests cancellation on the shutdowns Windows lets a console process see.</summary>
    /// <remarks>
    ///     The launch scope alone retires its COM exemption. Abrupt termination can prevent that
    ///     scope from unwinding, which is exactly why the recovery journal exists.
    /// </remarks>
    private static void InstallShutdownHandlers(ShutdownRequest shutdown)
    {
        _consoleHandler = _ =>
        {
            shutdown.Request();
            return false;
        };
        NativeMethods.SetConsoleCtrlHandler(_consoleHandler, true);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { shutdown.Request(); };
    }
}
