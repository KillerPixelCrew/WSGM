using System;
using System.ComponentModel;
using Avalonia.Threading;
using WSGM.Core;
using WSGM.Input;
using CanonicalControllerSample = LibHandheld.Contracts.CanonicalControllerSample;

namespace WSGM.Shell;

/// <summary>
///     Carries external controllers into the managed virtual target while a game wrapper holds Steam Input
///     away from Steam.
/// </summary>
/// <remarks>
///     <para>
///         Under a wrapper lease Steam reads no controller, so Steam Input gives the game nothing. An Xbox
///         pad still reaches the game through XInput, and the handheld through WSGM's virtual target, but
///         a Steam Controller has no gamepad interface without Steam and a PlayStation pad none an XInput
///         game reads. Imported Xbox games launched controller only hold such a lease for their whole
///         session (<c>docs\packaged-game-launcher.md</c>), and so does <c>WSGM.Launch --input-lease</c>.
///     </para>
///     <para>
///         The bridge reads those pads through WSGM's one SDL pump on the UI thread and joins them to the
///         handheld's sample, so the game sees one controller driven by either. It runs only while the
///         wrapper marker exists and controller management is Active; a target that is not live, a WSGM
///         surface holding the controller and blocked forwarding all keep it out of the game.
///     </para>
/// </remarks>
internal sealed class ExternalControllerBridge : IDisposable
{
    private static readonly TimeSpan WatchInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(4);

    private readonly ControllerManager _controllers;
    private readonly DispatcherTimer _poll;
    private readonly DispatcherTimer _watch;
    private readonly Func<bool> _wrapperLeaseActive;
    private bool _active;
    private int _carried = -1;
    private bool _disposed;
    private CanonicalControllerSample? _last;

    /// <summary>Creates the bridge and starts watching for a wrapper lease. UI thread only.</summary>
    /// <param name="controllers">The controller manager whose target the pads join.</param>
    /// <param name="wrapperLeaseActive">Reads whether a game wrapper holds Steam Input; null reads the shared marker.</param>
    internal ExternalControllerBridge(ControllerManager controllers, Func<bool>? wrapperLeaseActive = null)
    {
        _controllers = controllers;
        _wrapperLeaseActive = wrapperLeaseActive ?? ReadWrapperLease;
        // The callback constructor auto-starts; both timers start only where this class says so.
        _poll = new DispatcherTimer(DispatcherPriority.Input) { Interval = PollInterval };
        _poll.Tick += (_, _) => Poll();
        _watch = new DispatcherTimer(DispatcherPriority.Background) { Interval = WatchInterval };
        _watch.Tick += (_, _) => Reconcile();
        _watch.Start();
    }

    /// <summary>Stops both timers and hands the target back to the handheld alone.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _watch.Stop();
        Stop("WSGM is shutting down");
    }

    /// <summary>Whether external controllers are carried to the virtual target.</summary>
    /// <param name="wrapperLease">Whether a game wrapper holds Steam Input away from Steam.</param>
    /// <param name="state">Controller management's state.</param>
    /// <returns>True only for a wrapper lease while a target is driven.</returns>
    /// <remarks>
    ///     Without the lease Steam still reads every controller, and carrying them too would give the game
    ///     each press twice: once from Steam Input and once from the target.
    /// </remarks>
    internal static bool Wanted(bool wrapperLease, ControllerManagementState state)
    {
        return wrapperLease && state is ControllerManagementState.Active;
    }

    private void Reconcile()
    {
        if (_disposed)
        {
            return;
        }

        var wanted = Wanted(_wrapperLeaseActive(), _controllers.State);
        if (wanted == _active)
        {
            return;
        }

        if (wanted)
        {
            _active = true;
            _carried = -1;
            _last = null;
            SdlGamepads.EnsureInitialized();
            Log.Info("External controller bridge: on, a game wrapper holds Steam Input.");
            _poll.Start();
            return;
        }

        Stop("the wrapper lease ended or controller management is not active");
    }

    private void Stop(string reason)
    {
        _poll.Stop();
        if (!_active)
        {
            return;
        }

        _active = false;
        _last = null;
        _controllers.Forwarding.SubmitExternal(null);
        Log.Info($"External controller bridge: off, {reason}.");
    }

    private void Poll()
    {
        var carried = SdlGamepads.ReadExternal(_controllers.Forwarding.UiPad, DateTimeOffset.UtcNow, out var sample);
        if (carried != _carried)
        {
            _carried = carried;
            Log.Info($"External controller bridge: carrying {carried} controller(s).");
        }

        CanonicalControllerSample? current = carried == 0 ? null : sample;
        if (Same(current, _last))
        {
            return;
        }

        _last = current;
        _controllers.Forwarding.SubmitExternal(current);
    }

    /// <summary>Compares two bridged states, ignoring when they were read.</summary>
    private static bool Same(CanonicalControllerSample? left, CanonicalControllerSample? right)
    {
        if (left is not { } first || right is not { } second)
        {
            return left is null && right is null;
        }

        return first with { Timestamp = default } == second with { Timestamp = default };
    }

    private static bool ReadWrapperLease()
    {
        try
        {
            return WrapperInputLeaseMarker.IsActive();
        }
        catch (Win32Exception ex)
        {
            Log.Change("external-bridge-wrapper-marker",
                $"External controller bridge: wrapper lease state unavailable: {ex.Message}", LogLevel.Warn);
            return false;
        }
    }
}
