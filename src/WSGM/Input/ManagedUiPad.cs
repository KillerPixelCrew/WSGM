using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using WSGM.Core;
using CanonicalButtons = LibHandheld.Contracts.CanonicalButtons;
using CanonicalControllerSample = LibHandheld.Contracts.CanonicalControllerSample;
using PhysicalDeviceIdentity = LibHandheld.Contracts.PhysicalDeviceIdentity;

namespace WSGM.Input;

/// <summary>The managed controller as WSGM's own UI reads it: its latest buttons, polled like an SDL pad.</summary>
/// <remarks>
///     The plugin's sample path writes the newest physical buttons and <see cref="GamepadService" /> reads
///     them on its UI-thread tick, as HC reads the controller state on a timer. Edges, direction
///     auto-repeat and chords therefore behave exactly as they do for an SDL pad, and a control already
///     held when a surface opens produces no press. While the pad is active it replaces WSGM's own
///     controllers in SDL's list, because SDL sees the same hands through the virtual target and through
///     the hidden physical pad WSGM's HidHide allowlist entry still lets it read. Every other SDL pad,
///     such as an external controller, stays readable. Own controllers are matched by USB vendor and
///     product ID; while those are not known for every own controller, every SDL pad counts as own.
/// </remarks>
internal sealed class ManagedUiPad
{
    /// <summary>The canonical-to-UI button map, in canonical order.</summary>
    private static readonly (CanonicalButtons Canonical, GamepadButtons Ui)[] Map =
    [
        (CanonicalButtons.DPadUp, GamepadButtons.DPadUp),
        (CanonicalButtons.DPadDown, GamepadButtons.DPadDown),
        (CanonicalButtons.DPadLeft, GamepadButtons.DPadLeft),
        (CanonicalButtons.DPadRight, GamepadButtons.DPadRight),
        (CanonicalButtons.Menu, GamepadButtons.Start),
        (CanonicalButtons.View, GamepadButtons.Back),
        (CanonicalButtons.LeftStick, GamepadButtons.LeftThumb),
        (CanonicalButtons.RightStick, GamepadButtons.RightThumb),
        (CanonicalButtons.LeftShoulder, GamepadButtons.LeftShoulder),
        (CanonicalButtons.RightShoulder, GamepadButtons.RightShoulder),
        (CanonicalButtons.A, GamepadButtons.A),
        (CanonicalButtons.B, GamepadButtons.B),
        (CanonicalButtons.X, GamepadButtons.X),
        (CanonicalButtons.Y, GamepadButtons.Y),
        (CanonicalButtons.RearPaddle1, GamepadButtons.L4),
        (CanonicalButtons.RearPaddle2, GamepadButtons.R4),
        (CanonicalButtons.RearPaddle3, GamepadButtons.L5),
        (CanonicalButtons.RearPaddle4, GamepadButtons.R5),
        (CanonicalButtons.Guide, GamepadButtons.Steam),
        (CanonicalButtons.QuickAccess, GamepadButtons.QuickAccess),
        (CanonicalButtons.LeftPadClick, GamepadButtons.LeftPadPress),
        (CanonicalButtons.RightPadClick, GamepadButtons.RightPadPress)
    ];

    private volatile bool _active;
    private uint _buttons;

    /// <summary>The physical controller's USB keys, or null while any of them is unknown.</summary>
    private volatile uint[]? _physicalKeys;

    private volatile Func<ManagedControllerTarget?>? _target;

    /// <summary>Whether controller management is active, so this pad replaces WSGM's own SDL pads for the UI.</summary>
    internal bool IsActive => _active;

    /// <summary>The newest buttons, in the UI vocabulary.</summary>
    internal GamepadButtons Buttons => (GamepadButtons)Volatile.Read(ref _buttons);

    /// <summary>Records one physical sample. Allocation-free; called for every sample.</summary>
    /// <param name="sample">Validated physical sample from any producer thread; only its latest UI button state is retained.</param>
    internal void Publish(CanonicalControllerSample sample)
    {
        Volatile.Write(ref _buttons, (uint)Translate(sample));
    }

    /// <summary>Makes the pad the UI's source, or hands the UI back to SDL with nothing held.</summary>
    /// <param name="active">False clears held buttons before handing UI polling back to SDL; true enables this source.</param>
    internal void SetActive(bool active)
    {
        if (!active)
        {
            Volatile.Write(ref _buttons, 0);
        }

        _active = active;
    }

