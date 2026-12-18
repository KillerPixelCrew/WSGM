# The Steam Input lease

WSGM's side of the Steam Input lease: why the overlay needs it, how the gate DLL reaches Steam, who
owns the lease while surfaces open and close, and what to look at when it fails on a device. The
native library (proxy DLL, pipe protocol, hooks, controller recovery) is documented in
`external\steam-input-lease\README.md` and is not repeated here.

Related:

- `external\steam-input-lease\README.md`: the gate DLL, ABI, hook coverage and recovery internals.
- [steam-cef-system.md](steam-cef-system.md): the Steam cold-start hang and the transport gate that
  fixed it.

## Host code map

| Layer                     | Source                                                                                                                                                                            | Contract                                                                                                                                                                                                                |
| ------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Process owner             | [`Program.cs`](../src/WSGM/Program.cs)                                                                                                                                            | Creates one `SteamInputBlocker` for the UI process and releases it on exit/panic. Early recovery processes never acquire it.                                                                                            |
| Claims and reconciliation | [`SteamInputBlocker.cs`](../src/WSGM/Core/Steam/SteamInputBlocker.cs)                                                                                                             | Maintains owner names separately from the acquired lease. `Hold` and `Drop` queue serialized work; a missing shim or failed acquisition leaves the surface usable and is logged.                                        |
| Managed client adapter    | [`SteamInputPipeLease.cs`](../src/WSGM/Core/Steam/SteamInputPipeLease.cs)                                                                                                         | Holds one acquired lease over the pinned `SteamInterop` pipe client. `SteamInputPipeLease.Connector` explicitly sets `AllowInjection = false`.                                                                          |
| Proxy deployment          | [`SteamInputShim.cs`](../src/WSGM/Core/Steam/SteamInputShim.cs), [`SteamInputManagement.cs`](../src/WSGM/Core/Steam/SteamInputManagement.cs)                                      | Proves file ownership from bytes, stages/parks the proxy, and reconciles persisted management policy. `UpdatePending` remains connectable; the pipe handshake decides compatibility.                                    |
| Overlay claim             | [`OverlayController.Lease.cs`](../src/WSGM/Overlay/OverlayController.Lease.cs)                                                                                                    | Pairs one controller instance's claim with its surfaces; remembers the release task for application-focus handoff.                                                                                                      |
| Settings claim            | [`SettingsWindow.axaml.cs`](../src/WSGM/Settings/SettingsWindow.axaml.cs), [`SettingsSurface.cs`](../src/WSGM/Shell/Session/SettingsSurface.cs)                                   | Follows active/minimized/child-surface state and shares the process owner in a resident session.                                                                                                                        |
| Per-game wrapper          | [`WSGM.Launch/SteamInputLeaseHost.cs`](../src/WSGM.Launch/SteamInputLeaseHost.cs), [elevation](elevation.md), [packaged launcher](packaged-game-launcher.md#external-controllers) | Holds the wrapper's independent lease for the controlled game lifetime; a controller-only packaged session holds the same lease, and WSGM's external controller bridge carries non-Xbox pads into the target meanwhile. |
| Native protocol and hooks | [`external/steam-input-lease`](../external/steam-input-lease/README.md)                                                                                                           | Owns the pipe protocol, native lease count, controller hooks, forwarding and recovery. WSGM does not duplicate them.                                                                                                    |

A surface claim is a request, not proof that Steam is already blocked: pipe acquisition runs on the
worker. `IsApplied` reports an acquired process lease, not which surface owns it. Always drop the
same name even when acquisition failed. On the last drop the blocker detaches its current handle
before scheduling native release, so a new surface can acquire another counted lease while recovery
for the old one completes. The release result distinguishes scheduled recovery, completed host
recovery, recovery not required and unavailable recovery.

`SteamInputLeaseEnabled` is checked when an overlay surface opens. Turning it off while a claimed
sheet is already open does not pull the controller away mid-edit; the current claim ends normally,
and the next opening observes the preference. UI capture of the managed virtual target is a separate
mechanism, documented in
[managed-controller capture](overlay-and-input.md#managed-controller-capture-and-source-switching).

## Why the lease exists

### Steam Input's desktop profile swallows the controller

When Steam Input's desktop profile activates it takes the controller from every API, system-wide:
XInput, DirectInput and raw HID. WSGM's overlay takes focus like Game Bar does, which mutes the game
while the sheet is open, and that is only acceptable because of the lease: the gate blocks
controller access inside `steam.exe`, so SDL in WSGM reads the pad directly while Steam's active
layout is left untouched.

The lease is scoped to a focused top-level window: the surface records its claim when it needs
controller input, acquisition runs on a worker, and release follows the last owner letting go.
Status panels and the internal text keyboard share the overlay window's claim. It is an open
named-pipe connection, so Windows drops it after a WSGM crash. A normal release asks Steam to
rediscover its controllers.

Per-game wrappers must also remove Steam's inherited `SDL_GAMECONTROLLER_IGNORE_DEVICES` from the
controlled child's environment. On 2026-09-08, Eden launched through the wrapper inherited an
exclusion containing VIIPER's `28de:1205` identity. With the lease active, Controlify's bundled SDL
3.2.18 enumerated zero gamepads with that exclusion and one Steam Deck without it. The game loaded
the real System32 XInput library; the gate remained inside Steam. WSGM's shared launch payload
strips the exclusion, including for de-elevation without a lease and the lease-failure fallback, and
preserves the other SDL hints and Steam's app and overlay variables; see [elevation](elevation.md)
for launch and fail-open behavior. After redeploying only the lease client DLL and the WSGM.Launch
payload, the maintainer confirmed on 2026-09-08 that Eden launched through the existing wrapper
detected the controller again.

## How it is delivered

For the ordinary WSGM.exe UI lease, the gate is a proxy DLL that Steam loads itself; the host never
injects. The managed client's `AllowInjection` defaults to false and `SteamInputPipeLease.Connector`
sets it explicitly, so this is a property of the code. `Core\Steam\SteamInputShim.cs` copies
`steam_input_gate.dll` into Steam's install directory as `XInput1_4.dll` (ValvePlug proves that
vector loads), or as `dinput8.dll` when that name is taken. Steam maps it on its next cold start.

Three facts about the live client make that safe. Nothing in `steam.exe` hardens the search order
(no `SetDefaultDllDirectories` or `AddDllDirectory`; the lone `SetDllDirectoryA` in `SteamUI.dll`
cannot displace the application directory). Neither name is a KnownDLL. Nothing in Steam's directory
statically imports XInput or DirectInput, so a missing export degrades a `GetProcAddress` to NULL
instead of failing a load.

Three rules in the deployer are load-bearing:

- Never overwrite a file whose ownership signature (the `WsgmSteamInputGateProxy` export) does not
  prove it is ours. ValvePlug and Special K claim the same file names.
- Never `File.Move(..., overwrite: true)` on the park or restore path. `REPLACE_EXISTING` fails
  against a mapped image, which is why disabling parks the file as `.dlld` instead of deleting it.
- Inside the gate, resolve the real system module by its full System32 path. The loader keys modules
  by base name, so a bare-name load would hand the gate its own image to detour.

`steam_input_gate.dll` and `steam_input_lease_ffi.dll` ship beside `WSGM.exe`.

### Hooks are installed on the first lease, never at load

MinHook's `MH_ApplyQueued` suspends every thread in the process to patch. As a proxy the DLL is
mapped during Steam's own startup, and suspending threads under the loader lock hung Steam on the
first cold boot after an install: unkillable by `steam://exit` or a process-tree kill, with the warm
second start working (Claw, 2026-08-19). Hook installation and the recovery warm-up therefore wait
for the first `AcquireLease`. Keep them out of `DllMain` and the server thread.

The observable check: with no lease taken, Steam has loaded our image plus the real vector module.
`xinput1_3`, `xinput1_2`, `xinput1_1` or `xinput9_1_0` appearing means the first lease has installed
hooks.

## Bootstrap blocking and the startup hang

Every proxy export starts blocked. Until the gate's worker has cached the complete forwarding table,
an XInput or DirectInput call returns its disconnected fallback without allocating, resolving an
export or entering the loader. This is separate from the lease count: a bootstrap block has no
surface owner, installs no HID hooks and is not a client lease.

The history is short. The 1.5.0 proxy hung Steam on every Claw cold boot. Recording the module
handle first in `DllMain` closed a livelock in which every XInput call reloaded the real DLL and
cached nothing while SDL probed four user indices; that build passed ten consecutive boots (Claw,
2026-08-20). The hang recurred, bootstrap blocking was added, and it recurred again. The next failed
boot's trace showed the gate finishing forwarding and rediscovery in 2 ms, reaching
`control pipe listening` and serving zero bootstrap fallbacks, identical to a good boot. That
cleared the proxy as the cause: the hang belonged to CEF touching Steam's front-end before any Big
Picture window existed, and its home is
[the transport gate](steam-cef-system.md#3-the-transport-gate). Do not label proxy initialization
timing as the root cause again without a failing trace that differs.

### Export ordinals come from one `.def` file

The same inspection found that rustc's automatic cdylib ordinals had placed `DirectInput8Create` at
XInput ordinal 104 and `DllRegisterServer` at 109, so a dynamic lookup of either undocumented XInput
ordinal would call an incompatible signature. `build.rs` now writes one authoritative `.def`: named
XInput exports match the System32 ordinals, 100/101/102/103 and 108 stay NONAME, 104 and 109 stay
empty, and the `dinput8.dll` fallback lives at 200-205. `eng\build-steam-input-lease.ps1 -Validate`
inspects the finished PE and fails the build if that contract drifts.

## Diagnostics

Every mapped gate writes a per-process startup trace. `DllMain` and the proxy exports only update
atomics; the worker writes the file after the loader lock is released, so tracing cannot add file
I/O or locks to the path being diagnosed. Per-pid names keep a failed direct-boot trace intact when
Steam is later started by hand for comparison.

| Where                                                                     | What                                                                               |
| ------------------------------------------------------------------------- | ---------------------------------------------------------------------------------- |
| `%LOCALAPPDATA%\WSGM\steam-input-gate-<steam-pid>.log`                    | the trace; the cold-start launcher writes the expected path into `wsgm.log`        |
| file missing                                                              | the worker never reached its first phase, or the profile directory was unavailable |
| last line `forwarding initialization started`                             | the stall is inside loading the real module                                        |
| `control pipe listening`                                                  | gate initialization finished                                                       |
| `Steam Input lease acquired via ...` / `Steam Input lease released (...)` | the WSGM-side events in `wsgm.log`; keep them for device reports                   |

The gate finds that directory through the `.wsgm-shim` stamp `SteamInputShim` writes beside the
proxy. Without the stamp it traces beside its own DLL, as the library's standalone download does.
`WSGM.exe` has no injection mode. The separate `WSGM.Launch.exe` wrapper supports
`--input-lease-inject` explicitly and may load the gate into Steam when no resident proxy is used;
its trace then follows the payload DLL location unless a shim stamp applies. See
[elevation](elevation.md) for that per-game route and the submodule for native diagnostics.

The gate's control pipe carries the DACL
`D:(A;;FA;;;SY)(A;;FA;;;BA)(A;;FA;;;<token owner>)(A;;FA;;;<token user>)`, leaving out the user
entry when it is also the owner: full access for System, administrators and Steam's account, so a
read-only open cannot consume a pipe instance and its worker. Both SIDs come from
`GetTokenInformation` because `CREATOR OWNER` is not expanded in a directly applied DACL. The user
entry keeps unelevated clients working when Steam runs elevated, because an elevated token is owned
by Administrators. If token lookup or SDDL conversion fails, the pipe uses the Windows default
descriptor so blocking stays available, and the trace says which descriptor was used. Clients
connect with identification-level impersonation and refuse a pipe whose server is not the Steam
process.

## Steam surfaces from OEM buttons

The OEM Quick Access and Overlay actions never hand the physical controller to Steam.
`SessionCommands.ToggleSteamSurfaceAsync` presses Steam's own button on the virtual pad while
controller management is Active (`ControllerManager.PressSteamButtonAsync`): Guide for the Steam
menu, and for Quick Access the Quick Access button on the Steam Deck target or Guide + A on the
others. The press is held for 200 ms and then released, also when the action is cancelled, and Steam
opens the surface itself. Without an active target, or when the pad refuses the press, the action
falls back to Big Picture's shortcut, which only works while Big Picture is visible. The Steam Input
lease, HidHide and the physical pad are left exactly as they are.

A control whose descriptor carries Guide or Quick Access as its `ControllerButton` already puts that
button on the virtual pad, so Steam reads the press itself. With controller management on, a Steam
menu or Quick Access action on such a control sends nothing more
(`DeviceOemActionRouter.PadCarriesSteamButton`). The extra press exists only for a wrapper lease,
which hides the pad from Steam: the control's own button is then withheld and Big Picture's shortcut
is sent instead. A control that carries no Steam button, such as a rear button assigned to the Steam
menu, still gets the pad pulse because nothing else reaches Steam.

## Owner claims and the Settings handoff

The overlay header's Keyboard action and the OEM keyboard assignment route by session mode. The
sheet closes before invocation, restoring application focus and releasing its own claim. Game Mode
then replays the toolkit's native Keyboard action through CEF
(`SteamNativeSurfaceCommands.ReplayAsync`) on the window `SelectReplayTarget` picks from Steam's
observed side menus: the one registered game overlay, otherwise the visible main window. More than
one game overlay is refused as ambiguous, and so is a request while CEF or Steam is unavailable.
Desktop uses the existing Windows touch-keyboard operation.

Internal text fields and radio credentials instead open the overlay's in-window keyboard. It edits
the local text field without injecting global input, releasing the overlay claim or opening another
native window. See [in-window surfaces](overlay-and-input.md#in-window-surfaces).

Several top-level windows can need the one process-wide lease at once, so each surface names itself
with `SteamInputBlocker.NewOwner` and claims or ends its claim with `Hold` and `Drop`. Those only
update the owner set and queue a serialized pass that acquires or detaches the lease based on the
set as it is when the pass runs, so neither waits for native work and both are safe on the UI
thread. The lease is released when the last owner lets go. Every deactivate and close path must call
`Drop`, even when Steam was unavailable and `IsApplied` stayed false. A detached lease runs its
native release on a separate serialized task. That release can take several seconds when the payload
lacks internal recovery and the host rescans Steam, and a reopening surface must not wait for it; a
lease acquired meanwhile keeps Steam blocked because the gate counts leases. The process entry point
creates the one `SteamInputBlocker` and hands it to every surface, so the normal exit and the panic
handler release the same lease. Both release synchronously and wait up to 15 seconds for a surface
release that is still running. Recovery one-shots such as `--restore-shell` release nothing: they
never held a lease, and a crashed shell's pipe-backed lease ends with its process.

Settings follows this focused-surface rule in Desktop mode too, including the `--settings` shortcut,
so Steam's desktop profile cannot swallow controller navigation or chord capture. Settings claims
while it is open, not minimized, and active or driving one of its child surfaces (the splash preview
or the on-screen keyboard dialog); minimizing, losing focus, or closing ends its claim, and the
saved lease opt-out still applies. Settings observes the `IsActive` property, not the `Activated`
event: Avalonia raises that event before setting `IsActive`, and reading the old value inside the
event skipped acquisition on the first activation. The regression test opens Settings once, without
a second `Activate()` call, and verifies that Settings holds its owner while focused and drops the
same owner on close or minimize. Because `Hold` and `Drop` take only the owner-set lock, an
unavailable Steam pipe cannot block the UI for its connection timeout.

When a resident WSGM session exists, a Settings launch asks that process to open or focus its
Settings window and exits before creating a second UI runtime. The resident owns the same
`SteamInputBlocker` used by the overlay, at the same integrity level as the Steam it launched.
Previously a desktop shortcut created a separate medium-integrity process whose lease request was
denied by elevated Steam, while the resident overlay continued to work. The activation channel is a
message-only window accepting one payload-free request through an explicit UIPI allowance; the
caller transfers foreground permission to that window's process. The channel is retired before
Settings closes during shutdown. Without a resident receiver, Settings still opens standalone.

In the overlay-to-Settings handoff, Settings claims as it activates, and the sheet's own claim
bridges its 150 ms deferred close, so the owner set never empties and nothing has to acknowledge the
handoff. The deferred close then ends the sheet's claim. Abandoning either name leaves the
controller blocked after the visible surface is gone (device-observed, 2026-08-15); an owner set
that empties during the overlap drops and re-revokes the controller (device-observed, 2026-08-12).

### A lease taken before Steam opened the virtual pad

Release recovery asks Steam to rediscover controllers, which brings back a handle the lease revoked.
It does not bring back a pad whose first open the lease blocked: opening the overlay seconds after a
cold Steam start left Steam without the virtual Steam Deck pad for the whole session, so no
application but WSGM received input (Atlas 8 device log, 2026-11-02: every lease revoked 0 handles
and no output ever reached the target). When a released lease revoked nothing and the current target
is a Steam Deck pad that has received no output since it was created, `SteamInputBlocker` raises
`ReleasedWithoutSteamHandles` and the session re-plugs the pad once through
`ControllerForwarding.ReplugUnopenedTargetAsync`, so Steam sees it arrive. Steam sends output as
soon as it opens such a pad, so a pad it already uses is never touched. Xbox and DualShock targets
are left alone, because missing output proves nothing there.

## Guide button chord edits

Steam's guide-chord editor (the pseudo-app 443510) does not keep edits for a Steam Deck controller
on Windows. Every editor session starts by loading Valve's last-resort template,
`controller_base\chord_neptune.vdf`, from disk, so the autosave Steam writes under
`steamapps\common\Steam Controller Configs\<account>\config\443510\` is replaced by the template
again three to four seconds later. That autosave is `controller_neptune.vdf` or, once Steam knows
the pad, a file named after its vendor, product and serial (`28de-1205-<serial>.vdf`), so the mirror
picks the newest file there whose content is a Neptune chord layout rather than going by name. WSGM
presents the Claw as a Steam Deck composite, so the editor reverts each change while WSGM is running
(dev box, 2026-09-26; also reported for real Decks running Windows).

The template is part of Steam's client package, and Steam's bootstrapper checks every package file's
size on each start ("Verifying file sizes only" in `logs\bootstrap_log.txt`; only executables are
hashed). A size mismatch makes it reinstall the whole package, about ten seconds on every start (dev
box, 2026-09-26,
`BVerifyInstalledFiles: controller_base\chord_neptune.vdf is 6674 bytes, expected 6222`). The mirror
therefore writes the layout with its indentation stripped and padded with line breaks to exactly
Valve's byte count; the KeyValues parser does not care. Valve's file is about a third whitespace, so
a layout fits until it holds roughly half again as many bindings as the default. One that does not
fit even without any whitespace is not mirrored, and the log says so once. The mirror also watches
the template itself, so a file the bootstrapper or a client update puts back is mirrored again.

`SteamGuideChordMirror` keeps the template equal to the autosave. While the Steam Deck target is
active and "Keep guide button chord edits" (Device Integration settings, on by default) is on, it
watches the config tree and mirrors each chord autosave for the Neptune controller into the template
file with an atomic replace, 150 ms after the write settles. Incomplete autosaves leave the last
complete template in place. If the template is missing or incomplete, a valid Valve backup can
restore it. Valve's own file is kept beside it as `chord_neptune.vdf.wsgm-original`, and a template
that Steam replaced in an update becomes the new backup. Turning the setting off, ending the Steam
Deck target, disposing the session, uninstall and `WSGM.exe --restore-steam-chord-template` all put
Valve's file back.

The editor's "Reset to defaults" selects the template through
`SteamClient.Input.SetSelectedConfigForApp`, which would load the mirror. The `chord-reset.ts`
fragment recognizes the default `chord_neptune.vdf` selection for app 443510 and asks WSGM to
restore Valve's template before Steam's reload. The reset marker survives controller stops and
starts and keeps the autosave that preceded the reset from being mirrored again. A newer autosave
can be mirrored.

## Measured cost

Verified end to end with `steam-input-lease.exe` and a real Steam Controller (dev box, 2026-08-12):
acquire took the pad from Steam (`tracked HID handles` 1 → 0, `handles revoked by last transition` =
1), Steam rediscovered it within 700 ms of release, and `--rescan` moved Steam's scan counter 14
→ 16.

| Operation                                                | Cost                               |
| -------------------------------------------------------- | ---------------------------------- |
| cold inject + acquire + release (injection era, one-off) | 492 ms, dominated by the injection |
| warm acquire + release, with or without a pad            | 41-42 ms                           |
| one pipe reply (`--status`), ten consecutive calls       | 12-16 ms                           |

Recovery layout discovery runs once during gate warm-up and is cached; pipe replies do not repeat
the cross-process scan. The first acquire must still report the internal-recovery capability, and
the pinned gate stays mapped until Steam restarts.
