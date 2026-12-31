# Steam CEF system

How WSGM drives Steam's Chromium front-end: how Steam is found and launched, when the one CDP
transport may be open, what the session host injects and patches, how the native Quick Access Menu
is rebuilt on Windows, how the library features and WSGM's own pages in Steam are wired, and how it
is configured, logged and tested. It is a mechanism reference. The device findings and the reasoning
behind each rule are in [driving Steam through its CEF front-end](steam-cef.md), and the toolkit's
own contract is in the [toolkit reference](../external/steam-ui-toolkit/docs/reference.md). The
[toolkit source map](../external/steam-ui-toolkit/docs/code-map.md) follows every C# subsystem and
frontend fragment. This page describes the implementation inspected on 2026-10-07; it does not claim
a new live Steam or hardware pass.

Related:

- [steam-cef.md](steam-cef.md): findings and disproven approaches.
- `external\steam-ui-toolkit\docs\reference.md`: transport, patch lifecycle, bridge, surfaces.
- [boot-and-shell.md](boot-and-shell.md): the desktop/game transition sequence that calls the
  transport gate.
- [power-and-display.md](power-and-display.md): Windows power-profile selection through the native
  Performance dropdown.
- [device-runtime.md](device-runtime.md#glyphs-and-ui): glyph data on the native device side.
- [decisions.md](decisions.md): the standing product decisions.

## 1. Components and ownership

QAM's "Reset to Default" control always renders last, after all fixed and dynamically published
sections, including GPU/plugin sections. The toolkit enforces this in the final panel composition.
Steam's left menu contains WSGM immediately before the final Power entry, with no separate Graphics
entry. Descriptor anchors are matched after normalizing React's nested child-key prefixes.

Steam UI sound-pack policy is owned by the session's `SoundPackService`, alongside themes and boot
movies. It publishes validated assets through the toolkit's reversible `SteamSoundOverrideSurface`
on the existing shared transport. Pack compatibility, licensing and restoration are documented in
[Steam UI sound packs](steam-sounds.md).

```text
 Core\Steam\Steam.cs                registry discovery, Big Picture launch, shortcuts, update stop
 Shell\Steam\SteamMonitor.cs        5 s alive/dead poll → SteamStarted / SteamExited
 Shell\Steam\SteamUiReadiness.cs    "may the transport be open?", its ready edge, RunWhenReady
 Shell\Session\SteamUiServices.cs   the transport gate loop, retract-before-Big-Picture, master switch
   └─ PersistentSteamUiTransport (toolkit)   one CDP connection per role, with one SteamClient over it
      └─ Shell\Steam\SteamUiSessionHost.cs         the one patch/bridge/module owner
           ├─ SteamUiBridgeHost + NativeQamBootstrap.js (Core\SteamUiAssets, composed from the toolkit)
           ├─ SteamUiPatchManager: bridge, toolkit surfaces/rows, WSGM pages, download sort, glyph style
           ├─ SteamUiModuleRuntime: publications down, commands up
           ├─ Shell\Steam\SteamUiModuleCatalog.cs: surface adapters, host modules and pages, plugin modules
           ├─ Shell\Steam\SteamUiPatchSwitches.cs: every patch switch, derived from the surface switches
           ├─ Shell\Steam\SteamNativeSettingsService*.cs: the one row producer for Quick Access
           │                                 and Steam Settings (power, display, audio, device)
           └─ NativeQam*Service (Shell\<Feature>\)  the gate backends and shared owners: frame limit
                                             and perf state, power profile, cores, audio, network,
                                             Bluetooth, brightness, lighting zones
 Core\Library\SteamLibraryTabs.cs                       legacy resident script: library tabs
 Shell\Library\LibraryBadges.cs, HomeCarousel.cs        card readings behind the library badge and Home carousel
 toolkit Client\                                one-shot client calls through the session transport:
                                                app details and launch writes, artwork, install
                                                folders, downloads, library data, current game page,
                                                running apps
 Core\Library\SteamLibraryFolders.cs, Core\Steam\SteamLaunchConfig.cs     WSGM's policy over generic calls
 Core\Artwork\                                  the artwork feature and its providers
 Core\Library\, Shell\Library\GameLibrary*             the Game Library: sources, planning, choices,
 Shell\Library\SteamLibraryImportSurface.cs             shortcut writing; its Steam page
 Core\Themes\, Shell\Themes\ThemeService.cs            the Steam themes: CSSLoader-compatible loader,
 Shell\Themes\SteamThemesSurface.cs                    DeckThemes client, installer; its Steam page
 tools\WsgmLibTest\                             live helpers and the QAM harness
```

Ownership follows decision D16. The toolkit owns how to find, own and remove a thing safely, and
every revived Valve surface: the gates, the Quick Access rows, the library badge and the Home
carousel, the authored source fingerprints and localization tokens they name, and the wire shape of
each state and command. WSGM owns the data behind them, its managers, RTSS, native handheld
integration and the card model, adapted onto the toolkit's `ISteam*Backend` interfaces, and the
policy about which patches are on when. Its own features, library tabs, download sorting and glyph
delivery, stay WSGM's. Reading and driving the client itself is the toolkit's `Client` layer: app
details and launch writes, artwork, install folders, the download overview, library data, the
current game page and the running-app observer. WSGM keeps the policy on top, which slot, which
wrapper, which card's library. Device state reaches the QAM through WSGM's backend services. Common
plugins can additionally contribute host-rendered sections/actions or opt into unrestricted frontend
modules; the session composes those modules beside its own through `CommonPluginSteamUiSource`. See
the plugin frontend boundary below.

## 2. Finding and driving Steam

The host also registers `SteamShortcutRunningStatePatch`. Steam's post-resume shortcut reload can
clear a shortcut's running bit while its process lifetime remains active, leaving Big Picture with
no game for overlay composition or input release. The toolkit reconciles Ready local shortcut
overviews with its retained positive lifetime records before Steam scopes running apps. Real exit
and patch removal restore the latest owned native state. WSGM's Overlay and Steam use the same
lifetime observer; no game-specific reinjection or process restart is involved.

`Core\Steam\Steam.cs` is static; WSGM is Steam-exclusive and there is no path setting. The
executable is resolved from `HKCU\Software\Valve\Steam\SteamExe`, then
`HKLM\SOFTWARE\WOW6432Node\Valve\Steam\InstallPath` plus `steam.exe`, re-validated on every read.
`InstallDirectory` is the one accessor for everything WSGM writes beside Steam: the CEF flag and the
Steam Input proxy.

| Fact                | Value                                                                                                     |
| ------------------- | --------------------------------------------------------------------------------------------------------- |
| Process names       | `steam`, `steamwebhelper`; only `steam.exe` services `steam://` URLs                                      |
| Big Picture window  | unowned `SDL_app` Steam window without caption or sizing frame; the desktop client uses `SDL_app` too     |
| URLs                | `steam://open/bigpicture`, `steam://close/bigpicture`, `steam://exit`                                     |
| Shortcuts           | Ctrl+1 opens the Steam menu, Ctrl+2 the Quick Access Menu, sent without a foreground gate                 |
| Update stop         | 10 s budget, 5 s graceful `steam://exit` window, then full forced termination                             |
| Monitor poll        | every 5 s at background priority; `SteamStarted` only after Steam was seen dead                           |
| Auto relaunch       | 10 s after an exit, when `SteamAutoRelaunch` is set                                                       |
| `RunWhenReadyAsync` | at once when the gate holds the transport open, else at its next ready edge, and again at each later edge |

A cold `LaunchBigPicture` passes the Big Picture URL on the command line so Steam boots straight
into it. Cold starts reconcile the Steam Input shim and write the CEF flag. Activation recovery also
prepares the flag before replacing an already running client, because it takes effect on a fresh
start. With `SteamLaunchUnelevated` and WSGM elevated, Steam starts through the de-elevated
scheduled task; `Steam launch integrity: …` records which path ran. A warm launch fires the protocol
URL. Readiness is `IsRunning && IsBigPictureVisible`.

## 3. The transport gate

Steam's CEF exposes an unauthenticated, loopback-only debug port. The toolkit verifies that port
8080 is owned by Steam and that the debugger URL is loopback before connecting; the accepted
security posture is in [steam-cef.md](steam-cef.md). WSGM adds a second guard of its own.

Evaluations return synchronous values directly. Actual promises and their results stay in a
per-evaluation CDP object group until completion, cancellation or timeout. The transport reads the
retained promise state instead of attaching inspector reactions, which Steam's CEF can stop
servicing while ordinary JavaScript still runs. Every exit releases the group; an unanswered result
after dispatch never permits re-executing the expression.

### A cold-starting Steam must not be touched before its window exists

**A running Steam process and a reachable `SharedJSContext` are not proof that a cold-start UI is
ready.** Steam opens its CEF port seconds before it has a Big Picture window, and a CEF touch in
that gap can keep the window from ever appearing. On a failed boot the Steam Input proxy had
initialized cleanly, CEF accepted the download-sort injection, and the card monitor was replacing a
library before any window existed; that boot never produced one, and manual Steam starts with the
same proxy did (Claw, 2026-08-22). That trace cleared the proxy; the CEF touch was the difference.

A `SharedJSContext` generation is not a readiness signal either. On a desktop-to-game transition
that cold-started Steam, the patch host applied on the first `GenerationChanged`: download sort and
the running-application probe were on CEF at +2.9 s, and the native-QAM bootstrap plus eighteen more
patches were Applied/Verified by +4 s. No `SDL_app` window ever appeared and Steam had to be ended
from Task Manager (Claw, 2026-09-01). The one cold boot in the same log that succeeded had connected
80 ms after `Big Picture window detected`: the same race, won.

The rule: **the transport is closed whenever game mode has no Big Picture window.** The flag is the
one choke point the patch host, the running-application probe and every one-shot evaluator share, so
nothing WSGM does can reach a cold-starting Steam's port before its window exists.

```text
TransportShouldBeOpen(cefMaster, inGameMode, holds, bigPictureReady)
  = cefMaster && holds ⊆ {BigPictureRequest} &&
    ((!inGameMode && holds == ∅) || bigPictureReady)
```

`SteamUiHold` names every reason the transport is held while the master switch is on:
`BigPictureRequest` (ends early once the window exists), `BigPictureClose`, `Activation`,
`Suspended` and `Resuming`. The request and close holds are symmetric: leaving Big Picture rebuilds
Steam's front-end exactly as entering it does, so the close hold closes the transport before
`steam://close/bigpicture` fires and keeps it closed until the desktop return settles.

`bigPictureReady` comes from `BigPictureAdmission`. A cold start is admitted only once its Big
Picture window exists. After that, only a window missing for 3 s, a new steamwebhelper browser
process or a hold withdraws the admission: a window recreated across a display change or a wake no
longer detaches every socket and forces a complete reapply.

The same admission decides the two surfaces that exist only in Big Picture's own document:
`steam-ui.pages`, which claims its router, and `steam-ui.home-carousel` on Home. They are wanted
only while Big Picture is admitted (`SteamUiPatchSwitches.BigPictureOnly`), so with Big Picture
closed on the desktop they read Disabled instead of failing every retry. Every other patch also
holds in the desktop client's document.

Desktop mode permits discovery on the master switch. In both modes WSGM constructs the toolkit
transport with `requireMainWindow: true`: discovery must find exactly one validated, shaped
MainWindow before it attaches to any target, including SharedJSContext. A login popup is not a
MainWindow. This holds desktop cold starts before the network and login services initialize, using
the existing discovery connection and no JavaScript evaluation to decide readiness.

`SteamUiServices` runs a one-second gate loop that re-decides on every signal (mode change,
`SteamStarted`, `SteamExited`, master switch, suspend and resume) and logs the transition under
`Log.Change("steam-ui-transport-gate", …)`. Each tick takes one Steam observation outside the master
gate (`SteamProcessObserver`: one process snapshot, one window search, and a command-line read for
each new steamwebhelper), then decides the gate under it. Nothing but shutdown ends the loop: in
2.3.1 one exception escaped it during a cold start and WSGM never attached again for that session
(issue #226). Its task is observed, and a failed tick is logged and retried at the next one.

While the transport is open the loop asks the patch manager for a health check every 15 s, and the
session asks on unlock and on a display change: one evaluation that verifies the bridge, and a full
reapplication when Steam lost it without a new generation.

Every resume closes the transport for 2 s (`Resuming`) and reopens it, which is a new connection and
a new generation, so every patch is verified or applied again on a settled Steam. An accepted
suspend closes it at once (`Suspended`), so no request is in flight across the sleep and times out
the moment the machine wakes. The stale suspend of a modern standby wake is dropped as it is for the
device cycle.

| Log line                                                                                                                          | Meaning                     |
| --------------------------------------------------------------------------------------------------------------------------------- | --------------------------- |
| `Steam UI transport open: Big Picture window is up.`                                                                              | healthy game mode           |
| `Steam UI transport open: desktop mode.`                                                                                          | healthy desktop mode        |
| `Steam UI transport closed: game mode without a Big Picture window — holding every automatic CEF touch until Steam's UI exists.`  | Steam cold-starting or gone |
| `Steam UI transport closed: Big Picture was requested — holding every automatic CEF touch until Steam's UI exists.`               | transition in flight        |
| `Steam UI transport closed: Big Picture was asked to close — holding every automatic CEF touch until the desktop return settles.` | desktop return in flight    |
| `Steam UI transport closed: Steam CEF integration is off.`                                                                        | master switch off           |
| `Steam UI transport closed: restarting Steam to activate CEF debugging.`                                                          | activation restart          |
| `Steam UI transport closed: the system is suspending.`                                                                            | accepted suspend            |
| `Steam UI transport closed: the system resumed; reconnecting once Steam has settled.`                                             | 2 s after every resume      |

A healthy cold boot shows `Big Picture window detected` before the first `open:` line and before any
`steam.ui.patch.<id>: Applied`. What the gate governs:

- The transport is created closed with the session and only the gate opens it, because an open
  transport with a subscriber starts discovery at once.
- Overlay-test mode has no transport and no Steam client.
- Card-volume notification and scanning start immediately so a present card and removals are not
  missed; the live library add/remove, tab and manifest sync, and download-state polling wait for
  the window.
- Desktop download polling and overlay-driven operations stay immediate because they do not act on a
  half-built game-mode session; their shared transport still waits for a MainWindow on cold starts.
- The remote-debugging flag uses the configured `Cef.Enabled` value, not the temporary transport
  hold. WSGM prepares it before startup applications, on warm adoption and before every cold launch,
  while attachment can still be prohibited.

Activation reads the command line of steamwebhelper's browser process, the one without `--type=`.
Steam starts it with `--remote-debugging-port` exactly when it honored the flag, and records the
same line in `logs\webhelper.txt`. No timer is involved, so a Steam that is still updating, syncing
or waiting for its login is never restarted: the old 30-second grace from `steam.exe`'s start fired
on a healthy client mid-update (2026-10-13) and on a slow cold start on a Claw. The rules
(`SteamCefActivationPolicy`):

- No browser process yet, or one started with the flag: wait. The port opens in its own time.
- A browser process started without the flag, outside a mode transition: `SessionModes` restarts
  Steam once, with the flag prepared first. The transport stays held (`Activation`) and the exit
  monitor paused during replacement. Steam gets 15 seconds to exit gracefully before forced exit,
  and the replacement is launched in the current mode.
- A replacement that also starts without the flag is reported once and never restarted.
- An unreadable command line never triggers a restart.

The restart claim clears when a browser process with the flag is seen or the master switch goes off.
This also activates CEF when the master switch is enabled while Steam already runs. None of this
replaces the normal window/target readiness checks or the attended debugging preflight.

### Retract before either Big Picture mode change

Steam rebuilds its front-end for a Big Picture request and bootstraps against whatever
`SteamClient.System.*` says exists, so namespaces WSGM supplied on the desktop would go unanswered
once the gate closes. `PrepareSteamUiForBigPictureAsync` therefore runs before the request, under a
5 s budget: it marks the request pending, disables the session host (which retracts the library
badge and the Home carousel with every other patch) and the library tabs, and closes the transport.
The budget is a cancellation token: when it fires the transport closes at once, before the
retraction has returned, and the rest of the retraction is cancelled. Only stopping the wait used to
leave a slow retraction sending patch traffic into the front-end Steam was rebuilding for the
request fired meanwhile. It logs
`Steam UI retraction for the Big Picture request ran out of time; the transport closed with the rest still in Steam.`
The master switch's retraction has a 15 s deadline of its own, so no retraction holds the master
gate, and with it the gate loop, behind a hung renderer.

When the transition settles, the hold is released and the gate is re-checked. Surface restoration
waits for the retraction to finish, including when it outlives the transition's budget, then
re-applies the current configuration on the UI dispatcher. It explicitly restores the device glyph
profile and absent-control hiding, because disabling the host clears that profile. CEF master-switch
re-enabling also restores it after retraction; neither path relies on another device publication.
The transition sequence itself is in [boot and shell](boot-and-shell.md).

`PrepareSteamUiForDesktopAsync` is the mirror image on the way out, under a shorter 2 s budget
because the user is waiting for their desktop. The desktop return retracts and closes before
`steam://close/bigpicture`, then waits up to 3 s for the Big Picture window to disappear. If it is
still there, WSGM posts `WM_CLOSE` to the window itself, which needs neither the shell protocol
handler nor Steam's main thread, waits another 3 s, and logs the window handle and `IsHungAppWindow`
either way before restoring the display scale and restarting Explorer. The whole exit is shorter
than the 20 s Explorer restore budget it precedes, on purpose.

Both holds release through `SteamUiServices.ReleaseBigPictureHold` when the transition settles.
Closing the gate detaches and disposes the channel's CDP connection, so the hold also retires a
socket Steam has stopped servicing. Without the exit half, patch traffic and the running-application
probe kept driving the front-end Steam was rebuilding, and nothing retired the dead connection. On
2026-09-26 the Big Picture entry patch pass stalled on `steam-ui.bridge`, every later evaluation
timed out for three minutes until Steam's own websocket closed and steamwebhelper restarted, the
close request thirteen seconds later was never consumed, and Explorer came up underneath a Big
Picture window Steam was no longer servicing and never answered a liveness probe.

Mode events: `PrepareSteamUiForDesktopAsync` retracts the injected Steam UI, library tabs included,
before Big Picture is asked to close, and the transport stays held until the desktop return settles
and the configured state is re-applied. `DesktopModeStarting` then clears game mode and cancels the
tab boot sync; `GameModeEntered` sets game mode, re-checks the gate and starts the tab boot sync. An
attended system wake in Game Mode also restores the Steam game captured before suspend. Once the
screensaver and lifetime patches verify, one generation-bound request dismisses the saver and uses
Steam's `ResumeGameInProgress` sequence: `SetRunningApp`, the existing overlay windows'
`NavigateToRunningApp`, then `RaiseWindowForGame` with the app's full game ID. A game without a
positive Steam lifetime or existing overlay windows is not activated. Maintenance wakes do not
activate a game, and a dispatched failure is not retried. This is separate from the
imported-shortcut running-state repair. Megabonk wake/overlay acceptance remains pending on the
maintainer's device.

Steam's Internet-page Wi-Fi switch uses the same `RadioManager.SetRadioAsync` operation as the
Overlay. The network bridge publishes Windows radio power separately from the access-point list, so
the switch also updates when Wi-Fi is off or no networks are listed. Windows refusals remain command
failures; an accepted request publishes its requested state before the normal refresh.

The header Wi-Fi indicator, download sort, the library badge and game-page stat, the Home carousel
and the Screensaver settings rows are not mode-bound. They follow their own switches in either mode,
because Big Picture on the desktop draws the same surfaces. Game-mode-only, the indicator left the
header empty until Steam's network page started a scan, and the download queue had no sort buttons,
after every restart next to Explorer (Claw, 2026-09-11). With native Quick Access off, any of these
keeps the bootstrap up on its own.

Steam's screensaver timeouts bound the display timeouts only while the Screensaver settings patch is
enabled and applying, applied or verified. After every synchronization pass and on every
SharedJSContext generation change the host drops the report otherwise, so a client without the
screensaver, such as the Stable client of 2026-09-11, leaves nothing bounding the overlay's rows.
`SteamStarted` and `SteamExited` both request a gate check, so a restart's headless context is never
connected before its own window.

### Master switch

Turning `Cef.Enabled` off stops the card volume monitor and the tab boot sync, then under the gate
disables the host and the tabs and closes the transport
(`Steam CEF integration disabled — injected UI retracted.`). Every evaluation then fails closed,
which is why removal is awaited before the choke point closes. Turning it on re-runs the gate
through readiness rather than opening directly.

### Shutdown

Shutdown closes the host's admission first, before device cleanup: every switch goes off and
in-flight requests are cancelled without a CEF round trip, so Steam's Quick Access can no longer
reach the device, AutoTDP and graphics owners while they stop. No reload, master-switch apply or Big
Picture restore starts after that. The patches stay in Steam until the host is disposed after device
cleanup; that disposal waits for the master gate only until the shutdown deadline, and a retraction
still holding the gate then leaves the host to the transport disposal. The master-switch applies,
the Big Picture restore, the tab boot sync and library-tab work started before shutdown are joined
within the same deadline.

## 4. The session host

`Shell\Steam\SteamUiSessionHost.cs` owns one `SteamUiBridgeHost` over the embedded bootstrap asset,
one `SteamUiPatchManager`, one `SteamUiModuleSet` and one `SteamUiModuleRuntime`. Its
`SteamUiModuleCatalog` builds the surface adapters over `SteamUiBackends`, declares the host's
modules and composes the ready plugins' modules beside them; `SteamUiPatchSwitches` derives each
patch switch. It registers the bootstrap patch first and every module's patches after it, starts
with everything disabled, and follows the transport's generation events and every service's change
event, hearing the device coordinator's capability and configuration changes once for all the device
rows. The session builds every backend behind the surfaces (`SteamUiBackends`) and disposes them
after the host. It derives every surface switch from the configuration into one
`SteamUiSurfaceSwitches` record, from host creation, a reload, the Big Picture restore, the master
switch and glyph profile changes alike, and hands it to the host's single `Apply`. The host derives
every patch switch from that record under one lock, so the last apply wins over an earlier one and
over a retraction in progress. Surface observation registers the toolkit's bounded
overlay-activation callback while CEF is enabled, independently of custom QAM rows. Generation
changes reinstall it; disabling CEF removes it. Unknown overlay activation after a reload remains
unknown until a fresh event.

OEM Steam QAM and Overlay actions borrow the same transport to replay the toolkit's native button
handler on an exact observed process/app identity and CEF generation. The session's controller
handoff owns physical release and restoration; the toolkit neither changes controller ownership nor
retries a command whose execution is uncertain.

### Modules and their commands

`SteamUiModuleCatalog.CreateModules` is the host-module inventory. Toolkit factories own reusable
patches and command vocabulary; WSGM factories own product pages, download sorting, glyph delivery
and guide-chord/controller-capability hooks. The runtime's module set derives the bridge allowlist
from the actual registrations. Common-plugin modules are composed separately and may be replaced
while the session runs.

| Surface group                      | Registration and backend                                                                                                                                                                                                                                                 |
| ---------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| Shell command                      | `shell` handles `wsgm.native-qam.shell/toggleQuickAccess` through the overlay toggle.                                                                                                                                                                                    |
| Quick Access rows                  | `SteamQuickAccessRowsSurface` publishes `SteamNativeSettingsService.ReadQuickAccessAsync` and answers `set` through the same offered commands as the Settings pages. Its module registers the one component host patch that mounts every Quick Access row.               |
| Performance and lighting editor    | `SteamPerformanceSurface` and `SteamFrameLimitRow` use `PerformanceServiceNativeQamAdapter`; `SteamLightingZonesRow` uses `DeviceCoordinatorLightingZonesService`. State determines availability.                                                                        |
| Display and audio                  | `SteamBrightnessSurface` uses `NativeQamBrightnessService`; an optional audio manager adds `SteamAudioSurface`. Resolution and audio-format rows are Quick Access rows.                                                                                                  |
| Radio and storage                  | An available radio owner adds network/Bluetooth; `SteamStorageSurface` uses `SteamStorageBridge` when the storage managers exist.                                                                                                                                        |
| Layout and folds                   | `SteamQuickAccessLayoutSurface` publishes `NativeQamLayout.Layout`; `SteamPanelFoldsSurface` uses `SteamPanelFoldsBackend`.                                                                                                                                              |
| Native Settings and graphics       | `SteamNativeSettingsSurface` uses `SteamNativeSettingsService`, the same producer as the Quick Access rows; the optional graphics owner's pages appear on both through `SteamGraphicsService`.                                                                           |
| Library presentation               | `SteamLibraryBadgeSurface` publishes `LibraryBadges.Current`, with the game-page details patch in the same module; `SteamHomeCarouselSurface` projects the same reading through `HomeCarousel`.                                                                          |
| Product pages                      | One `SteamPageSurface` merges all routes. Available artwork, library-import, Game Tools, settings, themes and animations services contribute their own WSGM renderer modules; the file picker is added with artwork, library import or Game Tools.                       |
| Navigation and actions             | WSGM settings adds `SteamNavigationPanelSurface`; `SteamExtensionsTabSurface` and `SteamGameContextMenuSurface` always have WSGM's own content; optional `SteamPowerMenuSurface` hands Switch to Desktop to its host backend.                                            |
| Presentation assets                | Theme styles follow `ThemeService.Enabled`; sound overrides read `SoundPackService` and report decoder status; glyph-style is a separate MainWindow patch.                                                                                                               |
| Other resident hooks               | Download sort has its own switch. Controller capabilities are registered for the session; guide-chord reset is registered when its mirror exists. Their publication policy follows host surfaces, while their patch ids take the default QAM switch in `SetPatchStates`. |
| Screensaver and native observation | Optional `SteamScreensaverSurface` shares `DisplayTimeouts` with the overlay. `SteamOverlayActivationPatch` is registered separately for native surface observation.                                                                                                     |

### Patch and publication policy

`SteamUiSurfaceSwitches.From` derives policy from the current configuration, and
`SteamUiPatchSwitches.SetPatchStates` applies it to the actual patch registry. Do not maintain a
fixed patch count: optional services, multiple patches per module and dynamic frontend modules
change the set.

| Switch or condition                       | What remains active                                                                                                                                                                      |
| ----------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `HostSurfaces` (CEF master enabled)       | WSGM routes/renderers, navigation, native Settings, Extensions tab, game/power menus, sound overrides and admitted common-plugin frontend patches. These do not require custom QAM rows. |
| `NativeQuickAccess`                       | Performance, audio, brightness, Bluetooth, storage and the device/Windows rows, layout and folds. Optional services still have to exist.                                                 |
| `NativeQuickAccess \|\| NetworkIndicator` | Network surface and publication.                                                                                                                                                         |
| `DownloadSort`                            | `wsgm.download-sort`.                                                                                                                                                                    |
| `LibraryBadge`                            | Tile badge and game-page library details. Their patches also remain installed for admitted plugin addition slots when host surfaces are on; badge state keeps its own switch.            |
| `HomeCarousel`                            | Connected-library Home replacement; `CarouselShowUninstalled` changes its state.                                                                                                         |
| `ScreensaverRowsWanted`                   | Display-off rows: host surfaces on and a display-timeout backend present.                                                                                                                |
| `HostSurfaces && Themes.Enabled`          | Theme stylesheet gate and publication.                                                                                                                                                   |
| `HostSurfaces` (overlay activation)       | The independent overlay-activation observer.                                                                                                                                             |
| Active glyph presentation                 | The MainWindow stylesheet, gated by CEF, device integration and the resolved profile.                                                                                                    |

The Quick Access component host (`steam-ui.quick-access`) is also kept for plugin Quick Access rows
when host surfaces are on; WSGM's own rows still follow `NativeQuickAccess`. Publication enablement
and patch enablement are distinct. The host surfaces keep the bridge bootstrap up; only the glyph
stylesheet is delivered without the bridge, so the global switch stays on while either is wanted. A
typed reader returning null publishes nothing and preserves the last delivered state; clear a
surface with its explicit empty state or remove its patch.

### Common-plugin frontends

`CommonPluginSteamUiSource` projects admitted package frontend modules into
`SteamPluginFrontendSurface`. The source owns package instance identities and backend admission; the
toolkit owns bundle loading, native surface registrations and in-page teardown. These modules can
supply arbitrary JavaScript/CSS, routes, menu actions, QAM tabs/rows, library/game-page additions
and patches. They run with Steam page privileges. Their optional JSON backend uses the existing
bridge; it does not require another debugger connection.

A frontend failure retracts every sibling from its package owner. Runtime callback failures also
quarantine the failing module and fault its patches. WSGM closes package admission and drains calls
before unloading code; recovery requires explicit package reload. This is separate from the bounded
host-rendered Extensions tab and from the toolkit's manifest-only `SteamUiExtensionHost`, which WSGM
does not use as its package loader. See
[plugin frontends](../external/steam-ui-toolkit/docs/plugin-frontends.md) and
[common plugins](plugin-system.md).

### Switching and synchronization

Disabling is one pass: the toolkit's patch manager removes the gates and rows before the bridge they
live in, every time. The host owns no separate patch polling loop. Service events and transport
generation changes ask the manager for a synchronization, which coalesces requests into one queued
pass, and handles the manager's `Synchronized` event after each one: it updates the sound-pack
status, reconciles the screensaver report and the WSGM settings menu, then publishes state when the
bootstrap is wanted, or lets the global switch follow `glyphs || surface observation` so an
independent patch keeps the manager alive. Patches share no resource locks: every pass runs under
the manager's one scheduler gate. The host also queues a state publication every two seconds while
host surfaces are enabled, because audio formats and Windows power policy can change without a
manager event. This refreshes the shared projections; it is not another transport or patch
scheduler.

A `SharedJSContext` generation change cancels every in-flight semantic request and releases the RTSS
observation. The RTSS observation is held only while native Quick Access is on, the bridge is ready,
and the frame-limit or overlay-level row is `Verified`: RTSS polling exists for rendered rows, not
for the session. Glyph delivery is enabled only when the setting is on and the presentation carries
resources, controller images or absent controls (`Log.Change("steam.ui.glyphs", …)`).

Disposal runs the disable passes, disposes the runtime first so it stops answering, then the patch
manager, the bridge and the services; the shell detaches and disposes the transport afterwards.

### Screensaver settings

Steam's Big Picture screensaver runs natively on Windows on its own idle timeout, and holds no power
request while it does. WSGM leaves it Steam's. The display-off timeouts are edited on Steam's Power
page ("Screen and sleep") and the overlay's Power page, through the one session owner
`Shell\Display\DisplayTimeouts.cs`; the toolkit's `SteamScreensaverSurface` publishes no rows of its
own into the Screensaver section, only the custom screensaver sources. Nothing caches the values;
every surface reads Windows each time.

The gate reports Steam's `system_idle_screensaver_ac_sec` and `system_idle_screensaver_battery_sec`
and whether Steam believes the machine has a battery, when it first reads them, when they change on
the page and whenever the page opens. `Core\Power\DisplayTimeoutPolicy.cs` bounds each display
timeout by the screensaver timeout Steam pairs with it: plugged-in by plugged-in, battery by
battery, and both by the plugged-in one on a machine Steam believes has none, because that is the
only timeout it shows there. A report finding a display timeout below its bound raises it once to
the shortest preset at or above it (`Display timeout … raised from … to …`); a refused write is
logged, not retried. Steam's rows offer only allowed choices and the backend refuses anything else
with the reason; the overlay's cycle skips forbidden presets and names the bound in the row
description. Zero means never for the display and disabled for the screensaver, so it satisfies
every bound and imposes none. The rows follow the CEF master switch and are not declared in
overlay-test.

The host's existing two-second publication also samples `Interop\LastInput` (`GetLastInputInfo`)
through `Shell\Screensaver\ScreensaverInputActivity`, including keyboard, mouse and touch outside
Steam's window. The unsigned tick subtraction handles Windows tick wrap; a failed read publishes no
activity. No new input hook, polling service or controller event is involved.

`screensaver-activity.ts` combines that observation with the native Screensaver active state at the
existing, named `Screensaver.NotifyActiveStateChanged#1` handlers. A native activation becomes
visible only after both Steam and Windows report genuine idleness, using Steam's applicable
AC/battery screensaver timeout. Real Windows activity dismisses an already visible saver. Steam's
controller/touch dismissal still wins immediately; an explicit preview remains visible until later
input. `ForceScreensaver(false)` alone cannot repair automatic activation: the current native
handler clears forced-preview mode and immediately reevaluates its original idle query.

After a wake nothing has given Steam input yet, so a saver that was showing when the display went
dark can stay up over a black screen. `Shell\Power\PhysicalWakePolicy.cs` owes one dismissal per
physical wake: a resume after an accepted suspend, or this session's display lighting after it went
dark (the Atlas 8's wake on 2026-11-07 was a display-off wake with no system sleep). Whichever
signal comes first takes it, and the stale half of a modern standby wake never arms it. The session
host makes that one call through the toolkit's `SteamScreensaverDismissal` as soon as its patch is
verified on an open shared context, which after a sleep is the reconnect's verification pass. It
uses Steam's own input call, `ForceScreensaver({enabled: false})`, is never retried, and logs
`Steam screensaver dismissed after a wake (…): it was showing` or that it was not delivered.

The filter reaches already registered subscribers and future `GetActiveState` readers. It never
changes the configured timeouts or the display-off boundary. A five-second observation lease
restores native behavior if the host stops publishing. Removal restores the exact service and
registry members, cancels the lease and republishes native state; a CEF generation replacement
starts afresh. Module fingerprints and protobuf/registry shapes must resolve uniquely; unavailable
activity integration is reported in the gate's `inputActivity` status while timeout rows remain
usable.

`Shell\Screensaver\ScreensaverService` is the shared owner for local image folders and manifest
packs. Its `ScreensaverCatalog` scans and watches the sources, and its `ScreensaverPlayerProcess`
runs the renderer. The same surface publishes the catalogue and validated commands; the Overlay uses
the same service. `screensaver-content.ts` appends source identities to native
`GetLocalScreensavers` results while retaining stock entries. Native activation starts a separate
medium-integrity renderer under an owned kill-on-close job. Pack HTML and JavaScript never enter
Steam's execution context. Generation replacement, disabling the surface and host retirement stop
the player. The existing publication also consumes folder-watch changes and detects a missing active
root. See [local screensavers and the scene boundary](screensavers.md) for the package model,
limits, fallback and cleanup contracts.

## 5. The injected asset

### Build

`eng\build-steam-assets.mjs` compiles one script from the fragment list the toolkit defines in
`eng\steam-ui-fragments.mjs` (`types.ts`, `bridge.ts`, `ownership.ts`, `rpc.ts`, the other top-level
helpers and `gates\*.ts` sorted, then `components.ts`), WSGM's fragments under
`Core\SteamUiAssets\Source`, and the toolkit's `epilogue.ts`. The toolkit's prelude build uses the
same list. Fragments are discovered by directory: adding a gate is a new file in the toolkit's
`gates\` plus its `Steam*Surface` class, and nothing else. Every fragment after `bridge.ts` opens
with a `// @fragment <label>` marker. The program is type-checked with TypeScript 7, type-stripped,
cut at `// @steam-ui-bundle-start`, formatted with Prettier, and written as
`Core\SteamUiAssets\NativeQamBootstrap.js`. At runtime `Core\Steam\SteamUiAssetCatalog.cs` hashes
the embedded bytes and hands that SHA-256 to the bridge as the asset's identity; the drift check is
what keeps a hand edit from shipping.

| Check                         | Fails on                                                                                  |
| ----------------------------- | ----------------------------------------------------------------------------------------- |
| `npm run steam-assets:check`  | stale file, a second `.js` beside the asset, an empty file, a BOM, invalid UTF-8          |
| `npm run steam-assets:claims` | every toolkit emitted-asset check and WSGM's module discovery check, on the shipped bytes |

Both run in `eng\verify.ps1` and in CI.

### Anatomy

| Region                 | Origin  | Content                                                                                                                  |
| ---------------------- | ------- | ------------------------------------------------------------------------------------------------------------------------ |
| prelude                | toolkit | reuse check, request/subscribe/deliver/dispose, gate registry, ownership primitives, `transportReply`, `invalidateQuery` |
| `gates\audio.ts`       | toolkit | supplies `SteamClient.System.Audio`                                                                                      |
| `gates\bluetooth.ts`   | toolkit | replaces the Bluetooth service stub's methods                                                                            |
| `gates\brightness.ts`  | toolkit | reveals brightness and claims `SetBrightness`                                                                            |
| `gates\network.ts`     | toolkit | overrides `networkManagementAvailable`, feeds the network store                                                          |
| `gates\performance.ts` | toolkit | supplies `SteamClient.System.Perf`                                                                                       |
| `components.ts`        | toolkit | the React component host that mounts rows into Valve's panels                                                            |
| `epilogue.ts`          | toolkit | `return installResult;`                                                                                                  |

Every gate returns `{install, remove, status}` and registers itself under its name. The C# side
reaches a gate through `window[namespace].gate(name)`; a missing gate reads the same as a missing
bridge.

### Gates

| Gate         | Found by                    | What it does                                                                                                                                                                                                                                                                              | Markers                                                                                                 |
| ------------ | --------------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------- |
| `perf`       | perf store fingerprint      | `supplyNamespace(SteamClient.System, "Perf")` with `UpdateSettings(base64)` decoded through the store's own message class and forwarded as `updateSettings {delta}`; state written into `SystemPerfStore.m_msgState`                                                                      | `__steamUiOwnedNamespace`                                                                               |
| `audio`      | audio store fingerprint     | supplies `System.Audio` (`GetDevices`, `SetDefaultDeviceOverride`, `SetDeviceVolume(id, direction, volume)`, no-op app volume, eight `RegisterFor*`); state feeds the running store through `RegisterOrUpdateDevice` and sets `m_bAvailable`; dispatches a volume change only above 0.004 | `__steamUiOwnedNamespace`                                                                               |
| `brightness` | display store fingerprint   | `claimValue` on `is_display_brightness_available`, `claimMember` on `SetBrightness` → `setBrightness {percent}`; state sets the slider                                                                                                                                                    | `__steamUiBrightnessRevealed`, `__steamUiOriginalBrightnessAvailability`, `__steamUiOwnedSetBrightness` |
| `network`    | `window.SystemNetworkStore` | `claimAccessor` on the prototype getter `networkManagementAvailable`; wraps start/stop scanning and always calls through; writes up to 24 synthetic access points (ids 990001+) through `SetDeviceInfo`; removal deletes them and calls `ForceRefresh`                                    | `__steamUiOwnedGetter`, `__steamUiOriginalGetterDescriptor`, `__steamUiOwnedNetworkScan`                |
| `bluetooth`  | service stub fingerprint    | replaces eleven methods on the stub; one synthetic adapter; invalidates `["BluetoothManagerService","State"]`                                                                                                                                                                             | `__steamUiOwnedBluetoothService`, `__steamUiOriginalBluetoothServiceMethod`                             |

### The component host

`components.ts` is one gate (`steam-ui.quick-access`, registered by `SteamQuickAccessRowsSurface`)
that renders into Steam's React tree and includes the shared UI kit stylesheet in the roots that use
it. It resolves Valve's own primitives by localization token and source shape (React, the slider,
dropdown and toggle fields, panel section and row, the localizer), then registers a transform on the
shared `React.useMemo` claim so that when the Quick Access tab array passes through a memo, two
panels are replaced by wrappers. The Performance panel is found by export identity through
`#QuickAccess_Tab_Perf_Common_Settings`, `#QuickAccess_Tab_Perf_BatteryTimeRemaining` and
`.ON_FRAME?` (Stable and Beta spell the platform flag's read differently before it); the Quick
Settings panel by source containing `#QuickAccess_Tab_Settings_Section_Other_Title` and
`#QuickAccess_ReorderControllers_Button`.

The wrappers draw WSGM's rows in the toolkit UI kit's groups after Valve's Performance tree: blocks
with a fill and border under a heading that carries the section's glyph. Most rows are
`SteamSettingsRow` descriptors that `SteamNativeSettingsService.ReadQuickAccessAsync` publishes in
sections (`powerPreset`, `powerProfile`, `hybridCores`, `cpuBoost`, `vrr`, `powerLimit`, `autoTdp`,
`controllerTarget`, `resolution`, `audioFormat`, `charging`, `lighting`, `deviceDescriptors`) and
the toolkit draws with Steam's fields, its draft keeping and its refusal line, so a value, label,
glyph and folded summary come from the same row the Settings page draws. What stays bespoke is the
frame-limit slider, the inline lighting editor (`lightingZones`) and Valve's own components. WSGM
supplies the sections, their titles, glyphs and folds and which kinds each holds, as
`Shell\Steam\NativeQamLayout.cs` published through the toolkit's layout surface; the section ids are
the titles, so the folds kept in `quick-access-folds.json` carry over. Quick Settings places Display
before the native controls, then Charging and RGB lighting after them, and wraps Valve's own
sections so they get the same block look. Performance groups profile scope, power profiles,
display/frame rate, power limits, controller and reset; Valve's battery line above them is kept at
one line's height. Every group but Profile scope folds and starts folded, and a folded heading
reports what its rows hold (the chosen profile, the frame cap, the watts, the charge limit). Every
Quick Access fold, the Extensions tab's items and each theme's patches included, goes through the
toolkit's one fold surface: the sections the user opened are sent to `SteamPanelFoldsBackend` and
kept in `quick-access-folds.json`, so an open section outlives Steam rebuilding the tab. A section
whose WSGM rows all draw nothing, such as Power limits and Controller without a device, stays
mounted but out of layout. WSGM's layout hides Steam's two FPS-counter rows, which its own overlay
replaces. The wrap is one transform on the toolkit's shared `useMemo` claim, which the Screensaver
settings rows use too; `useMemo` is handed back when the last transform on it is removed. RGB
brightness stays visible; Edit color reveals the zone and HSV sliders only when needed.

Rows and section headers carry a glyph from `icons.ts`, drawn by the toolkit on a 24x24 grid rather
than taken from the client, filled with `currentColor` so it inherits the row's colour. A row passes
it as Field's `icon`, which every Valve field forwards; sliders add `iconLocation: "front"` so the
glyph sits with the label instead of beside the track. A header pairs an 18px glyph with its title,
which `PanelSection` accepts because `title` is rendered as-is. No glyph is used twice: a header
never repeats one from a row inside it, and no two rows share one, because the panel is navigated by
shape before the label is read.

Valve's rows take no props. The overlay-level row is rendered and cloned with an icon, which works
because Valve's slider wrapper spreads unknown props into `SliderField`. The per-game toggle returns
a Fragment, the reset row is a button, and the profile header already draws the game's capsule art,
so those three keep Valve's own appearance. The profile a preset row reports is Valve's `LabelField`
with the scope and status as its description, rather than the unstyled divs it used to be.

| Kind                 | Row                                                                                           | Placement      |
| -------------------- | --------------------------------------------------------------------------------------------- | -------------- |
| `valveProfileHeader` | Valve's "Use profile from" header and the per-game toggle                                     | Performance    |
| `powerPreset`        | AC/battery assignments, including source-specific Custom, and read-only active device profile | Performance    |
| `powerProfile`       | Windows power-plan dropdown                                                                   | Performance    |
| `valveOverlayLevel`  | Valve's overlay-level selector                                                                | Performance    |
| `frameLimit`         | WSGM slider with a "Disable frame limit" switch                                               | Performance    |
| `vrr`                | WSGM toggle labelled by `#QuickAccess_Tab_Perf_EnableVRR`                                     | Performance    |
| `powerLimit`         | Sustained power (PL1) and Boost power (PL2), driven by observed device values                 | Performance    |
| `autoTdp`            | WSGM toggle "Automatic TDP" and, while on, its "Target frame rate" slider                     | Performance    |
| `controllerTarget`   | Valve dropdown labelled by the controller section title                                       | Performance    |
| `valveReset`         | Valve's reset button                                                                          | Performance    |
| `resolution`         | WSGM dropdown "Display resolution"                                                            | Quick Settings |
| `refreshRate`        | WSGM slider notched to the rates Windows lists, beside `frameLimit` on the Performance tab    |
| `deviceControls`     | charge limit, lighting brightness, zone dropdown, colour preview, hue, saturation, value      | Quick Settings |

| Bound              | Value                                                                |
| ------------------ | -------------------------------------------------------------------- |
| Value ranges       | the device's own descriptors; a row draws without a reading, clamped |
| Slider drag        | echoed locally until `onChangeComplete`                              |
| Colour edit commit | 350 ms after the last change                                         |

`status(kind)` reports `registered`, `hostVersion`, `performanceRootWrapped`, render outcomes and
the last error; the C# verify reads it and logs under `steam.ui.append.<id>`.

## 6. Gate patches on the C# side

The toolkit's `SteamGatePatch` is an id, a gate name, a fingerprint and a subject; each surface
class declares its instance as `Patch`. Its probe is the injected gate's own `probe()`, the pure
`find` of the toolkit's `defineGate`, which answers ready, not ready (what it needs is not mounted
yet, such as Home while Big Picture is closed) or incompatible (a module that moved, a member it
cannot claim), with the facts it saw. While installed a gate answers from the handles it holds, so a
holding gate stays compatible with its own next probe; a find that recognises a component by its
source sees through the gate's own claim. Verification and removal read the gate's standard
`status()` through one shared predicate each. Authored source tokens identify the candidate; no
literal module id is retained. A registered page's probe is its `registerSteamPage` components and
`required` list. WSGM's own gates (controller caps, chord reset, download sort, customization and
launch actions) answer the same probe shape.

The patch manager treats `Incompatible` as standing for the generation: it is logged once and probed
again only after a new generation or a switch change. A gate that is `AbsentTarget` is left to the
periodic health check, which asks every absent gate's probe in one evaluation and synchronizes the
ones now ready, so Home's carousel installs when Big Picture opens. Every patch counts its own
retries, and the warning after the last one names each patch with its last failure.

`SteamUiModuleResolver` owns the module boundary for probes, the injected bridge, library tabs and
download sorting. Its single JavaScript source is embedded for standalone expressions and composed
into the asset. Fingerprints are source-only scans; export resolution requires one match. The
resolver rejects a missing matched factory before entering webpack, whose failed loads can leave
empty exports cached. Features supply fingerprints and interpret exports, but do not scan and
execute the registry. The network gate reads `window.SystemNetworkStore`, which Steam publishes
itself, instead of loading its module or constructing the singleton. Factory presence alone does not
prove dependency readiness, so these checks supplement the attachment gate.

Nothing names a module id or a minified export name. A gate resolves a module by a source
fingerprint that matches it alone and takes the export by its shape with
`exported(tokens, predicate)`. The audio store is the export carrying `m_bAvailable` and
`RegisterOrUpdateDevice` in the module with `SteamClient.System.Audio`. The perf and display stores
are the exported classes whose `Get()` body declares `m_msgState` or `m_flDisplayBrightness`. The
Bluetooth stub is the object with `GetState` and `Pair` in the module naming
`BluetoothManager.GetState#1`. The query client is the one with `invalidateQueries` in the provider
module carrying `ReactQueryDevtools` and `offlineFirst`. Native QAM, Home and keyboard replay and
the side-menu snapshot read Steam's own `window.SteamUIStore`. The September 2026 beta renumbered
every module and refused each gate that had named one; the record is in
[steam-cef.md](steam-cef.md).

| Gate        | Verify                                  | Remove              |
| ----------- | --------------------------------------- | ------------------- |
| perf, audio | `installed && namespacePresent`         | `!namespacePresent` |
| brightness  | `installed && available && setterOwned` | `!available`        |
| bluetooth   | `installed && replaced > 0`             | `!installed`        |
| network     | `installed && available`                | `!available`        |

`SteamUiBridgePatch` probes only webpack and React, so a moved Quick Access module cannot take the
host pages, badges and other gates down with it, and never retains a module id in C#. The Quick
Access component host is one gate with one probe, `SteamQuickAccessRowsSurface.HostPatch`: it
resolves the performance panel, Valve's fields, panel layout and localizer once and mounts every
Quick Access row. Every command payload is read by the surface's module with `SteamUiPayload` before
WSGM's backend sees a typed value.

`Core\Steam\SteamInputGlyphStylePatch.cs` targets the main window with the default 8 s phase
timeout, probes the parsed stylesheets for the two build-coupled classes rather than the DOM,
installs one `<style id="wsgm-handheld-glyphs" class="wsgm-glyph-style">`, and removes only nodes
with that class. The reasoning is in [steam-cef.md](steam-cef.md).

## 7. The native Quick Access Menu

Valve's performance, audio, Bluetooth and network surfaces ship in the Windows client and are inert
only because nothing answers behind them. WSGM supplies the answers through the gates above and
mounts its own rows through the component host. The four gates it may open, and the platform
constant it never touches, are in [steam-cef.md](steam-cef.md).

### Command flow

A row calls `request(patchId, command, payload)`; the bridge allocates a positive action generation,
the host authorizes the envelope, `SteamUiModuleRuntime` routes it to the module's handler, and the
handler reads the payload with a strict reader (exact object shape, bounded strings, ranges).
Results travel back as a response envelope; every refusal is logged once under
`steam.ui.request.<patch>.<command>`. Correlation ids are
`steam-ui:<context>:<document>:<sequence>:<action>` and RTSS commands carry origin `native-qam`.

### State flow

The bridge isolates subscriber exceptions during cached replay and later delivery. A failing module
callback cannot interrupt another subscriber or prevent installation from retaining its cleanup
handle. The power-limit rows subscribe to observed PL1/PL2 state, so profile changes refresh both
sliders. Completed user edits send one explicit command for the selected limit. A failed or
uncertain command is shown without an automatic retry. The old SteamOS Manager overlay, saved TDP
setting watcher and single toggle/slider pair are removed.

Service change events and the host's two-second native-state refresh coalesce publication rounds.
The bridge replays its latest state to new subscribers. Host-to-page state, responses and refusal
text have no aggregate bridge size cap. Envelopes over 262,144 UTF-16 characters stream in
acknowledged parts under one delivery id; the page reassembles the complete envelope before
notifying subscribers. Parts never split a surrogate pair and an incomplete delivery never renders
partial state. A failed publication is logged under `steam.ui.publication.<patch>` and a page can
subscribe to its refusal. The former 16 KiB request and 32 MiB delivery caps are not the current
contract.

Page-to-host requests use the CDP notification path, whose complete parameter JSON has a 1 MiB cap.
Requests are not streamed in that direction. The page permits 32 pending requests with a five-second
timeout, and the host has 64 queue slots to leave room for cancellations. Schema 1, allowlisted
patch/command pairs, positive request/action generations and current execution-context/ document
identity govern authorization. A publication stamped with a revision is not read or serialized again
while the current document already holds that revision.

Windows refresh includes brightness every 2 s, network first after 2 s then every 10 s with a 400 ms
scan debounce, and the host's native-state refresh for audio formats and Windows power policy. A
perf delta field equal to the desired value is dropped as an echo
(`Log.Change("native-qam-echo-<Kind>")`), which ended a 4/0 overlay-level ping-pong.

### Quarantined modules

`SteamUiModuleRuntime` raises `ModuleFailed` when a module's publication or command callback throws,
refuses that module's traffic from then on, and faults its patches in the patch manager. A faulted
patch is removed and stays off whatever the feature switches say, so the next Quick Access enable
cycle cannot mount a surface with nothing behind it. The session host only logs the failure. The
quarantine lasts as long as the module is registered: for WSGM's own modules that is the session.

### Advanced audio

The Audio section of Quick Settings holds three Quick Access rows, Channels, Format and Spatial
sound, which are also the Advanced playback rows of Steam Settings > Audio. Their keys name the
playback endpoint that offered them, so a choice made against one output cannot reach the output
that is default by the time it arrives. `NativeQamAudioFormatService` validates every value against
the latest observed capability before it reaches `AudioProfileService`, which is the same service
the Overlay panel writes through, so there is one Windows implementation behind both. A row with no
choice is not drawn, and one with a single choice is disabled.

### Degradation

Brightness reads and user writes are serialized by `NativeQamBrightnessService`. The resident
session owns its single poll, so Overlay Tools brightness works with CEF disabled, and both surfaces
share confirmed state. Unavailable readback disables the retained Overlay slider, and projection
changes never dispatch a write. A successful read advances the monotonic revision only when the
confirmed percent changes. A successful write returns the written percent as observed state, through
the same sequence, and the poll corrects it if the panel settles elsewhere. The toolkit separates
pending requests from confirmed state and rejects older revisions. It applies matching readback to
Steam's observable even when the user requested that same percent, because dropping that
acknowledgement used to leave Steam's initial 100% value intact. Programmatic observable changes and
their matching setter echoes cannot dispatch hardware writes. Failed or refused writes report a
reason without retrying. The service tests and the emitted brightness fixture cover this without
hardware; focused controller/touch and reconnect checks remain attended.

Without a device coordinator the producer offers no TDP, AutoTDP, device-control or
controller-target row, and a command for one is refused as no longer offered. Audio, network and
Bluetooth modules are not declared at all without their managers, and no resolution row is offered
without a resolution owner. A perf control is hidden by omitting its field; a component that cannot
mount reports why in `renderOutcomes`. The power-profile and processor-core dropdowns hide when they
publish no options, which is how a processor with one kind of core shows no core row.

`state received but rejected by validation` is the outcome to look for when a row that used to draw
stops drawing. The host published something the injected half refused, so the control returns null
and the row vanishes with no other symptom. It has caused three separate disappearances of the
frame-limit row, all with that one line as the only evidence: enum fields no state carried after a
simplification (2026-09-02), a 12 FPS cap under a 30 FPS bookend (2026-09-03), and a `deferred`
progress term the vocabulary did not list (2026-09-04).

**A validator's closed vocabulary is a contract, and every host outcome has to be in it.** The
frame-limit row's `progress` list mirrors the eight `PerformanceCommandPhase` values one term at a
time, so a settled write goes out as `applied`. `Deferred` was left out when it was written, so a
cap saved against a game Steam had named but Windows had not exposed took the row down the moment
the user touched the slider. `EveryCommandPhaseProjectsToAProgressTermTheInjectedRowAccepts`
enumerates the phases and reads the vocabulary out of the built asset, because a restated copy would
agree with itself while disagreeing with the script that runs. A validator gaining a field or a term
needs the same treatment.

### Performance state

The toolkit's `SteamPerformanceState` mirrors Valve's `CMsgSystemPerfState`: `limits`,
`settings.global`, `settings.per_app`, `current_game_id`, `active_profile_game_id`. Every field is
nullable and omitted when null, which is how a Valve control is hidden without CSS. Display fields
carry an `_external` twin because the Claw's built-in panel reports itself as external.
`Core\Performance\NativeQamPerfProjection.cs` is WSGM's policy about what to put in it. It never
publishes an fps limit of zero: `fps_limit` is the desired cap or the lowest option and
`is_fps_limit_enabled` says whether it applies.

| Topic         | Rule                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                           |
| ------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| 769           | Valve's "no game" is pseudo-app 769, not 0. Both ids default to `"769"`; `active_profile_game_id` equals the AppID only when the per-application profile is enabled; a delta carrying 0, 769 or an out-of-range id is read as "global".                                                                                                                                                                                                                                                                                                                        |
| Overlay level | Valve's enum is Hidden 0, Basic 1, Medium 2, Full 3, Minimal 4 while the selector shows OFF, Minimal, Basic, Medium, Full; `SteamOverlayLevelWire` maps both ways.                                                                                                                                                                                                                                                                                                                                                                                             |
| Deltas        | `UpdateSettings` receives a base64 protobuf, decoded with the message's own `deserializeBinary` and read by `SteamPerformanceDeltaReader`. Recognized: `fps_limit`, `is_fps_limit_enabled`, `perf_overlay_level`, `is_vrr_enabled`, `display_refresh_manual_hz`, `is_game_perf_profile_enabled`, `is_advanced_settings_enabled`, `reset_to_default`; anything else is logged as unbacked. A delta naming another AppID is refused as stale. Fields apply in arrival order, echoes skipped, the first failure collected; `AppliedUnverified` counts as success. |
| Frame limit   | A cap in RTSS that changes no display state; the refresh rate is its own slider. Bookends are the lowest and highest option, else RTSS's caps; the manual refresh row exists only under `FrameLimitOnly`; the switch writes zero or the displayed cap.                                                                                                                                                                                                                                                                                                         |
| Header        | Driven by Steam's AppID as soon as Steam names a game, only later by the RTSS executable.                                                                                                                                                                                                                                                                                                                                                                                                                                                                      |
| TDP           | Selects sustained and boost descriptors by SDK roles `PowerSustainedLimit` and `PowerSlowLimit`; requires readable/writable integer watts with valid observed state, range and step. Independent PL1/PL2 sliders send user-origin commands with a 5 s timeout through the coordinator. Profile readback updates both; Steam's saved TDP setting is never replayed.                                                                                                                                                                                             |

Other rows: the controller-target dropdown offers the intersection of the three managed targets with
what the backend can build, is disabled below two options, and tells the user to restart the
application when a game holds the target. Device controls select capabilities by SDK role, refuse an
ambiguous match, and re-resolve descriptors at execution time. Audio maps endpoints through the
audio manager on the UI thread. Bluetooth maps `pair` and `cancelPair` to scanning because pairing
is prompt-driven, accepts `setTrusted` and `setWakeAllowed` as no-ops, and reads adapter state from
the radio manager. The network gate merges the connected access point the radio manager reads from
`WindowsRadio.GetWifiStatus` into the store, matched to the scanned rows by SSID bytes and security,
which is what gives the header Wi-Fi indicator a signal on Windows.

The power-limit surface exposes a Unified TDP toggle using the coordinator's persisted manual mode.
Unified mode shows one TDP slider and both observed limits in its description; split mode shows both
independent sliders. Configuration changes publish mode updates, including selections made in
Overlay. Toggle requests persist policy without applying a wattage.

## 8. Library features

Home's carousel reads Steam's Non-Steam collection alongside installed games, so custom shortcuts
appear even before their first launch. Shortcut additions and removals refresh the same list and
background; duplicates from Steam's recent list are removed. The host combines disconnected Steam
library IDs with the shortcut tracker's unavailable entries, so missing drives or files exclude
non-Steam games even though Steam treats shortcuts as installed. The recent-list fallback respects
these exclusions too; if every candidate is unavailable, the carousel is empty. The tracker and
inventory remain shared with the Overlay.

The findings behind each of these are in [steam-cef.md](steam-cef.md).

| Feature              | Files                                                                                                                                  | Mechanism                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                     | Switch                                                        |
| -------------------- | -------------------------------------------------------------------------------------------------------------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------- |
| Library tabs         | `Core\Library\SteamLibraryTabs.cs`, `Shell\Library\LibraryTabManager.cs`                                                               | legacy resident in SharedJSContext; wraps `useMemo` through React's dispatcher slot to append fake in-memory collections; inputs `window.__wsgm.tabs`, `tabOrder`, `hiddenTabs`; kill switches `suspendTabs`, `disableTabs`; `PushOrderAsync` debounced 600 ms                                                                                                                                                                                                                                                                                                                                | `Cef.LibraryTabs`                                             |
| Library badge        | `Shell\Library\LibraryBadges.cs`, toolkit `SteamLibraryBadgeSurface`                                                                   | patch lifecycle; claims the library tile memo and draws the library name beside Valve's Steam Input badge, green installed and grey not; WSGM names every library, cards and Steam's other registrations; reports Big Art Mode as `steam.home.layout`                                                                                                                                                                                                                                                                                                                                         | `Cef.CardManager`                                             |
| Home carousel        | `Shell\Library\HomeCarousel.cs`, toolkit `SteamHomeCarouselSurface`                                                                    | patch lifecycle; claims Home's memo and adopts a Home already on screen, replaces the carousel's `games` array with the attached libraries' games and clears its whole-list overscan; excludes games on disconnected cards; reports its counts as `steam.home.carousel`                                                                                                                                                                                                                                                                                                                       | `Cef.ConnectedLibraryCarousel`, `Cef.CarouselShowUninstalled` |
| Current game         | toolkit `SteamCurrentPage`                                                                                                             | one-shot read in the visible window: signal `focus`, else `hero image`, else the library route                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                | —                                                             |
| Library data         | toolkit `SteamLibraryData`, `Core\Library\LibraryFilter.cs`                                                                            | read-only: lists collections, games and store tags; WSGM's compiled filter predicates are batched into one evaluation by `LibraryFilter.EvaluateAsync`                                                                                                                                                                                                                                                                                                                                                                                                                                        | —                                                             |
| Downloads            | toolkit `SteamDownloadActivity`, `Core\Steam\SteamDownloadSort.cs`                                                                     | overview is a one-shot `RegisterForDownloadOverview` with immediate unregister (keep-awake, screen-off mute); the sort gate transforms the header on the JSX claim, builds buttons from Valve's `Focusable`, renumbers through `SetQueueIndex` every 120 ms                                                                                                                                                                                                                                                                                                                                   | `Cef.DownloadQueueSort`                                       |
| Launch configuration | `Core\Steam\SteamLaunchConfig.cs`, `Core\Steam\SteamCustomLaunchCommand.cs`, toolkit `SteamApps`                                       | reads through `RegisterForAppDetails` (3 s timeout, unregister); writes `SetAppLaunchOptions` for titles, `SetShortcutExe` + `SetShortcutLaunchOptions` for shortcuts, verbatim, 400 ms settle; clipboard fallback with CEF off                                                                                                                                                                                                                                                                                                                                                               | —                                                             |
| Artwork              | `Core\Artwork\`, `Shell\Artwork\`, toolkit `SteamApps`, `SteamPageSurface`                                                             | the page searches providers in parallel, the Game Library's automatic match asks them in order; SteamGridDB and Screenscraper.fr over HTTPS, each behind its own gate, bounded downloads, format from the image's bytes; native tabbed Steam route; clear/apply through the running client                                                                                                                                                                                                                                                                                                    | `Cef.Enabled`                                                 |
| Game Library         | `Core\Library\`, `Shell\Library\GameLibrary*`, toolkit `SteamApps`, `SteamLibraryData`, `SteamFilePickerSurface`, `library-capsule.ts` | ten sources, each detected on its own and read together; Xbox packages classified by runtime with one Store catalog lookup per package family, remembered for the session; launcher titles as exact command routes; artwork candidates gathered in the background and picked before saving; the library read in one call per scan or run; shortcuts written through the running client one at a time with a settle, a new id confirmed in the toolkit by a before/after library diff which is the authority and its fields read back, an unconfirmed write stops the run and is never retried | `Cef.Enabled`                                                 |
| Libraries            | `Core\Library\SteamLibraryFolders.cs`, `Core\Library\SteamLibraryVdf.cs`, toolkit `SteamInstallFolders`                                | `AddInstallFolder` on the running client after purging same-path registrations; removal iterates one snapshot; WSGM resolves a card's content id to one path first and refuses an ambiguous one; `libraryfolders.vdf` splice with Steam closed                                                                                                                                                                                                                                                                                                                                                | `Cef.SdFormat`                                                |

### Host-owned surfaces

The pages, the game menu and the plugin tab are WSGM's own and exist whether or not any plugin is
installed. Each is gated on CEF itself, not on native Quick Access, and each republishes when its
backend raises `Changed`. The host subscribes to both page backends for that reason: their commands
answer at once and finish in the background.

| Patch id                     | Backend                                  | Republished on                               | On config reload         |
| ---------------------------- | ---------------------------------------- | -------------------------------------------- | ------------------------ |
| `steam-ui.pages`             | `SteamUiModuleCatalog.ReadPages`         | the host's page set                          | nothing                  |
| `steam-ui.extensions-tab`    | `SteamExtensionsTabBackend`              | plugin changes, `GameLibraryService.Changed` | nothing                  |
| `steam-ui.game-context-menu` | `SteamGameContextMenuBackend`            | plugin changes                               | nothing                  |
| `steam-ui.power-menu`        | `SteamPowerMenuBackend`                  | its `Changed`, when the session mode changes | nothing                  |
| `wsgm.artwork-browser`       | `SteamArtworkBrowserSource`              | its `Changed`                                | `ConfigurationChanged()` |
| `wsgm.library-import`        | `GameLibraryService`                     | its `Changed`, its artwork stage's `Changed` | reads `AppConfig` live   |
| `wsgm.game-tools`            | `GameToolsService.ReadStateAsync`        | its `Changed`                                | nothing                  |
| `wsgm.game-tools.library`    | `GameToolsService.ReadLibraryStateAsync` | its `Changed`                                | nothing                  |
| `wsgm.cards`                 | `LibraryManagerService`                  | its `Changed`                                | `ConfigurationChanged()` |
| `wsgm.library-tabs`          | `LibraryManagerService`                  | its `Changed`                                | `ConfigurationChanged()` |
| `steam-ui.file-picker`       | toolkit `SteamFilePickerSurface`         | nothing: commands only                       | nothing                  |
| `wsgm.settings`              | `WsgmSteamSettingsService`               | its `Changed`, plugin changes                | `ConfigurationChanged()` |
| `wsgm.graphics`              | `SteamGraphicsService`                   | `GpuCoordinator.Changed`, its own writes     | nothing                  |
| `wsgm.themes`                | `ThemeService`                           | its `Changed`                                | `ConfigurationChanged()` |
| `steam-ui.theme-styles`      | `ThemeService.ReadStyles`                | its `Changed`, under its own styles revision | `ConfigurationChanged()` |
| `steam-ui.navigation-panel`  | `WsgmSteamSettingsService.ReadMenu`      | graphics packages starting and stopping      | nothing                  |

QAM Performance has one folding group per GPU publisher, named for its vendor, such as Intel GPU: a
titled Quick Access row section no layout section names, kept folded under `settings.<page id>`.
Adapter and display categories are plain sections inside it, using `SteamGraphicsService` for
values, overrides and writes. Overlay GPU categories retain their individual folding groups. QAM
Quick Settings places Channels, Format and Spatial sound under Audio, separately from Display.
Channel choices preserve the current encoding when the new layout supports it; Format lists only
encodings for the active channel layout. Off is a label, not the spatial format GUID.

The main menu's WSGM row, before Power, is drawn by Valve's own route entry and navigates to
`/wsgm/settings` with Valve's own action; the host is never asked. That page is drawn by the
toolkit's settings renderer with Steam's own Settings components; see "WSGM's settings page in
Steam" below. GPU controls live in the Performance QAM's vendor sections; the left menu has no
separate Graphics entry.

Steam's Big Picture power menu gets back its own Switch to Desktop while WSGM is in Game Mode. Valve
draws that entry only under gamescope and answers it with SteamOS's session service, so on Windows
it never appears. The toolkit's power menu gate appends it, with Steam's localized label and the
item and separator types the menu already rendered, as the menu's root passes through the shared JSX
claim; selecting it sends `switchToDesktop`, which runs the same desktop transition as the overlay's
Return to Desktop and is refused outside Game Mode or during another transition. The menu was mapped
from the installed client offline on 2026-09-28. The gate recognises the root by its label and its
Shutdown or Restart entry. It once also required an `onCancel`, but only the controller power chord
passes one: the main menu's Power entry and Steam's system request open the menu without it, so the
entry was missing there. The 2026-10-20 client also draws Sleep as a plain item, so Sleep no longer
identifies the menu.

Overlay tools now complete their workflows in the Overlay. The importer opens the native artwork
host as a nested page, preserving its review when the user returns. CEF retains its native routes
and the existing running-client write owners.

The Game Library page draws its posters with the toolkit's `createSteamCapsule`, which builds the
element Steam's gamepad library draws, from the library item class map the library badge also finds
(`LibraryItemBox` with `Portrait` or `Landscape`, `PortraitImage`, the shine and the overlay areas),
because Steam's own capsule takes an app overview and cannot draw a title Steam does not have yet.
Its sources are ticked with Steam's `DialogCheckbox`, which lives in its own module, found by
`DialogCheckbox_Container`; the page falls back to Steam's toggle when a client lacks it. The
triggers cycle a card's image through Focusable's `onButtonDown` with Steam's gamepad codes 7 and 8,
through the toolkit's `onSteamTriggers`, which stops a handled trigger from also scrolling the page.
All three were mapped from the installed client offline on 2026-09-27. The capsule and the checkbox
were then seen live in Big Picture on the reference Claw the same evening; the triggers have not had
a live pass. The page itself, like the artwork page and WSGM's settings page, is declared with the
toolkit's `registerSteamPage`, which owns its gate, its state and its whole frame: the stylesheets,
the offset below Steam's header, the loading or refusal state until the host publishes, the banner
for the host's notice or error and for a command the page sent that was refused, and Steam's tabs
with a footer action per tab. A WSGM page draws content only. Its collections, details and managed
lists are the toolkit's `ui-flows.ts` flows, its settings rows `renderSteamUiFields`, which draws a
refusal on the row that asked, and a modal follows the page's state through the context's
`useState`. A page's browse steps share one vocabulary with its host (`setTab`, `browse`, `more`,
`open`, `closeDetail`, `dismiss`), declared in C# with `SteamUiModuleBuilder.BrowseCommands`.

The toolkit's `showSteamFilePicker` is a folder and file picker drawn as a Steam modal, because
Steam has none a page can open. It asks the `steam-ui.file-picker` commands for the drives, the
user's folders and one folder's contents; they list names only, skip hidden and system entries, and
answer only while the host's Steam pages are enabled.

The library badge's surface also puts the library on a game's own page, as a stat after Last Played
and Play Time, drawn from the same card reading. That row is built inside mobx observer classes that
no claim can reach, so the stat is a transform on the toolkit's shared JSX-runtime claim. Download
sort registers its queue-header transform on the same claim, through the bridge's `elements` gate,
instead of wrapping `jsx` and `jsxs` itself, so it needs the bridge and keeps it up on its own.

The tab boot sync starts when the transport gate opens, with no timer of its own: in game mode that
is when the Big Picture window is up. Every tab sync first saves the card discovery and publishes
its badge reading, so Steam's tab readiness cannot prevent a newly connected card from being named.
Inside Steam it then waits, bounded, for `webpackChunksteamui`, `collectionStore`, `appStore` and
the `wsgmLibraryTabs` claim the bridge registers. The host allows 60 seconds overall through in-page
waits of at most 25 seconds, each with a 30-second transport deadline. A sync that did not place the
tabs waits for the gate's next ready edge. One worker runs it: a new request supersedes the pass in
flight, rapid requests collapse into one pass, and a desktop trip or the master switch going off
drops a pass and any request not yet started. The card watchers and the keep-awake poll read the
gate's own ready state rather than sampling the window, so they agree with the edge the sync waits
for. The sync also replaces the card reading the library badge and the Home carousel publish from,
which the session seeds at start so neither waits for a sync.

### WSGM's settings page in Steam

WSGM has a row of its own in Big Picture's main menu, the left flyout with Home, Library, Store and
Power. It is called WSGM, sits just above Power, and opens WSGM's settings page. The page is laid
out like Steam's own Settings, with a sidebar of pages, and B leaves it the way it leaves Settings.

#### What is on it

A limited set of WSGM's global settings, every one of which configures WSGM itself:

| Page              | Settings                                                                                                                                                                                                                                                                     | Takes effect                                                                                                           |
| ----------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------- |
| Steam integration | the CEF master switch; library tabs, the SD-card library manager, SD formatting, formatting from Steam's storage page, the Home carousel and its uninstalled games; the Wi-Fi indicator, the native Quick Access bridge, keep awake during downloads, download queue sorting | at once, through the shell's config reload                                                                             |
| Startup           | start WSGM at sign-in; start in game or desktop mode                                                                                                                                                                                                                         | at the next start; boot.json is rewritten with the setting                                                             |
| Steam Input       | blocking Steam Input while WSGM's panels are open; Steam Input management, with the shim's state                                                                                                                                                                             | the lease at the next panel; management at once, with the same elevation and pending-update behaviour as WSGM Settings |
| Plugins           | each installed common plugin's on/off switch and, while it runs, its declared settings                                                                                                                                                                                       | as in WSGM Settings and Quick Access                                                                                   |

Turning the CEF master switch off asks first, in Steam's own destructive confirm: it removes this
page and every WSGM feature in Steam, which come back only from WSGM's overlay or WSGM Settings.
Turning the native Quick Access bridge off asks too, but the page stays: WSGM's pages follow CEF
itself, not the bridge. A plugin's secret is never sent to Steam. Its row says whether one is set,
takes a new one, and clears it when emptied. Two instances of one plugin are named by instance, and
plugin settings come only from the currently admitted common instance, never a declaration a removed
instance left in configuration. Built-in handheld controls use their native descriptors.

Windows and other external state are not here, as they are not in WSGM Settings; they are on the
overlay and in Quick Access. Artwork credentials and the Game Library defaults stay in WSGM
Settings.

#### How a change is saved

Each change is one field, written through the config store's read-modify-write path, so nothing else
in the file is rewritten. The shell's config reload then applies it exactly as a save from WSGM
Settings would, and the page shows the new value straight away rather than after the reload. The
start settings rewrite boot.json in the same transaction, and Steam Input management reconciles the
shim after the save and outside the lock, through the helper Settings uses.

WSGM Settings saves by writing its whole snapshot back. The fields this page writes are the
exception: a Settings window keeps whatever is saved for any of them it did not change itself, so a
change made in Steam while it was open survives its next save.

#### What is drawn with what

Everything is Steam's own UI, found by fingerprints checked against the live client:

- The menu row is Valve's own route entry, taken from the entries the menu renders. It is active on
  the page, and selecting it navigates with Valve's own action.
- The page is the toolkit's settings renderer: the routed sidebar Steam's Settings is built on, its
  settings sections, toggle, dropdown, slider, text and value fields, small buttons, and the generic
  confirm modal.
- WSGM's mark and the sidebar icons are single-colour glyphs drawn the way Valve draws its own.

- The pages are WSGM Settings' sections in the same order, and their rows apply when they change. An
  editor that needs the desktop window (startup apps, display layouts, the splash, the overlay
  widget table, shortcut recording, the log upload) is a note saying where it is. Artwork, nested
  under Steam in Settings, has its own entry after Steam because links land on it.
- The Artwork page holds the SteamGridDB key, a password field that only says whether a key is set,
  and the Screenscraper switch. The Game Library's "Fix match" and the artwork page's game search
  link to it (`/wsgm/settings/artwork`) when SteamGridDB has no key. Both fields are shared with
  WSGM Settings, so an open Settings window keeps a key entered here.

The reusable parts are in the toolkit, which documents each fingerprint in its reference: the
navigation panel surface and `settings.ts`. WSGM's side is `WsgmSteamSettingsService`, which decides
what is on the page and saves changes, `SteamWsgmSettingsSurface`, and the thin `wsgm-settings.ts`.

### Native Steam Settings

Display, Power, Audio and Controller extend Steam's existing Settings pages through
`SteamNativeSettingsSurface`. Native device, volume and controller rows stay in place. There is no
separate WSGM Graphics route. These pages follow the CEF switch independently of native Quick
Access.

`SteamNativeSettingsService` is the producer the Quick Access rows come from too: one build per read
offers both surfaces' rows, and a row both draw is one row with one command. Display and Power each
open with a scope card naming the edited profile, put WSGM's frequent controls above Steam's own
rows and keep the reset last. Display shows "Display and frame rate" (brightness, resolution,
refresh rate, variable refresh and the extended range, then the frame limit). Everything else is a
subpage under "More display settings", one row each with a summary: one per graphics driver from
`SteamGraphicsService` (its groups under their own titles, tagged with how many values the running
game's profile sets), Scaled resolutions and GPU driver updates. A subpage is a `SteamSettingsLevel`
on its sections; the toolkit draws its row and, while it is open, the subpage in place of the page
(Back or B returns). Adapter, display and category headings come from `GraphicsOverlayBridge`; a
publisher retracts its rows when it stops. Power shows "Performance" (the device preset in effect,
its plugged-in and battery assignments, Save as preset and the Windows power profile), "Power
limits" (TDP and AutoTDP) and "Screen and sleep" (screen-off, standby and hibernate timeouts, one
row each with an On battery and a Plugged in dropdown, and the desktop power-button press). Saved
presets, Processor (CPU boost and core placement) and each device section are subpages under "More
power settings". Audio uses `NativeQamAudioFormatService` for the active endpoint's channels,
default format and spatial sound. Controller projects the device's lighting capabilities, with
explicit commits for persistent color changes. A zone color row shows its swatch and Edit button
without hex text; the swatch's accessible name carries the value. Effect and other choice names are
the display labels LibHandheld declares ("Solid", "Full speed"), the same ones the Overlay's
dropdowns show, while the published and saved values stay the ids.

Profile-aware controls name the currently edited layer and use the same profile toggle and reset
owner as Quick Access. Published rows carry supported choices, bounds, readback and unavailable
reasons; writes are checked again against current capability state. The host's capability, profile,
audio and GPU subscriptions update both surfaces. A host-owned two-second timer queues the same
publication pump for external Windows changes; it creates no separate control backend. Display
signals invalidate the shared resolution discovery cache. Audio and profile row identities reject
commands from an endpoint or editing scope that has since been replaced.

Each native page retains a reactive host slot while it has no capabilities, so a controller's
lighting can appear on an already open page. Steam's page content and the slot sit inside one
toolkit wrapper that is the page's scrolling `DialogBody`. Steam's own page body scrolls by itself
in the desktop client, so slot sections beside it used to squeeze the native rows into a small
scroller at the top of the page; Big Picture never scrolled that body and was unaffected. Power's
sidebar visibility changes refresh the native root through the known SharedJSContext and popup
documents, with the original hook order.

- A toggle, a range with bounds and a choice are Steam's toggle, slider and dropdown. A value the
  page cannot edit is a value field, and an action is a button.
- A GPU row that applies later says so under its label: "Applies when a game next starts" or
  "Applies after restart".
- A GPU row the running game overrides leads its description with "Game override", the accent label
  WSGM's layout publishes, in Steam's accent blue, as the Quick Access rows do. There is no Use
  global control on Steam's surfaces; Steam's Reset button returns the game to Global, and the
  overlay keeps its own Use global. A Global-only row is never marked.
- An unavailable row is disabled and its line says why. A GPU publisher that is not ready puts its
  status before its controls.
- Variable refresh is a normal row here; Valve's Performance row stays where it was.

A GPU change is sent as `set` with a Settings row key qualified by the editing scope. The native
projection delegates the underlying `<pluginId>/<capabilityId>#<instanceId>` key and primitive value
to `SteamGraphicsService`. It checks the value against the row as published now, a range against its
bounds and step and a choice against its values, and hands it to `GpuCoordinator.ExecuteAsync` as
the user's write, which saves it by the row's profile scope exactly as the overlay does. A refused
or uncertain write is reported back and never retried; the page drops that row's draft, shows the
published value again and puts the reason in the row's description. Drafts in other rows, including
text still being typed, are kept.

Native-page discovery was checked against the installed Steam bundle. Rendering, navigation,
hotplug, cross-surface writes and Stable/Beta behavior still require the maintainer's live pass.

#### Rumble calibration

The Rumble subpage of Steam's Controller settings stores overall strength (0–100%), minimum feelable
pulse drive (0–100%) and minimum pulse duration (0–500 ms) in the per-user
`AppConfig.RumbleCalibration`. Edits save through ConfigStore and apply to the existing controller
output router immediately and on reload. The device's `HapticCapabilities.MinimumStartIntensity` and
`MinimumPulse` remain actuator limits, separate from the user's perception settings.

Overall strength scales the requested channels before bounded-pulse flooring; zero stays silent. A
nonzero bounded event uses the larger device/user floor and minimum duration. Continuous rumble is
scaled without a floor or duration extension. Unsupported channels stay unsupported. Calibration
changes no raw device protocol and adds no allocation or logging at feedback cadence.

Test pulse drives the selected minimum directly, honoring the device minimum without applying gain.
Preview sends a 25% reference event through the full calibration. Both are limited to 500 ms and use
the router's existing serialized sink and timed stop. Repeated requests cannot extend a preview;
game feedback is withheld while it runs. Stop, leaving Controller settings, CEF replacement,
integration shutdown, controller detach and ownership cleanup retract preview output. Preview is
available only when WSGM owns a managed controller's published motor output; preferences remain
editable without hardware. Physical feel and motor-stop acceptance still require that device.

### Steam themes

CSSLoader-compatible themes, browsed from DeckThemes, installed into WSGM's own folder and put into
every Big Picture window. `Core\Themes\` mirrors CSS Loader b1bc683 rule for rule: the manifest and
its refusals (`ThemeManifest`), the tab aliases (`ThemeTargets`), the class translations and the two
selector rewrites (`ThemeClassMappings`), a theme's blocks, patches and components (`ThemeInject`,
`ThemePatch`, `ThemePatchComponent`, `InstalledTheme`), and the loader with the cascade order,
dependency semantics and profiles (`ThemeLoader`). `ThemeStoreClient` asks the same feed with the
same query CSS Loader sends, `ThemeInstaller` unpacks a package over the folder and fetches the
dependencies it lacks, however deep the chain, fetching each store id once, and `ThemePaths` links
Steam's `steamui\themes_custom` to the folder so a theme's images resolve, as CSS Loader links its
own.

Theme-folder promotion uses a source-generated update journal with no size or theme-name count cap,
since recovery must read back whatever the install wrote. Invalid or unreadable recovery is reported
as one pending-recovery load error and does not stop session startup. Failed unpack recovery keeps
the journal and reports a `ThemeStoreException`. Theme and movie work slots always clear their busy
state in `finally`; unexpected failures become page errors so another operation remains available.

Where CSS Loader opens a debugger session per Steam window and appends a `<style>` per block, WSGM
publishes the whole cascade through the toolkit's `SteamThemeStyleSurface`; its gate reaches every
window's document from SharedJSContext, through Steam's popup manager and through the React portals
Steam draws the other windows with, and keeps each head in step, including a window Steam opens
later. On Windows the Big Picture window is named `SP BPM_uid<n>` with a localized title and a URL
without CSS Loader's markers, so `ThemeTargets` names Big Picture by that window name beside CSS
Loader's own entries, and the gate tries a title pattern against the window's name too; the evidence
is in [steam-cef.md](steam-cef.md#where-the-windows-are). The cascade follows `Themes.Enabled`: off,
the patch is retracted and every owned node leaves every window.

| Surface                     | What                                                                                                                                                                  |
| --------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Quick Access Extensions tab | a collapsible Themes section: Browse and Manage actions opening the page, Update all, Refresh, the profile, and one switch per theme with its patches nested under it |
| `/wsgm/themes` page         | Browse (the store's cards, one theme's screenshots and Install), Installed (the same rows as the section, with Update, Hide and Delete), Profiles, Settings           |
| Overlay, Tools › CSS Loader | the shared service with a separate browse/detail context, native galleries, editors, profiles and settings                                                            |

Which themes are on and what their patches are set to live beside each theme in CSS Loader's own
`config_USER.json`, so a themes folder copied from a Deck keeps its state. WSGM's own settings are
`Themes.Enabled`, `Themes.TranslationsBranch` (auto, stable or beta; auto follows Steam's
`package\beta`) and `Themes.HiddenThemes`, the names kept off the Quick Access section. The
translation table is fetched once per run, retried every minute until it succeeds, and kept in the
folder as `css_translations.json`; the update check asks `/themes/ids` after every load. Every Quick
Access section starts folded, this one and each theme's patches under its switch included; the ones
the user opened are kept in `quick-access-folds.json`.

Starring and submissions need a DeckThemes account and are not offered. The class-name table is the
one part of the feature someone else keeps current: without it a theme still loads and names classes
the client no longer has.

### Boot animation

Boot movies from SteamDeckRepo, the repository Animation Changer browses, kept in WSGM's own library
and played by Steam through its override route. The mechanism is Steam's, not a surface of WSGM's:
the client serves `config\uioverrides` at `/uioverrides/…` and HEAD-requests the override of its
startup movie before falling back to its own copy (the `steamui` bundle's overrideable-resource
hook, live on 2026-09-28). Everywhere but SteamOS the movie it asks for is
`/movies/bigpicture_startup.webm`, which `Core\Animations\AnimationOverrides` records with that
evidence.

Only the boot movie is offered. Steam's suspend movies are overridable the same way, but they play
only in Steam's own suspend flow. The Claw 8's power button delivers one press edge and no release
(#116), so nothing drove that flow when the offer was decided. The power button's Steam suspend
choice now runs it on a model whose button WSGM can read (see
[power and display](power-and-display.md#steams-suspend-flow-and-power-menu)); offering the suspend
movies is a separate decision.

`Core\Animations\` keeps content and choice apart, as Animation Changer does: `AnimationLibrary`
holds the downloads under `downloads\{id}.webm` with their listings in `downloads.json`, and any
`.webm` the user brought under `custom\`; `AnimationsConfig` names one library id, or empty for
Steam's own movie, plus the shuffle; `AnimationOverrides` copies the chosen movie to the file the
client asks for and removes it for Steam's own, leaving alone the copy it left last (the same size
and write time); `AnimationShuffle` picks anew from the library; and `AnimationRepoClient` reads
`/api/posts/all`, keeps the `boot_video` posts and streams `/post/download/{id}` to a staging file
the library then adopts, both bounded, so no movie is held in memory or copied under the service's
lock. A copy rather than Animation Changer's symlink: a symbolic link needs a privilege an ordinary
user lacks, and the movies are a few megabytes.

WSGM removes only an override it wrote. A `.wsgm` marker beside the override records the size and
write time of WSGM's copy, and a file that does not match it belongs to someone else. Choosing a
movie sets such a file aside as `.wsgm-original`, and returning to Steam's own puts it back, so a
movie placed by hand or by another tool is never deleted, not even by the empty default choice at
WSGM's start.

`Shell\Animations\AnimationService` is the one owner. It starts before Steam, reads the library,
shuffles when `ShuffleOnStart` is on, and writes the override, so what Steam reads at its start is
the choice already made. A choice made while Steam runs is written at once but shows at the next
Steam start, because the client caches its override lookup for the life of the document; the state,
the section and the overlay say so until Steam next starts, which the Steam monitor reports in
desktop mode as well as in game mode. A change made while Steam is not running needs no restart and
says none. The copy runs outside the service's lock, serialized by its own, so the overlay never
waits on it. A choice that cannot be saved is refused, as the themes refuse one: the previous choice
stays, in memory and in Steam's override. A movie of the user's own is imported and previewed
whatever its size; only a repository download keeps its 64 MB bound.

Steam's own Startup Movie choice on Settings > Customization (a Points Shop or local movie, or its
shuffle) replaces whatever the override lookup answered. While one of WSGM's movies is chosen, the
service therefore sets that choice aside through the toolkit's `SteamStartupMovie`, which writes
`startup_movie_id`, `startup_movie_local_path` and `startup_movie_shuffle` through the settings
store's own setter, as the Customization page does. It runs once Big Picture is ready, at WSGM's
start, at each Steam start and with each choice, and keeps what Steam held in
`Animations.SteamSetAside`. Choosing Steam's own gives it back, unless the user picked something in
Steam since, which then stays. Steam has already played its startup movie by then, so a choice set
aside shows at the next Steam start like any other change. WSGM also gives it back as it closes when
none of its movies is chosen, and at an uninstall whatever is chosen, in one attempt before the
Steam UI is retracted; one it cannot give back stays recorded for the next start.

Uninstall puts Steam's folder back with `--restore-steam-content`: WSGM's override and its marker go
and the movie set aside as `.wsgm-original` returns, and `steamui\themes_custom` is removed when it
is WSGM's link to its themes folder. A real folder or a link elsewhere is not WSGM's and stays. When
Steam's own choice is still set aside then, setup tells the user to choose it again.

SteamDeckRepo lists thousands of boot movies (7,665 on 2026-09-28), and a card for each stalled
Steam's renderer, so the Browse tab publishes and draws them a page of 48 at a time with Load More,
keeping the sorted and searched order until the list, the sort or the search changes. The repository
sends likes and downloads as strings of digits, which are read as numbers.

The service publishes the Browse tab's sorts and the stock choice's name with its state, and the
Quick Access section sends the boot choice back by library id with the names as its labels, so two
movies of the same name stay two choices. The section is one `IExtensionsTabSection`, as the themes
are.

| Surface                         | What                                                                                                                                                                              |
| ------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Quick Access Extensions tab     | a Boot animation section: Browse and Library actions opening the page, Shuffle, the boot movie chosen from the library, and shuffle-on-start                                      |
| `/wsgm/animations` page         | Browse (the repository's cards, sorted and searched on the page's behalf, one movie's preview and Download), Library (the choice, the cards, Add a video file, Shuffle), Settings |
| Overlay, Tools › Video Switcher | the shared service with a separate browse/detail context, native catalog/library galleries, local WebM import, playback and settings                                              |

### Customization hub

Steam's Settings > Customization page is where Big Picture's look and sound are chosen. The
`wsgmCustomization` gate (`Core\SteamUiAssets\Source\customization.ts`, declared by
`Shell\Themes\SteamCustomizationSurface`) adds three native sections in front of Valve's Startup
Movie section: Themes, UI sounds and Boot animation, each ending with a row that opens its own page.
Valve's Startup Movie and Screensaver sections are folded behind one row each ("Steam startup
movies", "Screensaver"), which opens the Valve section alone with Back; the Screensaver section
keeps what the toolkit's `SteamScreensaverSurface` adds to it. Valve's LED and Advanced sections
render as Steam draws them.

The gate is a `defineGate` gate whose hub is a Settings section of the toolkit's
(`registerSteamSettingsSection`), the same mechanism the screensaver gate's rows use: one transform
on the shared `useMemo` claim wraps the route table's `Settings.Customization()` page once for every
section, so the two never wrap each other and compose in either registration order. The gate's find
resolves Steam's settings fields and that route, so its probe answers the question its install asks.
The hub is inserted once, keyed, in front of the child whose source names
`#Settings_Customization_StartupVideo`, or last on a client without it, and says so in its status.
Removal detaches the section, the last section hands the claim back, and an open page re-renders
without the hub; a CEF reload installs it again over the new document, so a reload or reconnect
never leaves two hubs or a stranded one.

The hub has no state or command of its own. Each section subscribes to the publication its page
already receives (`wsgm.themes`, `wsgm.sounds`, `wsgm.animations`) and sends that page's commands,
so `ThemeService`, `SoundPackService` and `AnimationService` remain the only authority for install,
apply, update and reset. Its rows are drawn with `renderSteamUiFields`, so a refused change shows on
its row. A session without one of those services shows no section for it.

| Section        | Inline                                                                                     | Manage row                                                                |
| -------------- | ------------------------------------------------------------------------------------------ | ------------------------------------------------------------------------- |
| Themes         | Use themes (off is Steam's own look; themes stay installed), the profile, Update All       | `/wsgm/themes`, Installed or Browse; how many are on, and pending updates |
| UI sounds      | The sound pack, Steam default first, with the service's compatibility and integration text | `/wsgm/sounds`; how many packs are installed                              |
| Boot animation | The boot movie, Steam's own first, and the restart note                                    | `/wsgm/animations`, Library or Browse; how many movies the library holds  |

Each theme is switched on the Themes page. Steam's own Startup Movie section stays behind its row:
its Points Shop and local movies, shuffle and resume options are Valve's. While a WSGM movie is
chosen, the hub says it plays in place of Steam's Startup Movie, as `AnimationService` already does.
The Overlay keeps the same three capabilities on Tools › CSS Loader, Sounds and Video Switcher over
the same services. `eng/check-customization-hub.mjs` exercises the emitted gate against an inert
fixture, beside the screensaver gate in both orders.

### SD Card Manager and Library Tab Manager

The overlay's card manager and tab builder are also Quick Access tools, so Game Mode storage and
library management does not need the overlay. Both are projections of one session-owned
`Shell\Library\LibraryManagerService`: it reads `SdCardLibraryCatalog`'s card model, custom tabs and
strip order into two states, answers every operation of both surfaces through the catalog's one
rename, tab, hide and forget paths and its own save and order paths, and rereads after each of its
own writes. Every library-tab sync runs through it too (the boot sync, the card ACF watcher, the
background sync after a write and a push's fallback), so a sync's merged drive scan becomes its next
reading without another scan, and its stop and completion join them at shutdown. A change made in
Steam therefore redraws the overlay's list, a card inserted or ejected refreshes Steam's page
through the same sync the card monitor already runs, and nothing in CEF holds card identity, naming,
tab construction or configuration writes of its own.

Each card carries the capacity and free space read when it was last mounted
(`CardLibraryConfig.CapacityBytes`, `FreeBytes`, refreshed by every drive scan), so a disconnected
card still shows how full it was. The service's `Busy`, `Error` and `Notice` are the pending and
refusal state both surfaces draw; a refused rename (an unmounted card) is the failure, a partial one
(a label Steam or Windows did not take) is the notice.

| Surface                       | What                                                                                                                                                                                                                                                                       |
| ----------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Quick Access Extensions tab   | an SD Card Manager row (tracked and connected counts) and a Library Tab Manager row (custom, card and hidden Steam tab counts), each with one action opening its page; a row is absent while its switch is off                                                             |
| `/wsgm/cards` page            | the card list with connected state, games and space meter; one card's status, space, Steam tab and Hidden switches, Rename (Steam's text prompt), its games, and Forget behind Steam's confirm modal; Rescan; Back walks the levels up and returns to the card it left     |
| `/wsgm/library-tabs` page     | the custom tabs, New tab, the strip order with Move up/down and Hide/Show per Steam tab; a tab's editor with name, match mode, categories and filters; every filter type's parameters, NOT, groups; tag, collection and game pickers read from Steam with search and pages |
| Overlay, Tools › Card Manager | the same list, editor, games and forget confirmation over the same service, redrawn in place on a change from Steam or a card insertion                                                                                                                                    |
| Overlay, Tools › Library Tabs | the same builder and order editor over the same service; moves are applied at once and written in press order                                                                                                                                                              |

The pages follow the overlay's switches: `Cef.CardManager` for the cards, `Cef.LibraryTabs` for the
tabs, both under `Cef.Enabled`. A switch turned off retracts the page's publication and its
Extensions row at the next publication, so the tab never offers a manager that cannot operate. The
tab editor edits a draft of one tab in the page and sends the whole tab back as `saveTab`; the
service validates it (a name, at least one complete filter, including the title pattern its
evaluator can run), places a new tab after the last and stores it through
`LibraryTabManager.SaveCustomTabAsync`. Moves and native-tab hiding go through
`LibraryTabOrderWriter`, which saves the newest pressed order through
`LibraryTabManager.SaveTabOrderAsync` once the presses pause and then shows it in Steam; the service
keeps the pressed-to order while the writer runs so a refresh in between cannot put an older order
back.

### Artwork sources

`Core\Artwork\` owns the complete artwork feature. Its `ArtworkSearch` asks every ready provider at
once rather than falling back in order. Fallback would let a slow or empty primary hide a good
secondary result, and the point of a second source is that one failing does not remove the other's
answers, which only holds if the others were asked. Declaration order then decides ties, so
SteamGridDB still leads.

The picker must keep two states apart, which is why the provider contract carries readiness at all:
a source that was never asked and a source that was asked and had nothing both produce an empty
grid. Every refusal is named on screen, a rate limit, a missing credential, a provider switched off,
so an empty result never silently reads as "this game has no artwork". A title search answers the
same way: `ArtworkSearch.SearchGamesAsync` returns every provider's outcome with the matches
(`ArtworkGameSearch`), and the game search on the artwork page and the Game Library's "Fix match"
show, per provider, that it needs a key, is off, did not answer, or knows no game by that name. Both
searches run after their command has answered, because a provider can take longer than the bridge
waits.

The providers differ in exactly the ways that shaped the contract. SteamGridDB takes a free personal
key and can be addressed by Steam app id, and without that key it is not ready. Screenscraper issues
developer credentials per application, and WSGM ships a registered pair, so it is on by default and
readiness is only WSGM's own switch on Settings' Steam page. It indexes emulated systems by ROM, so
a Steam app id means nothing to it and it answers only title searches. Its media vocabulary
(`box-2D`, `wheel`, `fanart`, `screenmarquee`) does not line up one-to-one with Steam's slots, so
that mapping and its world-region-first preference live inside the provider. Its documented quota
failures are distinct: HTTP 429 is the thread or minute quota, 430 the daily scrape quota, 431 a
day's worth of lookups for titles it does not hold.

All three are counted against the account an `ssid` names, or against the requesting IP when there
is none, never against the shipped developer pair, which carries no allowance of its own. A user can
therefore only spend their own budget, which is also why the debug mode offers `forceip`. 431 is the
one that binds in practice: a ROM database asked about a Steam library misses most of the time, and
misses count. Nothing walks the library in the background. The provider is reached only from an
artwork page the user opened, and every quota message names the free personal account that raises
the limit and the thread count.

The pair lives XOR-folded in `Core\Artwork\ScreenscraperCredentials.cs` with its key alongside. That
is obfuscation against string scans, not secrecy, and deliberately not a build secret: a public
installer yields the credentials to anyone who unpacks it either way, so injecting them at build
time would only cost local developer builds the feature. It is WSGM's own application identity
rather than a user setting, and Settings does not offer to replace it. The only Screenscraper
credential a user supplies is the free personal account that raises their quota. The developer debug
password is not shipped at all: it is read from `WSGM_SCREENSCRAPER_DEBUG` and compiled out of
Release.

Applying is provider-independent: one toolkit `SetCustomArtworkForApp` call, whichever source
supplied the bytes. Provider settings, search state, the page renderer, local files, logo placement
and manage/reset behavior all live in `Core\Artwork\` and `Shell\Artwork\`, on the host-owned page
route.

## 9. Configuration

| Key                                                  | Default | Meaning                                                                                         |
| ---------------------------------------------------- | ------- | ----------------------------------------------------------------------------------------------- |
| `Cef.Enabled`                                        | true    | Master switch. Off means the flag is never written and nothing is injected.                     |
| `Cef.NativeQuickAccess`                              | true    | The native QAM surfaces through the session host.                                               |
| `Cef.WifiIndicator`                                  | true    | The header Wi-Fi indicator through the network gate.                                            |
| `Cef.DownloadQueueSort`                              | true    | The download sort patch.                                                                        |
| `Cef.LibraryTabs`, `Cef.CardManager`, `Cef.SdFormat` | true    | Tabs and order; card tabs, badge and relabel; format plus register.                             |
| `Cef.ConnectedLibraryCarousel`                       | true    | Home's carousel lists the games on the attached libraries.                                      |
| `Cef.CarouselShowUninstalled`                        | false   | That carousel also lists owned games that are not installed, greyed.                            |
| `Cef.DownloadKeepAwake`                              | true    | Wake lock while a download is polled.                                                           |
| `SteamAutoRelaunch`                                  | false   | Relaunch Big Picture 10 s after Steam exits.                                                    |
| `SteamLaunchUnelevated`                              | false   | De-elevated Steam launch through the scheduled task.                                            |
| `Themes.Enabled`                                     | true    | Enabled themes are installed into Steam's windows.                                              |
| `Themes.TranslationsBranch`                          | auto    | Which DeckThemes class-translation table is fetched: auto, stable or beta.                      |
| `Themes.HiddenThemes`                                | []      | Theme names kept off the Quick Access Themes section.                                           |
| `Animations.Boot`                                    | ""      | The library id Big Picture starts with, empty for Steam's own movie.                            |
| `Animations.ShuffleOnStart`                          | false   | The boot movie is picked anew from the library each time WSGM starts.                           |
| `Animations.BootVolume`                              | 100     | The boot movie's volume in percent of its file's, set as the Opus gain of the copy Steam plays. |
| `Animations.SteamSetAside`                           | null    | Steam's own Startup Movie choice, kept while one of WSGM's movies plays.                        |
| `LeftEdgeSteamMenu`, `RightEdgeSteamQuickAccess`     | true    | Edge swipes send Ctrl+1 and Ctrl+2.                                                             |

Glyph delivery requires `Cef.Enabled`, Device Integration on and a resolved device profile. Native
Artwork provider credentials live in `AppConfig.Artwork` and are edited on Settings' Steam page, as
does the browser's tab layout: which tabs are offered, their order, and which one opens first.
`ArtworkRules.Normalize` repairs a stored order that is not a permutation of the tabs that exist,
and falls the default back to the first tab still shown.

## 10. Logging

The session keeps diagnostic subscriptions for SharedJSContext and MainWindow on the existing
transport, behind the same CEF master/readiness gate. Console warnings, errors, uncaught exceptions
and browser log entries appear in `wsgm.log` as `Steam CEF <role> <type>`. Informational console
output uses the existing Verbose logging setting. Available stacks and bounded rejected-object
properties are included, so a plain `{ result: 2, message: "CVRPathHelpers not found" }` does not
disappear behind `#<Object>`. Repeated identical messages use the normal change-aware suppression.

| Area                                     | Keys and lines                                                                                                                                                                                                                                                                            |
| ---------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Gate and lifecycle                       | `steam-ui-transport-gate`, `Steam CEF remote-debugging enabled`, `Steam launch integrity`, `Steam exited.`, `Steam started.`, `Starting Steam Big Picture.`, `Steam UI retraction for the Big Picture request ran out of time`, `Steam CEF integration disabled — injected UI retracted.` |
| Toolkit (`Core\Steam\WsgmSteamUiLog.cs`) | `steam.ui.discovery`, `steam.ui.patch.<id>`, `steam.ui.bridge.rejected`, `steam.ui.request.<patch>.<command>`, `steam.ui.response.<patch>.<command>`, `steam.ui.publication.<patch>`                                                                                                      |
| Host                                     | `steam.ui.glyphs`, `steam.ui.append.<id>`, `steam.ui.append.error.<id>`, `Steam UI patch synchronization failed`                                                                                                                                                                          |
| QAM                                      | `native-qam-echo-<Kind>`, `Native QAM performance delta refused`, `Native QAM power limit released to the device ceiling`, `Native QAM audio: …`, `Bluetooth: …`, `Native QAM resolution refused`, `display.backlight`                                                                    |
| Library                                  | `Library tabs injected`, `Library tabs (boot)`, `steam.home.layout`, `steam.home.carousel`, `Library badge: initial reading failed`, `Steam current app <id> (<signal>)`, `Steam library added to the live client.`                                                                       |
| Themes                                   | `Themes: … themes read from …`, `Themes: <link status>`, `themes.translations`, `theme.inject.<id>`, `Themes: unpacking …`, `Themes: the update check could not reach the store`                                                                                                          |
| Animations                               | `Animations: … in the library, boot …, override written`, `animations.repository`, `Animations: Downloaded …`                                                                                                                                                                             |

The Screensaver settings rows log `steam.screensaver` once per change of Steam's reported timeouts,
and each raise or refused raise of a display timeout on its own line.

## 11. Tooling

`tools\WsgmLibTest` attaches to the same debug port and requires Steam started with the flag. It
runs no WSGM code and touches no configuration. The scripts share target lookup and evaluation
through `cdp.mjs`.

| Script                                                                      | Purpose                                                                                                                          | Safety                                                                                                                                                   |
| --------------------------------------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `run-file.mjs <file.js> [--target <title>]`                                 | evaluate a file in SharedJSContext or the named target, 20 s                                                                     | as safe as the file                                                                                                                                      |
| `run-file-target.mjs <title> <file.js>`                                     | the same as `run-file.mjs --target <title>`                                                                                      | as safe as the file                                                                                                                                      |
| `qam-harness.mjs status\|install\|publish <json>\|remove\|screenshot [png]` | plays host for the shipped asset: injects, installs the fixture's declared gates and row kinds, publishes fixture state, removes | attended only; every non-screenshot command adds a runtime binding, `install` and `publish` mutate the client, and `remove` does not remove that binding |
| `cdp-eval.mjs raw\|add\|remove\|list`                                       | install-folder operations                                                                                                        | `add` and `remove` mutate                                                                                                                                |
| `run-prod-sort.mjs [enable\|disable\|status]`                               | drives the download-sort gate through the bridge WSGM installed                                                                  | `enable` and `disable` mutate                                                                                                                            |
| `art-test.mjs`                                                              | SteamGridDB apply                                                                                                                | mutating, needs `SGDB_KEY`                                                                                                                               |
| `capture-steam-window.ps1 -OutputPath <png>`                                | saves a PNG of the Big Picture window; reads nothing from CEF                                                                    | attended; restores and focuses the Big Picture window                                                                                                    |

The project installs `chrome-devtools-mcp` with `npm ci`. Both Claude's `.mcp.json` and Codex's
`.codex/config.toml` start `node eng/steam-cef-mcp.mjs` from the checkout. The shared launcher uses
the pinned local package, attaches to Steam's existing loopback endpoint, disables usage statistics
and CrUX lookups, and roots relative screenshot paths in this checkout. It never starts a browser.
The launcher prevents all three pinned startup waits, including the bundled DevTools frontend's
separate connection, from pausing newly created Steam popup targets before their JavaScript context
starts. A scoped Node loader applies the policy in memory and rejects an unexpected dependency
layout; it never rewrites node_modules. On Steam's older CEF this startup wait can freeze the UI.
This connection safeguard does not waive the log-confirmed startup preflight or authorize explicit
debugger pauses. Reconnect an existing MCP server after changing its launcher. Open agent sessions
need to reconnect their MCP server after configuration changes. Listing targets and bounded
read-only evaluation are observation, and `close_page` closes Steam's real window. The raw helpers
do not all prove that port 8080 belongs to Steam, and `run-file*.mjs` does not turn JavaScript
`exceptionDetails` into a failing exit code. Verify the listener owner and loopback websocket target
only after the log-confirmed startup preflight below; inspect output rather than trusting exit zero,
and do not treat `qam-harness.mjs status` as pure observation. Neither the harness nor the MCP
relaxes the fingerprint rule.

`node eng\check-steam-fingerprints.mjs` answers whether a Steam update moved a fingerprint without
attaching to Steam. It reads every token conjunction out of the shipped asset, including those a
local helper forwards to the resolver, which it reads at the helper's call sites. It parses the
scripts a client can load into their module factories without executing them: the entry scripts
`steamui/index.html` names and every chunk their webpack runtime maps to a file. Steam leaves
earlier builds' chunks in `steamui`, so the other files there are ignored. It prints each
conjunction's match count and where it is used, and exits non-zero when one matches no module or
several. A unique match on disk proves uniqueness in that bundle, not that its factory is already
registered or initialized in the current live context. It says nothing about export shapes either,
which `uniqueFunction` and `exported` resolve in the page.

Steam's Vite client has no module registry, and every update renames its chunks and minified
identifiers. WSGM therefore ships no list of known builds: it finds its bindings in the bundle that
is installed. `Core\SteamUiAssets\Esm\derive-bindings.mjs` looks them up by names Valve's authors
typed and answers with a plan: source ranges for the bindings, and the chunks they are in. The
bridge host runs it in a worker of Steam's page (`SteamEsmDeriver.js`, the script with its parser),
which adds each chunk's SHA-256. The bridge checks those hashes, reads only the named bindings from
modules that are already loaded and saves the plan as `steam-ui-bindings.json` in WSGM's user data.
The next start uses the saved plan; a Steam update or a new deriver does not match it and is read
again. Reading took 7.7 s in the background on the Atlas 8 on 2026-12-31, and the bridge's retries
collect the result.

Until 3.3.4 WSGM shipped one plan per known build instead, so each Steam update switched every
module-dependent surface off until the next release. The December 2026 updates changed nothing WSGM
looks for: the script from 30 November finds everything it looked for in all of them.

Each binding group is its own section. One that Valve really changed is named in the log line
`Prepared N Steam ESM binding(s)`, and only the features that use it end Incompatible. When adding a
section, keep it independent of the others and look for authored names, never minified ones.
`eng/steam-esm-bindings.test.mjs` renames every chunk of a real client and removes single names to
check both properties. The checker derives the plan the same way and requires every lookup in the
asset to match one group. `node eng\build-steam-esm-bindings.mjs <client>` prints a client's plan.

### Checking both Steam channels

WSGM supports Steam's Stable and Beta clients ([decision](decisions.md#steam)). One machine has one
client installed, so the other channel is checked from a snapshot of its files under
`artifacts\steam-channel-<yyyymmdd>\<stable|beta>`: the client's whole `steamui` folder beside the
`package` files that say which build it is (`package\beta` on the Beta, and the channel's
`steam_client_*win64.manifest` and `.installed`). The check takes a Steam directory or such a
snapshot, or a snapshot extracted from Valve's package with one `active-source\<version>` folder
(the 20261012 snapshots), and checks each client on its own: every fingerprint must match exactly
one module in each.

1. Before switching Steam to the other branch, once the current client has finished updating,
   snapshot it: copy `<Steam>\steamui` and the channel's `package` files above into a new
   `artifacts\steam-channel-<today>\<stable|beta>`. Never copy a half-updated client: wait until
   `package\beta` and the steamui timestamps show the finished install.
2. Check the installed client and the newest snapshot of the other channel with one command:

   ```
   node eng\check-steam-fingerprints.mjs --other-channel
   ```

   Name clients to check others, for example
   `node eng\check-steam-fingerprints.mjs artifacts\steam-channel-20261101\beta`. Each client ends
   with an `identity` line: its channel, client version and sp.js content hash, and whether it is in
   the checked-builds list.

3. Fix every `MISSING` or `AMBIGUOUS` fingerprint until both clients pass, keeping each fingerprint
   strict and literal. Then record them:

   ```
   node eng\check-steam-fingerprints.mjs --other-channel --record
   ```

   `--record` adds each passing client to `src\WSGM\Core\Steam\steam-client-builds.json` and leaves
   out one with a failure. Commit the list with the fix.

4. After an authorized `eng\dev-deploy.ps1`, once Steam and Big Picture have fully started, run
   `node eng\check-steam-patch-health.mjs`. It reads only the newest shell session of `wsgm.log`,
   never CEF, and fails on any Steam UI patch that did not end Verified (or Disabled, by its setting
   or because Big Picture is closed), and on retry exhaustion. `--wait <seconds>` re-reads the log
   while patches still retry. The Big Picture-only `steam-ui.pages` and `steam-ui.home-carousel` end
   Disabled while Big Picture is closed, which passes; run it once more with Big Picture up to see
   them Verified. Repeat it on the other branch when that branch is the one installed. If WSGM
   stayed running through the Steam restart, pass the Steam process start time in local time with
   `--since "YYYY-MM-DD HH:mm:ss"`. Earlier results establish the inventory only.

`eng\verify.ps1` runs step 2 and prints a loud SKIPPED when no Steam client is installed; that is
not a pass. Any failure on either channel is a defect for the task that found it, never an unrelated
or pre-existing result.

Checked so far (2026-12-31):

| Channel | Client version | sp.js contenthash      | Result                                                                                               |
| ------- | -------------- | ---------------------- | ---------------------------------------------------------------------------------------------------- |
| Stable  | 1797911173     | none (ESM)             | ESM entry `BTXo0Y_t`: all 57 binding groups validate against the installed client on 2026-12-24      |
| Beta    | 1798075442     | none (ESM)             | ESM entry `1Pmc5vJJ`: all 57 binding groups are found in Valve's current UI package on 2026-12-31    |
| Stable  | 1797451042     | none (ESM)             | ESM entry `U-QAYmgs`: all 49 binding groups validate against the installed client on 2026-12-18      |
| Beta    | 1797451042     | none (ESM)             | same UI package as Stable on 2026-12-18 (Valve manifest `steamui_websrc_all` sha2 `87c18158…`)       |
| Stable  | 1794424036     | `ecfb6699297d77d920fd` | all 55 fingerprints pass against the installed client on 2026-11-13                                  |
| Beta    | 1794536281     | `ecfb6699297d77d920fd` | all 55 fingerprints pass against Valve's current UI package on 2026-11-13                            |
| Stable  | 1792618285     | `3708f234683c51cc73a9` | passes; the build a tester's log showed on Stable from 2026-10-20                                    |
| Beta    | 1793235415     | `7039b9918d21fc46ca79` | passes after the performance-tab fingerprint change below                                            |
| Stable  | 1788652215     | `345243716f189df3b9cb` | superseded (2026-09-06): has no screensaver and two virtual-keyboard modules, so 4 fingerprints fail |
| Beta    | 1791686101     | `e7127fced03e54d45c6e` | superseded (2026-10-11); passes                                                                      |

The 2026-11-13 check downloaded Beta's `steamui_websrc_all` package from Valve's client-update CDN,
verified its SHA-256 against the `steam_client_publicbeta_win64` manifest and extracted the UI files
without switching the installed channel. The installed Stable client and that Beta snapshot each
matched every fingerprint uniquely across 3,178 modules. Emitted-asset ownership and
module-discovery checks also passed; no patch changes were needed. WSGM's existing desktop session
recovered after the Stable update and its log health check passed for all 42 patches (Verified or
Disabled), with no retry exhaustion or Settings refusals. Big Picture was closed, so this does not
establish its live appearance, navigation or the Big Picture-only patches, nor live Beta behavior.

The 2026-10-29 Beta reads the performance tab's platform flag through a hook,
`(0,<module>.<hook>)(!0).ON_FRAME?`, where Stable reads a constant, `<module>.TS.ON_FRAME?`. The
panel factory's fingerprint and its root export's tokens now use `.ON_FRAME?`, which both spell the
same.

The Home carousel finds Big Picture's Home through the router's `/library/home` route, which draws
the Home memo on both channels. The desktop library routes `/library/home` too, to a plain function
component; the gate now counts that route as `desktopRoutes` and waits instead of calling the client
incompatible. A tester's Stable log showed the old verdict, Incompatible with `homeFound:0`, in
desktop mode, which blocked the carousel until the next switch change.

### Unchecked Steam client builds

`SteamClientBuildNotice` (Shell) compares the running client with the checked-builds list once the
Steam UI transport opens, so a Steam that updated itself while starting is read after the update.
`SteamClientBuild.Read` reads the channel from `package\beta` (absent or empty is `stable`), the
client version from that channel's `package\steam_client_*win64.manifest` and the sp.js content hash
from `steamui\library.js`, without touching Steam. An unchecked build writes one warning per build
and session,
`Steam client build <version> (<channel>, sp.js <hash>) hasn't been checked with this WSGM version.`,
and an unreadable one an info line. The notice asks the user to report problems at the issue tracker
with a log from Settings > System > Upload log. It leads the Overlay's controls pane as an
informational bar and the Integration page of WSGM's Steam settings as a Dismiss row. Dismissing
either stores the build in `AppConfig.DismissedSteamClientBuild` and clears both. Nothing is gated
on it.

### Required startup evidence before attended debugging

Before connecting any CEF debugger, MCP client or helper, confirm from the current Steam run's logs
that Steam and Big Picture have fully started. This includes read-only target listing and
`/json/list`; neither is a readiness probe to use during startup. An early debugger connection can
hang the entire Steam UI and leave Steam requiring force-close. That is a failure consequence, not
authorization to terminate or restart it.

Read Steam's installed `logs/cef_log.txt` and `logs/webhelper_js.txt` first, correlate current-run
initialization evidence with the actual ready Big Picture window, and record the paths/timestamps.
The repository has no stable Steam-log success-marker parser, so do not invent a universal string or
treat silence, a process, a listening port, a login popup or a SharedJSContext as completion. WSGM's
`Big Picture window detected` and `Steam UI transport open: Big Picture window is up.` corroborate
window/gate readiness; they do not replace the requested Steam-log confirmation. If the logs are
missing or inconclusive, continue offline and leave CEF disconnected.

Only after that evidence, prove Steam owns loopback port 8080, read the target list and select the
validated target. Recheck startup evidence after a restart, renderer replacement or mode transition.
This attended debugging rule is stricter than the production desktop-mode policy described in §3;
the runtime currently uses process/window readiness and validated MainWindow discovery, not
Steam-log parsing. The [debugging skill](../.agents/skills/wsgm-steam-cef-debugging/SKILL.md)
contains the ordered preflight.

## 12. Verification boundary

Unattended tests cover the transport gate truth table, the session host's patch policy (unverified
patches removed, per-phase budgets, generation cancellation, independent kill switches, unique
structural matches), the bridge vocabulary, request routing, the perf projection and delta reader,
every native QAM service's projection and refusal, the download parser, the library VDF dialect and
the glyph stylesheet. Whether a row renders, whether a Steam update moved a token, and whether a
cold boot still produces a window are device questions answered on the reference Claw against the
running client and recorded in [steam-cef.md](steam-cef.md).

## 13. Known gaps

- The QAM harness acknowledges every page request without performing it, so it cannot validate a
  write path. It proves rendering and publication only, and its `remove` command does not remove the
  runtime binding installed when the harness connected.
- Library tabs remain a legacy resident script outside the patch manager until their attended
  migration lands. The library badge made that move for #28 and the Home carousel was built on it.
- The Extensions tab and selected-game context-menu surfaces are host-rendered. WSGM's own entries
  come first and are not conditional on a plugin existing: the tab carries the "Game Library" row
  that opens the importer, and the game menu carries "Change Artwork…", Launch Actions and "Game
  Tools…", with admitted common plugins appended after, unable to claim a reserved id. The tab draws
  every row with Steam's own panel pieces and fields (`PanelSection`, its rows, `DialogButton`,
  `ToggleField`, the dropdown and text field) and has no fallback drawing of its own. The game menu
  uses Steam's native `additionalActions` slot through the shared JSX owner. It validates the actual
  native class and observes naturally returned collection-menu items across later reactive renders,
  without calling native methods eagerly or depending on the first render or a private factory's
  source location. Competing handles and malformed native returns refuse the extension and preserve
  native behavior. Toolkit sizing applies to its layout boxes, preserving Valve's slider internals.
  Cards use the host's existing horizontal inset: adding another card margin squeezed native fields
  below their minimum width and let sliders and dropdowns overflow. Both host pages are served on
  host-owned routes: `wsgm.artwork-browser` and `wsgm.library-import`. "Game Tools…" answers with
  the route `/wsgm/game-tools/<appId>` of the host's `wsgm.game-tools` page, whose route without an
  AppID is the game list; see [Game Tools](game-tools.md). Regression checks cover those seams; live
  visual acceptance remains open. Completing a live 1:1 comparison of the artwork page with Decky
  SteamGridDB remains an acceptance task.

Project MCP file output follows the client's advertised workspace roots. A client without roots can
save captures in the temporary directory and copy them into the checkout.
