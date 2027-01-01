# WSGM changelog

## Unreleased

- Steam updates no longer need a matching WSGM release. WSGM used to recognize only the Steam builds
  it was released for, and every other build left Quick Access, Settings and the WSGM pages empty.
  It now reads what it needs from the installed Steam client once after each update and keeps the
  result.
- If a Steam update removes something one WSGM feature relies on, only the features that use it drop
  out, and the log names what is missing.
- ONEXPLAYER 3: always-on bypass charging now stops charging. WSGM wrote a value that did not.
- ZOTAC Gaming Zone: the rear paddles are no longer swapped (M1 is the right one), the controller is
  switched to its gamepad mode at start, and lighting changes are saved reliably.
- ONEXPLAYER Apex: the charge limit and bypass charging now take effect, and full fan speed is no
  longer capped at about 72 percent.
- ONEXPLAYER X2 Mini Pro: charge limit and bypass charging are available.
- GPD WIN 4 (6800U): switching the fan back to automatic no longer leaves it at its last manual
  speed.
- WSGM's Steam surfaces no longer stay missing for up to half a minute when Big Picture opens while
  Steam is still starting.

## 3.3.4 (2026-12-24)

- CPU sensors read through PawnIO again. Since 3.3.0 the sensor library loaded its own new kernel
  driver, HAWK, and could leave a hidden `HAWK.sys` file behind. WSGM no longer loads it.
- Setup installs PawnIO on every PC, not only on supported handhelds, and lists it on the hardware
  page.

