using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SteamUiToolkit;
using WSGM.Core;
using WSGM.Interop;
using OemControlDescriptor = LibHandheld.Contracts.OemControlDescriptor;
using OemControlEdge = LibHandheld.Contracts.OemControlEdge;
using OemControlEvent = LibHandheld.Contracts.OemControlEvent;
using OemControlPlacement = LibHandheld.Contracts.OemControlPlacement;

namespace WSGM.Shell;

/// <summary>
///     Handles the handheld's power button when its definition can read both edges: a short press runs
///     the configured action, a long press opens a power menu (Steam's in Game Mode, the overlay's on the
///     desktop).
/// </summary>
/// <remarks>
///     <para>
///         The device publishes a <see cref="OemControlPlacement.Power" /> control only while it is reading
///         the button. Its arrival takes Windows' own handling over (<see cref="PowerButtonTakeover" />); its
///         departure, a detached device and disposal give the button back, so a model or a moment where WSGM
///         cannot see the button leaves it to Windows. A suspend keeps the takeover, because the press that
///         wakes the machine must not run Windows' action.
///     </para>
///     <para>
///         The long press acts while the button is still held. The short press acts on release: suspending
///         with the button down made Windows offer its own slide-to-shut-down after the wake (Atlas 8,
///         2026-11-01). A press while the display is off, or within the settle time after a wake, belongs to
///         the wake and runs no action. Edges arrive on the device's reader threads; every decision is taken
///         under one lock and the actions run on the thread pool.
///     </para>
///     <para>
///         The user can turn the handling off (<see cref="UpdateHandling" />). The button then stays with
///         Windows while the control is published, a takeover in place is given back and presses are
///         ignored; <see cref="Readable" /> still reports the control so the switch stays offered (#294).
///     </para>
///     <para>
///         Windows' own action is Do nothing during the takeover and its Button Converter drops quick taps,
///         so a press on a dark display lights it here instead of relying on Windows (#294). A press after
///         WSGM requested standby (<see cref="NoteStandbyRequested" />) also counts as a wake until the
///         display or a resume is seen: Modern Standby can freeze WSGM before the display-off notification
///         is handled, and on the wake the waking press can be read before that notification, which
///         re-entered standby (#294).
///     </para>
/// </remarks>
internal sealed class PowerButtonCoordinator : IDisposable
{
    /// <summary>How long a hold must last to count as a long press.</summary>
    internal static readonly TimeSpan LongPress = TimeSpan.FromMilliseconds(1000);

    /// <summary>How long after a wake or a lit display a press is still part of that wake.</summary>
    internal static readonly TimeSpan WakeSettle = TimeSpan.FromMilliseconds(1500);

    private readonly ConfigStore _store;
    private readonly Action<ConfigStore> _restoreTakeover;
    private readonly Func<ConfigStore, bool> _takeOver;
    private readonly Func<ConfigStore, bool> _giveBack;
    private readonly Func<bool> _wakeDisplay;
    private readonly Lock _gate = new();
    private readonly Timer _longTimer;
    private readonly CancellationTokenSource _lifetime = new();
    private HandheldDeviceRuntime? _client;
    private PowerButtonServices? _services;
    private PowerButtonShortPress _shortPress = PowerButtonShortPress.Sleep;
    private string? _controlId;
    private string? _publishedId;
    private bool _handling = true;
    private string? _heldPress;
    private bool _longFired;
    private bool _ignoreHeld;
    private bool _displayOff;
    private bool _standbyRequested;
    private long _settleUntil;
    private bool _steamResumePending;
    private bool _shortPressRunning;
    private bool _takenOver;
    private bool _disposed;
    private Task _work = Task.CompletedTask;
    private Task _shortPressTask = Task.CompletedTask;

