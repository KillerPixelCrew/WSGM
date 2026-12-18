using System;
using CanonicalControllerSample = LibHandheld.Contracts.CanonicalControllerSample;

namespace WSGM.Input;

/// <summary>The pure half of the external controller bridge: which pads it carries and how they join the managed pad.</summary>
/// <remarks>
///     While a game wrapper holds the Steam Input lease, Steam reads no controller, so a controller without
///     a gamepad interface of its own, such as a Steam Controller, reaches the game only through WSGM's
///     virtual target. See <c>docs\packaged-game-launcher.md</c>.
/// </remarks>
internal static class ExternalControllerSample
{
    /// <summary>Whether an external SDL pad is carried to the virtual target.</summary>
    /// <param name="xinputNative">Whether the pad is an Xbox controller Windows already presents through XInput.</param>
    /// <param name="ownDevice">Whether the pad is WSGM's own virtual target or hidden physical controller.</param>
    /// <returns>True for a foreign pad the game cannot read on its own.</returns>
    /// <remarks>
    ///     An Xbox pad is left alone: under the lease the game reads it directly, and carrying it too would
    ///     press every button twice.
    /// </remarks>
    internal static bool Bridges(bool xinputNative, bool ownDevice)
    {
        return !xinputNative && !ownDevice;
    }

    /// <summary>Converts an SDL stick axis to the canonical range.</summary>
    /// <param name="raw">SDL's value, -32768 to 32767.</param>
    /// <param name="invert">True for a vertical axis: SDL is positive down, the canonical sample positive up.</param>
    /// <returns>The axis from -1 to 1.</returns>
    internal static float Stick(short raw, bool invert)
    {
        var value = Math.Clamp(raw / (float)short.MaxValue, -1f, 1f);
        return invert ? -value : value;
    }

    /// <summary>Converts an SDL trigger axis to the canonical range.</summary>
    /// <param name="raw">SDL's value, 0 to 32767.</param>
    /// <returns>The trigger from 0 to 1.</returns>
    internal static float Trigger(short raw)
    {
        return Math.Clamp(raw / (float)short.MaxValue, 0f, 1f);
    }

    /// <summary>Joins the external controllers' state to the handheld's own sample.</summary>
    /// <param name="physical">The managed controller's latest sample, or a neutral one.</param>
    /// <param name="external">The combined external controllers.</param>
    /// <returns>Buttons held on either; each stick and trigger from whichever is further from rest.</returns>
    /// <remarks>
    ///     Either controller drives the game without the other having to be at rest, and a control
    ///     released on one is never latched by the other. Touch, capacitive and motion stay the handheld's,
    ///     since the bridge reads none of them. Allocation-free.
    /// </remarks>
    internal static CanonicalControllerSample Merge(CanonicalControllerSample physical,
        CanonicalControllerSample external)
    {
        var (leftX, leftY) = Further(physical.LeftStickX, physical.LeftStickY, external.LeftStickX,
            external.LeftStickY);
        var (rightX, rightY) = Further(physical.RightStickX, physical.RightStickY, external.RightStickX,
            external.RightStickY);
        return physical with
        {
            Timestamp = physical.Timestamp > external.Timestamp ? physical.Timestamp : external.Timestamp,
            Buttons = physical.Buttons | external.Buttons,
            LeftStickX = leftX,
            LeftStickY = leftY,
            RightStickX = rightX,
            RightStickY = rightY,
            LeftTrigger = Math.Max(physical.LeftTrigger, external.LeftTrigger),
            RightTrigger = Math.Max(physical.RightTrigger, external.RightTrigger)
        };
    }

    private static (float X, float Y) Further(float firstX, float firstY, float secondX, float secondY)
    {
        // A stick is chosen whole: mixing one pad's X with the other's Y would point it somewhere neither
        // hand did.
        return secondX * secondX + secondY * secondY > firstX * firstX + firstY * firstY
            ? (secondX, secondY)
            : (firstX, firstY);
    }
}
