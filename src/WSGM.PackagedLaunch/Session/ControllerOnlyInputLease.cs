using System;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using SteamInterop;
using WSGM.Core;

namespace WSGM.PackagedLaunch;

/// <summary>Which packaged sessions hold Steam Input away from Steam.</summary>
public static class PackagedInputLeasePolicy
{
    /// <summary>Whether a session holds the Steam Input lease for its whole lifetime.</summary>
    /// <param name="mode">The input mode the shortcut asked for.</param>
    /// <returns>True for controller-only, false for the Steam overlay route.</returns>
    /// <remarks>
    ///     <para>
    ///         Steam Input's virtual pads exist only inside a process that carries Steam's renderer, which
    ///         hooks XInput, Windows.Gaming.Input and GameInput there. A controller-only game carries
    ///         nothing of Steam, so Steam Input has nothing to give it: Steam keeps every controller it
    ///         reads on the desktop layout, which turns a Steam Controller into a mouse and adds mouse and
    ///         keyboard input to any other pad, and the shortcut's own Steam Input setting never applies
    ///         because the game's window is not one Steam recognises. That was issue #295.
    ///     </para>
    ///     <para>
    ///         Holding the lease takes the controllers from Steam for the session. The game then reads the
    ///         virtual Xbox 360 target and any Xbox pad directly, and WSGM carries the controllers it
    ///         cannot read, such as a Steam Controller, into that target. The overlay route never holds
    ///         it: there Steam Input reaches the game through the renderer, and the lease would take it
    ///         away.
    ///     </para>
    /// </remarks>
    public static bool HoldsLease(RequestedInputMode mode)
    {
        return mode is RequestedInputMode.ControllerOnly;
    }
}

/// <summary>Owns a controller-only session's Steam Input block lease and its wrapper marker.</summary>
/// <remarks>
///     The same lease and marker <c>WSGM.Launch --input-lease</c> holds, through the shim Steam loaded
///     itself and never by injection. The marker tells WSGM a wrapper holds Steam Input, which routes its
///     OEM Steam buttons through Big Picture's shortcuts and starts the external controller bridge.
///     Acquisition fails open: the game still starts, with Steam's desktop layout on the controllers as
///     before. A launcher Steam kills drops the lease with its pipe.
/// </remarks>
internal sealed class ControllerOnlyInputLease : IDisposable
{
    private readonly SteamInputClient _client;
    private SteamInputBlockLease? _lease;
    private SafeWaitHandle? _marker;

    private ControllerOnlyInputLease(SteamInputClient client)
    {
        _client = client;
    }

    /// <summary>Releases the lease, asks Steam to rediscover its controllers and drops the marker.</summary>
    public void Dispose()
    {
        // The marker goes first: WSGM stops carrying external controllers before Steam takes them back.
        Interlocked.Exchange(ref _marker, null)?.Dispose();
        var lease = Interlocked.Exchange(ref _lease, null);
        if (lease is not null)
        {
            try
            {
                var outcome = lease.Release();
                PackagedLaunchLog.Info($"Released the Steam Input block lease (recovery={outcome.Recovery}).");
                if (outcome.RecoveryMessage is { Length: > 0 } message)
                {
                    PackagedLaunchLog.Warn($"Steam controller recovery unavailable: {message}");
                }
            }
            catch (Exception ex)
            {
                // Closing the pipe is what lifts the block, and the native release closes it on failure
                // too; only the recovery handshake is lost.
                PackagedLaunchLog.Warn($"The Steam Input lease release handshake failed: {ex.Message}");
            }
        }

        _client.Dispose();
    }

    /// <summary>Takes Steam Input from Steam for a controller-only session, or returns null when it cannot.</summary>
    /// <returns>An owner to keep until the session ends, or null after a logged failure.</returns>
    internal static ControllerOnlyInputLease? TryAcquire()
    {
        SteamInputClient? client = null;
        ControllerOnlyInputLease? owner = null;
        try
        {
            // Injection stays off: this launcher writes into Steam no more than WSGM does.
            client = new SteamInputClient(new SteamInputClientOptions { AllowInjection = false });
            owner = new ControllerOnlyInputLease(client);
            owner._lease = client.Acquire();
            owner._marker = WrapperInputLeaseMarker.Hold();
            PackagedLaunchLog.Info(
                "Holding the Steam Input block lease for this controller-only session, so Steam's desktop "
                + "layout leaves the controllers to the game.");
            return owner;
        }
        catch (Exception ex)
        {
            if (owner is not null)
            {
                owner.Dispose();
            }
            else
            {
                client?.Dispose();
            }

            PackagedLaunchLog.Warn(
                $"Could not take Steam Input from Steam ({ex.Message}). The game starts anyway, and Steam's "
                + "desktop layout stays on external controllers. Turn on Steam Input Management in WSGM's "
                + "settings so the next launch can.");
            return null;
        }
    }
}