    /// <param name="store">The configuration Windows' original handling is saved to.</param>
    /// <param name="restoreTakeover">Restores Windows' handling, or null for the native implementation.</param>
    /// <param name="wakeDisplay">Lights a dark display, or null for an injected empty mouse move.</param>
    /// <param name="takeOver">Switches Windows' handling off, or null for the native implementation.</param>
    /// <param name="giveBack">Gives the button back to Windows, or null for the native implementation.</param>
    internal PowerButtonCoordinator(ConfigStore store, Action<ConfigStore>? restoreTakeover = null,
        Func<bool>? wakeDisplay = null, Func<ConfigStore, bool>? takeOver = null,
        Func<ConfigStore, bool>? giveBack = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _restoreTakeover = restoreTakeover ?? PowerButtonTakeover.RestoreBestEffort;
        _takeOver = takeOver ?? PowerButtonTakeover.TakeOver;
        _giveBack = giveBack ?? PowerButtonTakeover.Restore;
        _wakeDisplay = wakeDisplay ?? MouseInput.NudgeIdle;
        _longTimer = new Timer(_ => OnLongPress(), null, Timeout.Infinite, Timeout.Infinite);

        // A takeover left by a crash is undone until this session can read the button again.
        Enqueue("restore a left-over takeover", () => _restoreTakeover(_store));
    }

    /// <summary>Completes when queued takeover, restore and action work has finished.</summary>
    /// <summary>The short-press action started last, complete once its running state has cleared.</summary>
    internal Task ShortPressCompletion
    {
        get
        {
            lock (_gate)
            {
                return _shortPressTask;
            }
        }
    }

