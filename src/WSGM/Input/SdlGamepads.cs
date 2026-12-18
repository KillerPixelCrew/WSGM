using System;
using System.Collections.Generic;
using SDL;
using WSGM.Core;
using static SDL.SDL3;
using CanonicalButtons = LibHandheld.Contracts.CanonicalButtons;
using CanonicalControllerSample = LibHandheld.Contracts.CanonicalControllerSample;

namespace WSGM.Input;

/// <summary>
///     Process-wide owner of all SDL3 gamepad interop. A single event pump is
///     mandatory: two GamepadService instances can exist at once (overlay + settings),
///     and if each called SDL_PollEvent they would steal hotplug events from the other.
///     All members must be called from the UI thread. SDL is initialized once and never
///     quit: owners have independent lifecycles and SDL's reads are shared/non-exclusive,
///     so a running game is unaffected.
/// </summary>
internal static unsafe class SdlGamepads
{
    private static bool _initialized;
    private static bool _failed;
    private static readonly Dictionary<SDL_JoystickID, (nint Handle, uint DeviceKey, bool XInputNative)> Pads = new();
    private static readonly List<PadSnapshot> Snapshot = [];

    private static readonly (SDL_GamepadButton Sdl, GamepadButtons Flag)[] ButtonMap =
    [
        // Positional, identical semantics to XInput's wButtons.
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_SOUTH, GamepadButtons.A),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_EAST, GamepadButtons.B),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_WEST, GamepadButtons.X),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_NORTH, GamepadButtons.Y),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_DPAD_UP, GamepadButtons.DPadUp),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_DPAD_DOWN, GamepadButtons.DPadDown),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_DPAD_LEFT, GamepadButtons.DPadLeft),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_DPAD_RIGHT, GamepadButtons.DPadRight),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_START, GamepadButtons.Start),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_BACK, GamepadButtons.Back),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_LEFT_STICK, GamepadButtons.LeftThumb),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_RIGHT_STICK, GamepadButtons.RightThumb),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_LEFT_SHOULDER, GamepadButtons.LeftShoulder),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_RIGHT_SHOULDER, GamepadButtons.RightShoulder),
        // Xbox Guide, the Steam/PS button on Valve/Sony pads.
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_GUIDE, GamepadButtons.Steam),
        // Deck QAM (misc1); capture/mic button on other pads — still bindable.
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_MISC1, GamepadButtons.QuickAccess),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_LEFT_PADDLE1, GamepadButtons.L4),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_LEFT_PADDLE2, GamepadButtons.L5),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_RIGHT_PADDLE1, GamepadButtons.R4),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_RIGHT_PADDLE2, GamepadButtons.R5),
        // Deck trackpad clicks (best-effort: depends on the bundled SDL version's
        // Deck mapping; on DS4/DualSense the single pad click lands on TOUCHPAD).
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_TOUCHPAD, GamepadButtons.LeftPadPress),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_MISC2, GamepadButtons.RightPadPress)
    ];

    /// <summary>SDL's buttons in the canonical vocabulary the virtual target is driven with.</summary>
    /// <remarks>Positional, so a Steam Controller's grips reach the rear paddles the target can carry.</remarks>
    private static readonly (SDL_GamepadButton Sdl, CanonicalButtons Canonical)[] CanonicalButtonMap =
    [
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_SOUTH, CanonicalButtons.A),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_EAST, CanonicalButtons.B),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_WEST, CanonicalButtons.X),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_NORTH, CanonicalButtons.Y),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_DPAD_UP, CanonicalButtons.DPadUp),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_DPAD_DOWN, CanonicalButtons.DPadDown),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_DPAD_LEFT, CanonicalButtons.DPadLeft),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_DPAD_RIGHT, CanonicalButtons.DPadRight),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_START, CanonicalButtons.Menu),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_BACK, CanonicalButtons.View),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_GUIDE, CanonicalButtons.Guide),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_LEFT_STICK, CanonicalButtons.LeftStick),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_RIGHT_STICK, CanonicalButtons.RightStick),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_LEFT_SHOULDER, CanonicalButtons.LeftShoulder),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_RIGHT_SHOULDER, CanonicalButtons.RightShoulder),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_LEFT_PADDLE1, CanonicalButtons.RearPaddle1),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_RIGHT_PADDLE1, CanonicalButtons.RearPaddle2),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_LEFT_PADDLE2, CanonicalButtons.RearPaddle3),
        (SDL_GamepadButton.SDL_GAMEPAD_BUTTON_RIGHT_PADDLE2, CanonicalButtons.RearPaddle4)
    ];

    /// <summary>Initializes SDL's gamepad subsystem on the UI thread once for the process.</summary>
    /// <remarks>Missing/native initialization failures are logged and latched; later calls do not retry.</remarks>
    public static void EnsureInitialized()
    {
        if (_initialized || _failed)
        {
            return;
        }

        try
        {
            // Must be set before init. WSGM has no SDL window, and the chord
            // watcher must see the pad while a game holds the foreground — without
            // this hint SDL drops input whenever no SDL window is focused, which
            // for WSGM is always.
            SDL_SetHint(SDL_HINT_JOYSTICK_ALLOW_BACKGROUND_EVENTS, "1");
            // SDL's HIDAPI Steam Controller driver, which reports a real Steam Controller's grip buttons.
            SDL_SetHint(SDL_HINT_JOYSTICK_HIDAPI_STEAM, "1");
            // Never WSGM's own virtual Steam Deck pad. While that target exists the UI reads the
            // managed controller directly, so SDL opening it only made WSGM a consumer of itself:
            // SDL's Deck driver feeds a lizard-mode watchdog with a feature report every 200 reports,
            // and it was one more reader of the 6 ms endpoint.
            SDL_SetHint(SDL_HINT_GAMECONTROLLER_IGNORE_DEVICES, "0x28de/0x1205");
            // The UI-thread message loop and Update own hotplug; a background XInput poller wastes CPU
            // while HidHide hides the device and has spun after resume (see docs/perf).
            SDL_SetHint(SDL_HINT_JOYSTICK_THREAD, "0");

            if (!SDL_InitSubSystem(SDL_InitFlags.SDL_INIT_GAMEPAD))
            {
                // Degrade to keyboard/touch instead of taking the shell down.
                Log.Error($"SDL_InitSubSystem(GAMEPAD) failed: {SDL_GetError()}");
                _failed = true;
                return;
            }
        }
        catch (Exception ex)
        {
            // Missing/corrupt SDL3.dll throws at the first P/Invoke; the shell must
            // survive on keyboard/touch.
            Log.Error("SDL3 unavailable, controller input disabled", ex);
            _failed = true;
            return;
        }

        _initialized = true;
        var v = SDL_GetVersion();
        Log.Info($"SDL {v / 1000000}.{v / 1000 % 1000}.{v % 1000} gamepad subsystem initialized.");

        OpenConnectedPads();
    }

    private static void OpenConnectedPads()
    {
        int count;
        var ids = SDL_GetGamepads(&count);
        if (ids == null)
        {
            return;
        }

        for (var i = 0; i < count; i++)
        {
            OpenPad(ids[i]);
        }

        SDL_free(ids);
    }

    /// <summary>
    ///     Pumps SDL events (hotplug) and returns each pad's state, with the
    ///     left stick folded into the D-pad flags and triggers as buttons. The returned
    ///     list is reused across calls — consume it before the next Update().
    /// </summary>
    /// <returns>The shared reusable snapshot list; consume immediately and do not mutate or retain it across calls.</returns>
    public static List<PadSnapshot> Update()
    {
        Snapshot.Clear();
        if (!_initialized)
        {
            return Snapshot;
        }

        SDL_Event e;
        while (SDL_PollEvent(&e))
        {
            // ReSharper disable once SwitchStatementMissingSomeEnumCasesNoDefault
            switch (e.Type)
            {
                case SDL_EventType.SDL_EVENT_GAMEPAD_ADDED:
                    OpenPad(e.gdevice.which);
                    break;
                case SDL_EventType.SDL_EVENT_GAMEPAD_REMOVED:
                    ClosePad(e.gdevice.which);
                    break;
            }
        }

        foreach (var (id, (handle, deviceKey, _)) in Pads)
        {
            var pad = (SDL_Gamepad*)handle;
            GamepadButtons current = 0;
            foreach (var (sdl, flag) in ButtonMap)
            {
                if (SDL_GetGamepadButton(pad, sdl))
                {
                    current |= flag;
                }
            }

            // Fold the left stick into the D-pad directions. SDL's Y axis is
            // positive-down, the opposite of the fold's positive-up.
            var lx = SDL_GetGamepadAxis(pad, SDL_GamepadAxis.SDL_GAMEPAD_AXIS_LEFTX);
            var ly = SDL_GetGamepadAxis(pad, SDL_GamepadAxis.SDL_GAMEPAD_AXIS_LEFTY);
            current |= UiPadAxes.Stick(lx / (float)short.MaxValue, -ly / (float)short.MaxValue);
            // Trigger axes run 0..32767.
            current |= UiPadAxes.Triggers(
                SDL_GetGamepadAxis(pad, SDL_GamepadAxis.SDL_GAMEPAD_AXIS_LEFT_TRIGGER) / (float)short.MaxValue,
                SDL_GetGamepadAxis(pad, SDL_GamepadAxis.SDL_GAMEPAD_AXIS_RIGHT_TRIGGER) / (float)short.MaxValue);

            Snapshot.Add(new PadSnapshot((uint)id, current, deviceKey));
        }

        return Snapshot;
    }

    /// <summary>
    ///     Pumps SDL and reads every external pad the bridge carries, combined into one canonical sample.
    /// </summary>
    /// <param name="own">The managed pad, which names WSGM's own controllers.</param>
    /// <param name="timestamp">The timestamp to give the sample.</param>
    /// <param name="sample">The combined pads; neutral when none is carried.</param>
    /// <returns>How many pads were carried.</returns>
    /// <remarks>UI thread only, like every SDL call here. Allocation-free.</remarks>
    internal static int ReadExternal(ManagedUiPad own, DateTimeOffset timestamp, out CanonicalControllerSample sample)
    {
        sample = CanonicalControllerSample.Neutral(timestamp);
        Update();
        var carried = 0;
        foreach (var (_, (handle, deviceKey, xinputNative)) in Pads)
        {
            if (!ExternalControllerSample.Bridges(xinputNative, own.IsOwnDevice(deviceKey)))
            {
                continue;
            }

            var pad = (SDL_Gamepad*)handle;
            CanonicalButtons buttons = 0;
            foreach (var (sdl, canonical) in CanonicalButtonMap)
            {
                if (SDL_GetGamepadButton(pad, sdl))
                {
                    buttons |= canonical;
                }
            }

            var read = new CanonicalControllerSample
            {
                Timestamp = timestamp,
                Buttons = buttons,
                LeftStickX = ExternalControllerSample.Stick(
                    SDL_GetGamepadAxis(pad, SDL_GamepadAxis.SDL_GAMEPAD_AXIS_LEFTX), false),
                LeftStickY = ExternalControllerSample.Stick(
                    SDL_GetGamepadAxis(pad, SDL_GamepadAxis.SDL_GAMEPAD_AXIS_LEFTY), true),
                RightStickX = ExternalControllerSample.Stick(
                    SDL_GetGamepadAxis(pad, SDL_GamepadAxis.SDL_GAMEPAD_AXIS_RIGHTX), false),
                RightStickY = ExternalControllerSample.Stick(
                    SDL_GetGamepadAxis(pad, SDL_GamepadAxis.SDL_GAMEPAD_AXIS_RIGHTY), true),
                LeftTrigger = ExternalControllerSample.Trigger(
                    SDL_GetGamepadAxis(pad, SDL_GamepadAxis.SDL_GAMEPAD_AXIS_LEFT_TRIGGER)),
                RightTrigger = ExternalControllerSample.Trigger(
                    SDL_GetGamepadAxis(pad, SDL_GamepadAxis.SDL_GAMEPAD_AXIS_RIGHT_TRIGGER))
            };
            sample = ExternalControllerSample.Merge(sample, read);
            carried++;
        }

        return carried;
    }

    private static void OpenPad(SDL_JoystickID id)
    {
        if (Pads.ContainsKey(id))
        {
            return;
        }

        var pad = SDL_OpenGamepad(id);
        if (pad == null)
        {
            Log.Warn($"SDL_OpenGamepad({id}) failed: {SDL_GetError()}");
            return;
        }

        // The USB IDs tell WSGM's own virtual target and hidden physical pad apart from other
        // controllers while the managed pad is the UI's source. SDL reports 0 when it cannot tell.
        var vendor = SDL_GetGamepadVendor(pad);
        var product = SDL_GetGamepadProduct(pad);
        var type = SDL_GetGamepadType(pad);
        Pads[id] = ((nint)pad, PadSnapshot.DeviceKeyOf(vendor, product),
            type is SDL_GamepadType.SDL_GAMEPAD_TYPE_XBOX360 or SDL_GamepadType.SDL_GAMEPAD_TYPE_XBOXONE);
        var paddles = SDL_GamepadHasButton(pad, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_LEFT_PADDLE1);
        Log.Info($"Gamepad added: '{SDL_GetGamepadName(pad)}' type={type} "
                 + $"vid={vendor:X4} pid={product:X4} paddles={paddles}");
    }

    private static void ClosePad(SDL_JoystickID id)
    {
        if (!Pads.Remove(id, out var pad))
        {
            return;
        }

        Log.Info($"Gamepad removed: '{SDL_GetGamepadName((SDL_Gamepad*)pad.Handle)}'");
        SDL_CloseGamepad((SDL_Gamepad*)pad.Handle);
    }

    /// <summary>
    ///     One pad's folded button state, keyed by SDL joystick instance id.
    ///     Per-pad states let chord detection require a chord to complete on ONE
    ///     physical pad instead of being assembled from buttons across controllers.
    /// </summary>
    public readonly record struct PadSnapshot
    {
        /// <summary>Creates a per-controller button snapshot.</summary>
        /// <param name="id">SDL's stable controller identifier for the current connection.</param>
        /// <param name="buttons">The normalized buttons currently held on that controller.</param>
        public PadSnapshot(uint id, GamepadButtons buttons)
            : this(id, buttons, deviceKey: 0)
        {
        }

        /// <summary>Creates a per-controller button snapshot carrying the controller's USB identity.</summary>
        /// <param name="id">SDL's stable controller identifier for the current connection.</param>
        /// <param name="buttons">The normalized buttons currently held on that controller.</param>
        /// <param name="deviceKey">The USB vendor and product ID from <see cref="DeviceKeyOf" />, or 0 when unknown.</param>
        public PadSnapshot(uint id, GamepadButtons buttons, uint deviceKey)
        {
            Id = id;
            Buttons = buttons;
            DeviceKey = deviceKey;
        }

        /// <summary>Gets SDL's stable identifier for the connected controller.</summary>
        public uint Id { get; }

        /// <summary>Gets the normalized buttons currently held on the controller.</summary>
        public GamepadButtons Buttons { get; }

        /// <summary>Gets the USB vendor ID in the high and product ID in the low 16 bits, or 0 when unknown.</summary>
        public uint DeviceKey { get; }

        /// <summary>Combines a USB vendor and product ID into one key.</summary>
        /// <param name="vendor">The USB vendor ID.</param>
        /// <param name="product">The USB product ID.</param>
        /// <returns>The key, or 0 when either ID is unknown.</returns>
        public static uint DeviceKeyOf(ushort vendor, ushort product)
        {
            return vendor == 0 || product == 0 ? 0 : ((uint)vendor << 16) | product;
        }
    }
}