[All changes since 3.3.3](https://github.com/KillerPixelCrew/WSGM/compare/3.3.3...3.3.4)

## 3.3.3 (2026-12-24)

- Power presets and manual TDP changes stick again on the Atlas 8. A saved performance profile was
  restored after every change and replaced the limits with its own 30/65 W (#310). If a preset was
  saved as Custom because of this, choose your preset once more.
- A new Power button handling setting in Power (Steam and the Overlay) leaves the power button to
  Windows when turned off, for devices where waking from sleep is unreliable while WSGM handles it
  (#294).

[All changes since 3.3.2](https://github.com/KillerPixelCrew/WSGM/compare/3.3.2...3.3.3)

## 3.3.2 (2026-12-24)

- WSGM's Steam surfaces work again on the current Steam clients (Stable 1797911173 and Beta
  1798075442).
- RTSS stays on Microsoft Detours hooking in every profile. WSGM's frame limit for a game could turn
  it off for that game, and existing profiles are repaired.
- A RetroArch core whose new build does not match the published index keeps its previous build
  instead of stopping the whole update.
- DuckStation updates check against the checksum GitHub publishes for the exact download.
- Checking Eden for updates no longer opens its window or fails on a locked file.
- Emulator update failures are explained in plain sentences.

[All changes since 3.3.1](https://github.com/KillerPixelCrew/WSGM/compare/3.3.1...3.3.2)

## 3.3.1 (2026-12-18)

- The Performance tab in Quick Access shows Steam's overlay level, refresh rate, per-game profile
  and reset rows again on the current Steam client (#308).
- WSGM's custom library tabs appear in Steam's library again on the current Steam client.
- Settings > Customization leads with WSGM's themes, UI sounds and boot movie again, with Steam's
  startup movie and screensaver lists folded behind one row each.
- Windows input keeps Steam's screensaver from starting, custom screensaver content loads, Notes
  opens Steam's on-screen keyboard and unavailable shortcuts show a disabled Play button again on
  the current Steam client.
- The SD Card Manager page no longer crashes Big Picture when cards are tracked.
- RetroArch installs whose settings use RetroArch's own folder paths repair again, and their saves,
  states and system files move into WSGM's data folder.
- Device rows no longer keep a "plugin runtime is not connected" message from WSGM's start once
  their value is applied.
- The controller status names the emulated controller instead of an internal target name.
- The Steam fingerprint check now fails when a lookup has no binding on the current Steam client,
  which is how these gaps went unnoticed in 3.3.0.

[All changes since 3.3.0](https://github.com/KillerPixelCrew/WSGM/compare/3.3.0...3.3.1)

## 3.3.0 (2026-12-18)

### Firmware updates

- Handhelds whose maker publishes firmware feeds get a Firmware updates page under Device > Info in
  the Overlay and as a subpage of Steam's Power settings. Nothing is checked until the page opens.
  Each install asks you to confirm the exact version and needs AC power, at least 30 % battery and
  no running game.
- On the Predator Atlas 8, WSGM checks the controller firmware against Acer's feed, verifies the
  download's size and SHA-256 and flashes it without Predator Sense. WSGM ships JieLi's upgrade
  engine from Predator Sense 1.0.1563.0 for this. A failed or uncertain flash is reported and never
  retried automatically.
- The Atlas BIOS is checked against Acer's support site and cross-checked with the firmware version
  Windows reports and Windows Update. A BIOS installer must carry a trusted Quanta or Acer signature
  before WSGM starts it. A release offered only through Windows Update shows the steps to install it
  from Optional updates.

### Steam

- WSGM's Steam integration works on Steam Stable and Beta 1797451042, which moved Stable to the new
  client UI. WSGM's settings tabs, Quick Access rows and other patches apply again.
- steamwebhelper no longer grows while WSGM stays connected. CEF kept every diagnostics console
  object WSGM's session received.

### Controllers and devices

- A Steam Controller and other external pads work in controller-only Xbox and Game Pass games. WSGM
  takes those pads from Steam's desktop layout and feeds them to its virtual controller alongside
  the handheld. Xbox pads still reach the game directly. This needs Device Integration and
  controller management. Steam Controller touchpads and gyro are not carried.
- External controllers work in the Overlay while controller management is active (#297).
- On the Atlas 8, the press that wakes the device from Modern Standby no longer sends it straight
  back to sleep, and a press on a dark display turns it on (#294).
- The Atlas recovers its controller mode and front, QAM and rear buttons when the controller is slow
  to answer after power-on (#298).
- After a failed resume, the handheld starts again once the old runtime finishes stopping, instead
  of staying without controller input until the next sleep (#277).
- LibHandheld adds the ROG Xbox Ally X20, ONEXPLAYER 3 motion, lighting and charge details, power
  limits for the GPD WIN Max 3 and KONKR FIT, and original Legion Go units without a product name.
  The ROG Xbox Ally uses its Z2 A power envelope and a 40 % charge floor, saturated gyro axes are
  clamped instead of zeroed, and Intel power limits are sent again after IPF rebuilds its CPU
  domain.

### Other

- RetroArch downloads that use a 256 MiB LZMA2 dictionary extract again, and emulator scans report
  progress when their operation changes.
- Updated Avalonia to 12.2.2, WebView2 to 1.0.4402.50, LibreHardwareMonitor to 0.9.7-pre794,
  SharpCompress to 0.50.12 and the .NET 11.0.1 libraries.

[All changes since 3.2.1](https://github.com/KillerPixelCrew/WSGM/compare/3.2.1...3.3.0)

## 3.2.0 (2026-11-22)

### Emulator Manager and firmware

- Install EmulationStation Desktop Edition (ES-DE) from Emulator Manager in Steam or the Overlay.
  WSGM verifies the portable Windows download, gives ES-DE its own data folder and can add one Steam
  shortcut for the frontend. You can browse and launch its library without creating a shortcut for
  each ROM.
- ES-DE syncs the ROM folder links and launch commands for installed standalone emulators and
  RetroArch cores. The system default is listed first. Its library shows the default emulator or why
  a system is unavailable, and lets you keep a ROM source in ES-DE only. You can sync manually
  without moving the original ROMs.
- Automatic System defaults are available as soon as a compatible emulator or core is installed,
  before adding a ROM source. WSGM prefers installed standalone emulators when no explicit choice is
  saved. Steam, the Overlay, Library Importer and the launcher use the same defaults and system
  aliases.
- BIOS scans and folder actions show progress and can be canceled. They search nested folders,
  recognize renamed regional BIOS dumps by checksum and report the file found. One valid regional
  alternative satisfies a system even when another file fails verification.
- Checking or selecting the BIOS folder also configures the shared BIOS paths. Relink adds missing
  canonical names without overwriting files, and imports prefer a known checksum over a misleading
  name. One emulator's setup failure is reported without stopping the others.
- Xbox checks include the MCPX ROM, flash BIOS and disk image. RetroArch arranges supplied files
  into the subdirectories its installed cores expect and reports missing core paths separately.
- Switch firmware detection recognizes versioned ZIPs and extracted NCA files. Checks apply the
  Switch firmware setup when missing. Detected firmware can also be installed from either interface
  without selecting the files again.
- Steam custom tabs keep their scroll position when switching with the shoulder buttons. Back closes
  a nested view before leaving its page, and custom pages keep scrolling inside their content.

### Game Library and artwork

- ROM collections that detect system folders list each system and title count under its source in
  both interfaces. You can exclude systems from scans and Steam import without removing their
  previously imported games. New systems are included by default, and ES-DE still sees the full
  collection.
- Steam's importer columns end above the footer so controller focus can reach the last rows. The
  Game Library storage row now shows its full summary, and Steam filter chips use the correct
  padding and selection styling.
- Games whose launch command is a batch file can be imported. WSGM starts the batch file in its
  working folder without opening a console and follows the game it launches. Rescanning recognizes
  these shortcuts.
- If Steam explicitly refuses one title, Library Importer reports that title and continues. It still
  stops when Steam becomes unreachable or a write has an uncertain outcome.
- New shortcuts write and verify only the fields Steam did not already save. Each confirmed add logs
  the time spent waiting for the shortcut, applying fields and reading them back.
- ScreenScraper lookups use the correct system IDs for PSP, GameCube and Sega Pico. The log now
  explains why an artwork lookup falls back to another provider or produces no images.
- Saving starts artwork downloads for the next three titles while Steam writes the current one.
  Shared image URLs are downloaded once. ScreenScraper requests can use the account's reported
  concurrency allowance, up to eight, and the log records per-title download and write times.
- Library Importer logs scan and save outcomes, including warnings, failures and early stops.
  Emulator Manager logs operation outcomes alongside the feedback shown in the Overlay.

### Modern Standby and wake

- WSGM starts the handheld power and controller handoff before requesting Modern Standby. At
  display-off it releases software fan control and temporary processor limits to firmware. Atlas 8
  selects firmware Quiet for standby and restores the previous mode on wake. A maintenance wake with
  the display still off keeps the software curve and AutoTDP paused.
- Atlas 8 stops its gamepad and companion HID readers for standby while keeping the firmware
  controller mode and independent power-button service acquired. VIIPER virtual controllers
  disconnect for Modern Standby and reconnect when the display wakes and the physical controller is
  ready. A running game's input recovery depends on its controller hot-plug support.
- Handheld observation, GPU state reads and Steam UI activity pause during the standby hold. Steam
  process polling and periodic audio and removable-drive reads also park through standby. Audio and
  drive notifications continue to report changes, and the inactive Overlay pauses its clock and
  battery timer.
- The unattended-wake guard waits briefly and checks wake attribution, display state, input and
  settings again before re-suspending. A new resume or a lit display cancels the pending request.
- Desktop wake actions can run when the display lights without a system resume notification. Resume
  and display-on share one wake claim, and a locked session resumes its plugins before dispatching
  desktop actions.
- Steam wake recovery retains the running game's identity through display-only standby, including
  Big Picture in Desktop Mode. On an attended wake it can restore the existing game window and
  overlay through Steam's Continue path. A maintenance wake leaves that recovery pending.

### Atlas controls

- On Predator Atlas 8, the power-limit controls accept values down to 4 W. The Atlas 7 floor remains
  8 W. Actual Atlas 8 package power below 8 W is still unmeasured.
- Holding an Atlas rear button in Combination mode no longer freezes the other gamepad inputs. WSGM
  reconstructs those inputs from the device's vendor reports until normal reporting resumes.
- Atlas charging resumes five percentage points below the selected ceiling, with a 50% floor.
  Setting the ceiling to 100% removes the custom cap.
- Steam Input keeps the rear-button editor visible for the Atlas's physical rear buttons and hides
  only the unavailable lower bindings. Replacement glyphs remain visible in binding labels, and
  hiding absent bindings no longer hides the neighboring bumper controls.
- Atlas 8 voltage adjusters are hidden. Other supported Intel handhelds hide the voltage controls
  when Intel IPF reports that firmware undervolt protection is enabled.

### Steam, shutdown and maintenance

- Background Steam state changes refresh only the surfaces they affect. Unrelated refreshes no
  longer rebuild open sections.
- Shutdown continues through audio, radio, storage and other service cleanup after the performance
  overlay bridge is disposed.
- Development deployment stages compatible replacements for installed first-party plugins before
  stopping WSGM, including with `-SkipBuild`. Hardware identity for the deployment guard is read
  from Windows' SMBIOS-backed registry data.
- Updated SharpCompress to 0.50.10 and the IR plugin's System.IO.Ports to 11.0.0. Development and
  test tools now use Chrome DevTools MCP 1.13.0, Prettier 3.10.1, ReSharper 2026.3.0.1,
  coverlet.collector 10.1.1 and the Visual Studio xUnit adapter 4.0.1 in both Avalonia test suites.

[All changes since 3.1.3](https://github.com/KillerPixelCrew/WSGM/compare/3.1.3...3.2.0)

## 3.1.3 (2026-11-16)

- Steam Settings' Wi-Fi switch now uses Windows radio control and displays Windows' radio state.
- Wake recovery reactivates the pre-sleep Steam game and its existing overlay using Steam's Continue
  action. Native Steam games and imported shortcuts use the same recovery path. Repeated wake and
  overlay acceptance remains pending on the affected devices.
- Atlas IPF power changes omit two diagnostic readbacks while retaining the measured Manual-mode
  sequence. Unchanged Steam slider callbacks no longer dispatch another command. Whether this
  resolves the reported Atlas audio/system stutter remains unverified.
- Improved Game Mode entry after stale desktop recovery, offline audio-profile retention and display
  restoration. Display colour settings apply before final HDR activation, and G-SYNC controls no
  longer require flip-status readback.
- The Overlay prefers the primary display. IR touch buttons can run a configured remote sequence,
  and network replies use the corrected timing.

The Atlas OEM menu-button report in #264 remains unresolved; this release does not claim to fix it.

## 3.1.1 (2026-11-13)

- Recognizes Steam Stable `1794424036` and Beta `1794536281` as checked builds, clearing the
  unchecked-build notice for these versions after updating WSGM.
- All 55 Steam module fingerprints passed on both channels. No Steam patch changes were needed.

The offline and online installers, checksums and notes are on the
[3.1.1 release](https://github.com/KillerPixelCrew/WSGM/releases/tag/3.1.1).

## 3.0.7 (2026-11-11)

- Fixed Steam's overlay and Quick Access becoming invisible or retaining controller input after
  hibernation in Xbox and other imported games. Running shortcuts now retain their state through
  Steam's shortcut reload until the real exit. Fixes #254 and #255.
- Improved ROG Ally gyro sampling and kept motion sensors available while Steam or a game requests
  motion.
- Enabled low framerate compensation with standalone or extended VRR ranges, and rechecked the
  extended range after the display wakes.

The offline installer, checksum and full notes are on the
[3.0.7 release](https://github.com/KillerPixelCrew/WSGM/releases/tag/3.0.7).

## 2.3.3 (2026-10-20)

This fixes unnecessary CPU use while WSGM is idle, updates blocked by files still in use, Game and
Desktop Mode transitions, and saved processor tuning surviving a reset.

## Before you upgrade

- **Run the offline setup over your existing installation.** It keeps your settings and installation
  choices. Steam closes during the update, that is normal.
- **Only the offline installer is published.**

## Fixed

- **High CPU use at idle, even with Device Integration disabled.** Refresh-rate discovery now
  follows display-change notifications instead of repeatedly querying display topology for Steam's
  settings. Concurrent readers share the same discovery, and actual display writes still validate
  the target.
- **Updates failing because installation files or folders are still in use.** Setup releases
  verified file and directory holders before replacing the installation, including a sign-in service
  that ignores its stop request.
- **Game and Desktop Mode switches failing to reach the requested state.** WSGM handles Explorer's
  exit status and enforces bounded shutdown during the transition, with desktop recovery on failure.
- **Processor tuning surviving a reset.** Reset processor tuning clears the saved processor
  overrides from Global and every game. Selecting Automatic GPU clock also clears saved fixed
  clocks. Controls that require a Windows restart to restore their defaults report that requirement.
- **Unreadable processor sliders showing their minimum as a current value.** Both the overlay and
  Steam show Unknown until an observation, saved preference or explicit edit supplies a value.

## Known issues

- **The Emulator Manager and ROM Importer are still WIP.**
- **The Game Library and packaged-game overlay routes remain experimental.** Anti-cheat
  compatibility of the overlay route is unverified.

Feel free to report any issue found.

## Support

If WSGM is useful to you, you can support its development on Ko-fi.

[![Support me on Ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/nightstorm1000)

[Full changelog since 2.3.2](https://github.com/KillerPixelCrew/WSGM/compare/2.3.2...2.3.3)

## Checksum

```
SHA-256 d6435fec2d126f98b1d8e322cf1ecaca7407ef7aaefd917b7f928274283d08d1  WSGM-Setup-2.3.3.exe
```

## 2.3.2 (2026-10-15)

This fixes Steam's Quick Access integration disappearing after a cold start or sleep and wake,
unnecessary Steam restarts during startup, and G-SYNC preferences affecting the wrong display.

## Before you upgrade

- **Run the offline setup over your existing installation.** It keeps your settings and installation
  choices. Steam closes during the update, that is normal.
- **Only the offline installer is published.**

## Fixed

- **Steam's Performance and Quick Settings panels staying empty after a cold start.** A startup
  error no longer stops the integration for the rest of the session.
- **Quick Access integration disappearing after sleep and wake.** WSGM reconnects after resume and
  restores missing integration after unlock or display changes. Brief Big Picture window changes no
  longer interrupt the connection.
- **Unnecessary Steam restarts during updates or slow startup.** WSGM waits for Steam to finish
  starting and restarts it once only when it started without the debugging support the integration
  needs.
- **Steam refusing to close during restart or setup.** WSGM and setup enforce a bounded shutdown
  before continuing, including Steam's process trees when the graceful request is ignored.
- **G-SYNC preferences affecting the wrong display.** Adaptive-sync controls and saved choices are
  tied to the physical monitor.

## Known issues

- **The Emulator Manager and ROM Importer are still WIP.**
- **The Game Library and packaged-game overlay routes remain experimental.** Anti-cheat
  compatibility of the overlay route is unverified.

Feel free to report any issue found.

## Support

If WSGM is useful to you, you can support its development on Ko-fi.

[![Support me on Ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/nightstorm1000)

[Full changelog since 2.3.1](https://github.com/KillerPixelCrew/WSGM/compare/2.3.1...2.3.2)

## Checksum

```
SHA-256 ccd49e4abfc51671efdd4be6a4443133a822697b215981f39ed693a166d4fa1c  WSGM-Setup-2.3.2.exe
```

## 2.3.1 (2026-10-13)

This fixes OEM button handling broken by the move from device plugins to LibHandheld in 2.3.0.

## Before you upgrade

- **Just run the offline setup.** It updates in place and keeps your settings and installation
  choices. Steam closes during the update, that is normal.
- **Only the offline installer is published.** It includes the prerequisites, as in 2.3.0.

## Fixed

- **The Armoury Crate button no longer opening WSGM on the ROG Xbox Ally and Xbox Ally X.** The
  button events still arrived, but the migration left out the default action WSGM now reads. The
  button opens the overlay again without recording a keyboard shortcut. Explicit button assignments
  still take precedence.
- **OEM button releases being dropped during suspend, shutdown and fault cleanup.** Release events
  now reach the application after new presses are blocked, so held controls can be cleared.

## Known issues

- **The Emulator Manager and ROM Importer are still WIP.**
- **The Game Library and packaged-game overlay routes remain experimental.** Anti-cheat
  compatibility of the overlay route is unverified.

Feel free to report any issue found.

## Support

If WSGM is useful to you, you can support its development on Ko-fi.

[![Support me on Ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/nightstorm1000)

[Full changelog since 2.3.0](https://github.com/KillerPixelCrew/WSGM/compare/2.3.0...2.3.1)

## Checksum

```
SHA-256 904495257497a3a6a667523cd5f291b3d5f90b02b01abed2edda7aecec523798  WSGM-Setup-2.3.1.exe
```

## 2.3.0 (2026-10-13)

Hardware support has moved out of device plugins and into
**[LibHandheld](https://github.com/KillerPixelCrew/LibHandheld)** and
**[LibGPUDriverInteract](https://github.com/KillerPixelCrew/LibGPUDriverInteract)**. The Device SDK
is deprecated and removed; handheld and graphics integration now ship as part of WSGM. This release
also fixes Change Artwork disappearing, broken Quick Access sliders, Steam overlay launching, RTSS
updates and setup failing because files are still in use.

These are the changes since **2.1.0**, the last published release, including the unreleased 2.2.0
work.

## Before you upgrade

- **Just run the offline setup.** It updates in place and keeps your settings and installation
  choices. Steam closes during the update, that is normal.
- **The Device SDK and device plugins are retired.** Setup removes the old first-party device and
  GPU packages. Their replacements are built into WSGM; there is no separate hardware package to
  install.
- **Third-party common plugins need compatible builds.** The common Plugin SDK is now **API 5,
  version 0.4.0**. Shared types moved into that assembly, so older plugin builds need rebuilding.
- Settings that depend on a particular model, firmware or native provider remain available only
  where that support exists.

## What's new

### LibHandheld replaces the Device SDK

**[LibHandheld](https://github.com/KillerPixelCrew/LibHandheld)** now handles exact device
detection, the device's own protocols, physical controller input, motion, haptics and hardware
restoration. WSGM keeps profiles, AutoTDP, HidHide, virtual controllers and what the OEM buttons do.
The controls still appear in the overlay and Steam through the same backend.

The library has **112 exact device definitions** and **106 glyph profiles**, covering
AYANEO/SuiPlay, AYN, GPD, Legion Go, MSI Claw, ONEXPLAYER/AOKZOE, ROG Ally, Valve and Zotac.

New handheld support belongs in LibHandheld. Device Lab produces library contribution source and
fixtures instead of device plugins. Hardware support updates with WSGM.

### Built-in Intel, NVIDIA and AMD graphics

The graphics backends now come from
**[LibGPUDriverInteract](https://github.com/KillerPixelCrew/LibGPUDriverInteract)**. Separate
first-party GPU plugins are gone. WSGM keeps graphics profiles, integration switches and the
controls in the overlay and Steam.

Graphics integration still works with Device Integration off. Turning Device Integration off stops
handheld control, controller management and AutoTDP; Windows controls, RTSS and independent common
plugins keep working too. The common Plugin SDK remains available for integrations such as IR and
Steam frontend plugins.

### Handheld controls

- Independent AMD fast PPT alongside the sustained and slow limits, including presets and custom
  AC/DC profiles.
- Supported processor clocks, AMD curve and thermal controls, Intel undervolting and automatic clock
  restoration.
- Claw Battery Master and corrected GPD WIN5 Type-C power-source reporting.
- Updated supported lighting, fan and UMA protocols, including AYANEO KUN and FLIP, ONEX rear
  lighting, GPD WIN4 fan control and Zotac UMA. XG Mobile restores automatic fan control when
  released.
- Steam Deck haptic output and independent charge, GPU and fabric measurements.

### Display layouts and portable emulators

- GPU display preferences are part of Desktop and Game Mode layouts, tied to the physical monitor.
  Connected displays that Windows has disabled can still be configured.
- Managed emulators use portable storage, with shared BIOS/firmware links and retained saves and
  configuration across updates.
- Portable conversions check for missing or disconnected sources, collisions and unsafe aliases
  before changing redirects.

### Offline installer

Only the offline setup is published for this release. It includes the selected prerequisites,
including WebView2, USB/IP, HidHide and the pinned RTSS installer archive.

## Fixed

- **Change Artwork disappearing from the game menu.** Steam rebuilt the menu after WSGM added its
  entry and dropped it a few seconds later. The entry now uses the menu's native action slot and
  stays through those updates.
- **Broken sliders and dropdowns in Quick Access.** Shared cards fit the space Steam gives them
  while keeping the native slider track, handle and notches at their intended sizes. The
  overlay-level row is back in the Performance panel.
- **CEF commands failing with `Promise was collected`.** Results stay owned until completion or
  timeout. A command that may already have run is not sent again automatically.
- **Steam's debug connection not being ready at startup.** CEF activation happens before startup
  applications, with bounded recovery when Steam's debug listener remains closed.
- **Steam overlay launching after de-elevation.** The game is created inside the Steam launch
  wrapper, preserving the process boundary Steam uses for its overlay.
- **Claw Steam and Quick Access buttons during wrapped games.** Their default actions work through
  the wrapper's input lease; explicit button assignments still take precedence.
- **Profiles waiting for readback a device cannot provide.** Writable controls stay available,
  accepted settings are separate from measured telemetry, and uncertain writes are not retried
  automatically.
- **Motion and rear-button handling.** Corrected axis transforms, Legion and AYANEO rear-button
  ordering, Legion touch timing and samples left over from an earlier controller session.
- **RTSS overlay updates and game detection.** Steam notifications and foreground observation use
  one application identity and profile. Startup, shared-memory handling and overlay ownership are
  improved.
- **Claw Intel graphics discovery and legacy GPU settings.** Matching graphics integration stays
  enabled when an older configuration has no entry, while an explicit disabled choice is respected.
- **Display and audio recovery.** Corrected display activation order, capture of original GPU
  settings, and preservation of audio endpoint, format and spatial-sound choices during updates.
- **Emulator Manager navigation.** Selection and editor state survive updates.
- **Setup failing with files in use.** After normal shutdown, setup scans the files being replaced
  and terminates verified holders. Critical processes are protected, and a remaining failure names
  the blocked file and owner when available. Rollback and legacy package cleanup are improved too.

## Known issues

- **The Emulator Manager and ROM Importer are still WIP.**
- **The Game Library and packaged-game overlay routes remain experimental.** Anti-cheat
  compatibility of the overlay route is unverified.

Feel free to report any issue found.

## Support

If WSGM is useful to you, you can support its development on Ko-fi.

[![Support me on Ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/nightstorm1000)

[Full changelog since 2.1.0](https://github.com/KillerPixelCrew/WSGM/compare/2.1.0...2.3.0)

## Checksum

```
SHA-256 cd4f5615bb3af8a93e32c3e9f87eb57458d66a9a895ff6424c05533d26d62a7d  WSGM-Setup-2.3.0.exe
```