    internal Task Completion
    {
        get
        {
            lock (_gate)
            {
                return _work;
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            DetachUnderGate();
            ResetPressUnderGate();
            _publishedId = null;
            GiveBackUnderGate("WSGM is stopping");
        }

        _lifetime.Cancel();
        _longTimer.Dispose();
    }

    /// <summary>Supplies the session's actions; presses before this only update the held state.</summary>
    /// <param name="services">The session's action ports.</param>
    internal void ConfigureActions(PowerButtonServices services)
    {
        lock (_gate)
        {
            _services = services ?? throw new ArgumentNullException(nameof(services));
        }
    }

    /// <summary>Applies the configured short-press action.</summary>
    /// <param name="shortPress">The user's choice.</param>
    internal void UpdateConfiguration(PowerButtonShortPress shortPress)
    {
        lock (_gate)
        {
            _shortPress = shortPress;
        }
    }

    /// <summary>Applies whether WSGM handles the power button at all.</summary>
    /// <param name="handled">False leaves the button to Windows even while the device reads it.</param>
    internal void UpdateHandling(bool handled)
    {
        lock (_gate)
        {
            if (_disposed || _handling == handled)
            {
                return;
            }

            _handling = handled;
            if (!handled)
            {
                ResetPressUnderGate();
                GiveBackUnderGate("power button handling was turned off");
            }
            else if (_publishedId is not null)
            {
                _controlId = _publishedId;
                TakeOverUnderGate();
            }
        }
    }

    /// <summary>Whether WSGM handles the power button when the device reads it.</summary>
    internal bool Handling
    {
        get
        {
            lock (_gate)
            {
                return _handling;
            }
        }
    }

    /// <summary>Follows a new device cycle's power-button control and edges.</summary>
    /// <param name="client">The started device runtime; not owned.</param>
    internal void Attach(HandheldDeviceRuntime client)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            DetachUnderGate();
            _client = client;
            client.OemControlsReceived += OnControls;
            client.OemEventReceived += OnEvent;
        }
    }

    /// <summary>Stops following the device and gives the button back to Windows.</summary>
    internal void Detach()
    {
        lock (_gate)
        {
            DetachUnderGate();
            ResetPressUnderGate();
            ForgetPublishedUnderGate();
            GiveBackUnderGate("the device stopped");
        }
    }

    /// <summary>Forgets a held press across a device suspend, keeping the takeover for the wake.</summary>
    internal void Reset()
    {
        lock (_gate)
        {
            ResetPressUnderGate();
        }
    }

    /// <summary>Records this session's display turning off or on.</summary>
    /// <param name="off">Whether the display is now off.</param>
    internal void NoteDisplay(bool off)
    {
        bool woke;
        lock (_gate)
        {
            woke = _displayOff && !off;
            _displayOff = off;
        }

        if (woke)
        {
            // Modern Standby can wake with display notifications alone. Steam still needs the
            // resume matching its power-button preparation; NoteResume consumes it only once.
            NoteResume();
        }
    }

    /// <summary>Records that WSGM is about to request standby, or that the request was refused.</summary>
    /// <param name="requested">Whether a standby request is outstanding.</param>
    /// <remarks>
    ///     Modern Standby can freeze WSGM before the display-off notification is handled. On the wake the
    ///     waking press can then be read before that notification and would run the short-press action,
    ///     re-entering standby (#294). Until the display or a resume is seen, or one press answered it, the
    ///     next press therefore belongs to the wake.
    /// </remarks>
    internal void NoteStandbyRequested(bool requested)
    {
        lock (_gate)
        {
            _standbyRequested = requested;
        }
    }

    /// <summary>Records a system resume and tells Steam about it when its suspend screen preceded the sleep.</summary>
    internal void NoteResume()
    {
        PowerButtonServices? services;
        lock (_gate)
        {
            SettleUnderGate();
            ResetPressUnderGate();
            _standbyRequested = false;
            if (!_steamResumePending || _disposed)
            {
                return;
            }

            _steamResumePending = false;
            services = _services;
        }

        if (services is not null)
        {
            NotifySteamResumed(services);
        }
    }

    /// <summary>Whether a power-button control is published and Windows' handling is held off.</summary>
    internal bool Active
    {
        get
        {
            lock (_gate)
            {
                return _takenOver;
            }
        }
    }

    /// <summary>Whether the device publishes a power-button control, whether or not WSGM handles it.</summary>
    internal bool Readable
    {
        get
        {
            lock (_gate)
            {
                return _publishedId is not null;
            }
        }
    }

    /// <summary>Raised on a worker thread when <see cref="Active" /> or <see cref="Readable" /> changes.</summary>
    internal event Action? ActiveChanged;

    internal void OnControls(IReadOnlyList<OemControlDescriptor> controls)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            var power = controls.Where(control => control.Placement == OemControlPlacement.Power).ToList();
            var published = power.Count == 1 ? power[0].ControlId : null;
            if (power.Count > 1)
            {
                Log.Warn("Power button: the device published more than one power button; none is used.");
            }

            var readabilityChanged = (published is null) != (_publishedId is null);
            _publishedId = published;
            if (published is null)
            {
                ResetPressUnderGate();
                GiveBackUnderGate("the device no longer reads it");
            }
            else if (_handling)
            {
                _controlId = published;
                TakeOverUnderGate();
            }
            else if (readabilityChanged)
            {
                Log.Info("Power button: the device reads it, but handling is off; Windows keeps it.");
            }

            if (readabilityChanged)
            {
                Enqueue("report the power button's readability", () => ActiveChanged?.Invoke());
            }
        }
    }

    internal void OnEvent(OemControlEvent input)
    {
        var wakeDisplay = false;
        lock (_gate)
        {
            if (_disposed || _controlId is null || !string.Equals(input.ControlId, _controlId, StringComparison.Ordinal))
            {
                return;
            }

            if (input.Edge == OemControlEdge.Pressed)
            {
                if (_heldPress is not null)
                {
                    return;
                }

                _heldPress = input.DeduplicationId;
                _longFired = false;
                // A press while a short press is still being handled never starts another action, even
                // when that action completes before the release. A press that wakes the display, follows
                // WSGM's own standby request before the wake was seen, or comes right after a
                // wake, belongs to that wake.
                var running = _shortPressRunning;
                wakeDisplay = _displayOff || (_standbyRequested && !running);
                _ignoreHeld = running || wakeDisplay || Environment.TickCount64 < _settleUntil;
                if (!running)
                {
                    // One press answers a standby request whose display-off may never be reported.
                    _standbyRequested = false;
                }

                if (!_ignoreHeld)
                {
                    _longTimer.Change(LongPress, Timeout.InfiniteTimeSpan);
                    return;
                }

                if (wakeDisplay)
                {
                    Log.Info("Power button: press ignored, it is part of a wake; lighting the display.");
                }
                else if (!running)
                {
                    Log.Info("Power button: press ignored, it is part of a wake.");
                }
            }
            else
            {
                ReleaseUnderGate(input);
            }
        }

        // Windows' action is Do nothing during the takeover, so the press that wakes the display is ours to act on.
        if (wakeDisplay && !_wakeDisplay())
        {
            Log.Warn("Power button: the display could not be lit.");
        }
    }

    private void ReleaseUnderGate(OemControlEvent input)
    {
        if (!string.Equals(_heldPress, input.DeduplicationId, StringComparison.Ordinal))
        {
            return;
        }

        _longTimer.Change(Timeout.Infinite, Timeout.Infinite);
        var acted = _longFired || _ignoreHeld;
        _heldPress = null;
        if (acted || _shortPressRunning)
        {
            return;
        }

        var services = _services;
        var shortPress = _shortPress;
        if (services is null)
        {
            return;
        }

        _shortPressRunning = true;
        _shortPressTask = Run("handle a short press", async token =>
        {
            try
            {
                // The desktop menu consumes a short press; Game Mode always goes through Steam suspend.
                if (!services.InGameMode()
                    && await services.CloseDesktopPowerMenuAsync(token).ConfigureAwait(false))
                {
                    Log.Info("Power button: short press closed the power menu.");
                    return true;
                }

                await RunShortPressAsync(services, shortPress, token).ConfigureAwait(false);
                return true;
            }
            finally
            {
                lock (_gate)
                {
                    _shortPressRunning = false;
                }
            }
        });
    }

    private void OnLongPress()
    {
        lock (_gate)
        {
            if (_disposed || _heldPress is null || _longFired || _ignoreHeld || _shortPressRunning
                || _services is not { } services)
            {
                return;
            }

            _longFired = true;
            if (services.InGameMode())
            {
                Log.Info("Power button: long press, Steam power menu.");
                Run("open Steam's power menu", async token =>
                {
                    if (await services.OpenSteamPowerMenuAsync(token).ConfigureAwait(false))
                    {
                        return true;
                    }

                    Log.Warn("Power button: Steam's power menu could not be opened; showing WSGM's.");
                    return await services.ToggleDesktopPowerMenuAsync(token).ConfigureAwait(false);
                });
            }
            else
            {
                Log.Info("Power button: long press, power menu.");
                Run("open the power menu", services.ToggleDesktopPowerMenuAsync);
            }
        }
    }

    /// <summary>Runs Steam suspend in Game Mode, or the configured desktop action outside it.</summary>
    /// <param name="services">The session's action ports.</param>
    /// <param name="shortPress">The configured desktop action.</param>
    /// <param name="token">Cancels preparation when the session stops.</param>
    internal async Task RunShortPressAsync(PowerButtonServices services, PowerButtonShortPress shortPress,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var inGameMode = services.InGameMode();
        if (inGameMode)
        {
            shortPress = PowerButtonShortPress.SteamSuspend;
        }

        Log.Info($"Power button: short press, {shortPress}.");
        switch (shortPress)
        {
            case PowerButtonShortPress.Nothing:
                return;
            case PowerButtonShortPress.Sleep:
                await StandbyAsync(services).ConfigureAwait(false);
                return;
            case PowerButtonShortPress.SteamSuspend:
                if (!inGameMode)
                {
                    await StandbyAsync(services).ConfigureAwait(false);
                    return;
                }

                var result = await services.RunSteamSuspendFlowAsync(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (result is SteamSuspendFlowResult.TimedOut)
                {
                    // Steam can stay "suspending" after a failed preparation; its resume resets that.
                    NotifySteamResumed(services);
                }
                else if (result is SteamSuspendFlowResult.Completed)
                {
                    lock (_gate)
                    {
                        _steamResumePending = true;
                    }
                }
                else
                {
                    Log.Warn($"Power button: Steam's suspend screen did not run ({result}); sleeping directly.");
                }

                if (!await services.EnterStandbyAsync().ConfigureAwait(false))
                {
                    Log.Warn("Power button: Modern Standby could not be requested.");
                    if (result is SteamSuspendFlowResult.Completed)
                    {
                        lock (_gate)
                        {
                            _steamResumePending = false;
                        }

                        NotifySteamResumed(services);
                    }
                }

                return;
            case PowerButtonShortPress.Hibernate:
                services.RequestPowerAction(SessionPowerAction.Hibernate);
                return;
            case PowerButtonShortPress.Shutdown:
                services.RequestPowerAction(SessionPowerAction.Shutdown);
                return;
            case PowerButtonShortPress.Restart:
                services.RequestPowerAction(SessionPowerAction.Restart);
                return;
        }
    }

    private static async Task StandbyAsync(PowerButtonServices services)
    {
        if (!await services.EnterStandbyAsync().ConfigureAwait(false))
        {
            Log.Warn("Power button: Modern Standby could not be requested.");
        }
    }

    private void NotifySteamResumed(PowerButtonServices services)
    {
        Run("tell Steam the PC resumed", async token =>
        {
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
            budget.CancelAfter(TimeSpan.FromMinutes(2));
            return await services.NotifySteamResumedAsync(budget.Token).ConfigureAwait(false);
        });
    }

    private Task Run(string operation, Func<CancellationToken, Task<bool>> action)
    {
        var token = _lifetime.Token;
        var task = Task.Run(async () =>
        {
            if (!await action(token).ConfigureAwait(false))
            {
                Log.Warn($"Power button: could not {operation}.");
            }
        }, token);
        Log.Observe(task, $"Power button: {operation}");
        return task;
    }

    private void Enqueue(string operation, Action work)
    {
        lock (_gate)
        {
            _work = _work.ContinueWith(_ =>
            {
                try
                {
                    work();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Log.Error($"Power button: could not {operation}", ex);
                }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    private void TakeOverUnderGate()
    {
        if (_takenOver)
        {
            return;
        }

        _takenOver = true;
        Enqueue("take the power button over", () =>
        {
            _takeOver(_store);
            ActiveChanged?.Invoke();
        });
    }

    private void ForgetPublishedUnderGate()
    {
        if (_publishedId is null)
        {
            return;
        }

        _publishedId = null;
        Enqueue("report the power button's readability", () => ActiveChanged?.Invoke());
    }

    private void GiveBackUnderGate(string reason)
    {
        _controlId = null;
        if (!_takenOver)
        {
            return;
        }

        _takenOver = false;
        Log.Info($"Power button: Windows handles it again, because {reason}.");
        Enqueue("give the power button back", () =>
        {
            _giveBack(_store);
            ActiveChanged?.Invoke();
        });
    }

    private void SettleUnderGate()
    {
        _settleUntil = Environment.TickCount64 + (long)WakeSettle.TotalMilliseconds;
    }

    private void ResetPressUnderGate()
    {
        _heldPress = null;
        _longFired = false;
        _ignoreHeld = false;
        _longTimer.Change(Timeout.Infinite, Timeout.Infinite);
    }

    private void DetachUnderGate()
    {
        if (_client is not { } client)
        {
            return;
        }

        client.OemControlsReceived -= OnControls;
        client.OemEventReceived -= OnEvent;
        _client = null;
    }
}