    /// <summary>Records the physical controller the handheld published, whose SDL pads the UI leaves out.</summary>
    /// <param name="devices">The published physical interfaces; empty while the handheld holds none.</param>
    /// <remarks>
    ///     Called on publication, not per sample. An interface without a parseable USB ID leaves the set
    ///     unknown, so every SDL pad stays out rather than reading the same hands twice.
    /// </remarks>
    internal void SetPhysicalDevices(IReadOnlyList<PhysicalDeviceIdentity> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);
        var keys = devices.Count == 0 ? null : new uint[devices.Count];
        for (var i = 0; keys is not null && i < devices.Count; i++)
        {
            var key = DeviceKeyOf(devices[i].VendorId, devices[i].ProductId);
            if (key == 0)
            {
                keys = null;
                break;
            }

            keys[i] = key;
        }

        _physicalKeys = keys;
        Log.Info(keys is null
            ? $"Managed UI pad: own physical controller unidentified ({devices.Count} interfaces); other SDL pads stay out."
            : $"Managed UI pad: own physical controller {Describe(keys)}; other SDL pads stay readable.");
    }

    /// <summary>Supplies the virtual target in effect, read on the UI poll so a target switch takes effect at once.</summary>
    /// <param name="target">Lock-free read of the effective target; null while none is in effect.</param>
    internal void TrackTarget(Func<ManagedControllerTarget?> target)
    {
        _target = target;
    }

    /// <summary>Whether an SDL pad is one of WSGM's own controllers, which the managed pad already reads.</summary>
    /// <param name="deviceKey">The pad's <see cref="SdlGamepads.PadSnapshot.DeviceKey" />.</param>
    /// <returns>True for the virtual target, the physical controller, an unidentified pad, or any pad while the own set is unknown.</returns>
    /// <remarks>
    ///     Allocation-free; called per SDL pad on the UI poll. A real controller with the virtual target's
    ///     IDs, such as a wired Xbox 360 pad while the target is Xbox 360, is left out as well.
    /// </remarks>
    internal bool IsOwnDevice(uint deviceKey)
    {
        var physical = _physicalKeys;
        if (deviceKey == 0 || physical is null || _target?.Invoke() is not { } target)
        {
            return true;
        }

        if (deviceKey == TargetDeviceKey(target))
        {
            return true;
        }

        foreach (var key in physical)
        {
            if (key == deviceKey)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The USB vendor and product ID VIIPER gives a virtual target.</summary>
    /// <param name="target">The virtual target.</param>
    /// <returns>The key in <see cref="SdlGamepads.PadSnapshot.DeviceKeyOf" /> form.</returns>
    internal static uint TargetDeviceKey(ManagedControllerTarget target)
    {
        return target switch
        {
            ManagedControllerTarget.SteamDeckComposite => SdlGamepads.PadSnapshot.DeviceKeyOf(0x28DE, 0x1205),
            ManagedControllerTarget.Xbox360 => SdlGamepads.PadSnapshot.DeviceKeyOf(0x045E, 0x028E),
            ManagedControllerTarget.DualShock4 => SdlGamepads.PadSnapshot.DeviceKeyOf(0x054C, 0x09CC),
            ManagedControllerTarget.DualSense => SdlGamepads.PadSnapshot.DeviceKeyOf(0x054C, 0x0CE6),
            ManagedControllerTarget.DualSenseEdge => SdlGamepads.PadSnapshot.DeviceKeyOf(0x054C, 0x0DF2),
            _ => 0
        };
    }

    /// <summary>Parses LibHandheld's four-digit hexadecimal USB IDs into a device key.</summary>
    /// <returns>The key, or 0 when either ID is missing or malformed.</returns>
    internal static uint DeviceKeyOf(string? vendorId, string? productId)
    {
        return ushort.TryParse(vendorId, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var vendor)
               && ushort.TryParse(productId, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture,
                   out var product)
            ? SdlGamepads.PadSnapshot.DeviceKeyOf(vendor, product)
            : 0;
    }

    private static string Describe(uint[] keys)
    {
        // One physical pad publishes an identity per HID interface; name each device once.
        return string.Join(", ", keys.Distinct().Select(key => $"{key >> 16:X4}:{key & 0xFFFF:X4}"));
    }

    /// <summary>Translates one canonical sample into the UI button vocabulary.</summary>
    /// <param name="sample">Canonical buttons, left stick and triggers.</param>
    /// <returns>UI button mask including synthesized stick directions and trigger presses.</returns>
    internal static GamepadButtons Translate(CanonicalControllerSample sample)
    {
        GamepadButtons held = 0;
        foreach (var (canonical, ui) in Map)
        {
            if ((sample.Buttons & canonical) != 0)
            {
                held |= ui;
            }
        }

        held |= UiPadAxes.Stick(sample.LeftStickX, sample.LeftStickY);
        held |= UiPadAxes.Triggers(sample.LeftTrigger, sample.RightTrigger);
        return held;
    }
}
