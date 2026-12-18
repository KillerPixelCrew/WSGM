# Standing decisions and accepted trade-offs

Product-level decisions the other docs assume. Each entry says what was decided and why, and points
to the doc that holds the mechanism. Nothing here is a how-to; when a decision and a mechanism doc
disagree, fix the mechanism doc. Dated entries carry the day the maintainer decided them.

## Install and per-user state

**Arbitrary web content stays outside privileged application contexts (2026-10-23).** The Overlay
browser and custom screensaver scenes use separate medium-integrity WebView2 helpers with no WSGM,
Steam, plugin, Node or filesystem bridge. Reuse the installed Evergreen runtime rather than shipping
another Chromium distribution. Steam's browser remains Valve-owned in a game overlay; custom scene
scripts never enter Steam CEF. Local packs need no repository, and stock screensavers remain the
fallback. [Browser](browser.md) and [screensavers](screensavers.md) define the boundaries and
lifetimes.

**Offer online and offline setup (2026-10-12).** Both distributions carry the application and its
.NET runtime. Online setup acquires the large WebView2, USB/IP, HidHide and RTSS prerequisites only
when needed; offline setup includes them. Exact hashes and existing signer pins apply before
execution. Offline never silently downloads missing payloads. The default release filename remains
offline so existing updates keep their established selection. Details are in [setup](setup.md).

**Release actual file users before replacement (2026-10-12).** After the normal runtime and service
shutdown, setup scans the installation files being replaced and terminates remaining identified
holders. This authority is scoped to real file usage rather than image names. Setup preserves its
own process and Windows critical processes, reports the blocked path and holder when available, and
refuses replacement if the files cannot be released. Existing transaction rollback remains the owner
of restoring the previous installation.

**The product lives in Program Files; state stays per-user.** WSGM setup is one elevated process
because the machine service and the drivers demand it. It installs WSGM, its plugins and a copy of
itself under `%ProgramFiles%\WSGM`, while `%LOCALAPPDATA%\WSGM` and HKCU belong to the elevating
account. This is a single-user-device design. The setup carries the built-in native libraries and
selected common plugins, and installs the detected handheld's declared prerequisites. There is no
device-plugin repository or hot hardware-package upgrade; the updater always updates WSGM whole. The
update and uninstall ordering, the exit events and the restart rule live in [setup](setup.md).

**Setup asks how the machine is used, not which components to install.** A fresh install chooses
Full or Minimal, Steam first or Desktop first and the sign-in start on one profile page, and
Customize opens the individual switches for the people who want them. Native device dependencies are
selected from the exact LibHandheld definition matched to the machine, because a person installing
WSGM knows what they are putting it on and does not know what a device-integration runtime or a
virtual controller is for. The answers seed only a machine with no configuration yet: re-running
setup is how repair and upgrade work, and an update starts from the values WSGM exports, so it never
rewrites a choice Settings changed behind the user's back. Details in
[setup](setup.md#what-gets-installed).

**Per-user inputs stay per-user.** The boot manifest, live configuration, HKCU Steam registration
and the install-to-run handoff stay in the user's profile even though WSGM elevates. Keep validation
that improves correctness without changing that model: absolute system-tool paths, no-follow and
no-overwrite file operations, correctly scoped kernel objects, bounded external-data parsers. Do not
add publisher tiers or per-action prompts for inputs the same user already controls.

**The update and uninstall exit events are a cross-version contract.** The names
`Local\WSGM.ExitForUpdate` and `Local\WSGM.ExitForUninstall`, their access grant, label and
stale-signal reset must stay compatible with older running builds. Update asks Steam to exit
normally; a Steam client or launch wrapper that remains is a setup refusal, never a process kill.
Details in [setup](setup.md#the-exit-events-are-a-cross-version-contract).

**One config file, one lock.** Config lives at `%LOCALAPPDATA%\WSGM\config.json`
(`Core\Config\ConfigStore`, System.Text.Json source generation; a new scalar property needs no
context change). `Program` builds one `UserDataContext` (data root and mutex name) and one
`ConfigStore` over it, and passes them to everything that reads or writes per-user state; nothing
derives the root from the logger or the environment on its own. The registry snapshots inside the
config belong to the install lifecycle and feature code never clobbers them.
`ConfigStore.Transaction()` is the single cross-process writer scope: the Settings save holds it
across the config write and the splash-asset promotion, while the multi-megabyte image copies happen
outside it (sidecars are per-transaction unique). A writer is never nested; a second writer or a
read on the writer's thread is refused rather than stacking 2 s timeouts.

**Config schema.** `AppConfig.SchemaVersion` is 1; a 2.0 file has none and reads as 0. Reading
migrates an older file in memory, rewriting only stored values whose meaning changed (2.0's
editor-made game and desktop layouts go from rotation 1 to 0, "keep the display's rotation"), and
the next strict write persists it. Before that first write the store keeps the old bytes once as
`config.v0.json`, and refuses the write if it cannot. A file from a newer WSGM loads best effort.
Legacy `BoostWatts` moves into the device PL2 entry at runtime, when the device publishes it. A
stored custom tab without an id gets `tab-<index>-<name>` on every read instead of a random id.

**Toolchain pins.** .NET 10 and Avalonia 12.2.2. `LoadingIndicators.Avalonia` is vendored under
`external\LoadingIndicators.Avalonia` and built from source, because its published Avalonia 11
package has precompiled XAML that fails on Avalonia 12; its Unlicense text ships from
`src\WSGM\Licenses\`. `FluentAvaloniaUI` 3.1.0 and an explicit `Avalonia.Controls.ColorPicker`
12.2.2 pin keep the controls on the same Avalonia line. Avalonia 12.2 ships the FlexPanel the
overlay's reading strips use, so `Avalonia.Labs.Panels` is no longer referenced.
`Microsoft.Data.Sqlite` 11.0.1 reads launchers' SQLite databases for the Game Library; its MIT text
and SQLitePCLRaw's Apache 2.0 text ship from `src\WSGM\Licenses\`.

## Shell, Explorer and elevation

**The HKCU Winlogon shell replacement is retired.** Running the session without Explorer ever
initializing broke touch features; the Explorer-first service boot is the device-verified fix
(2026-08). 2.0 deleted the registration path, with no install code and no auto mode.
`ShellRegistration.Uninstall`, the snapshot fields in config.json and `--unregister-shell` remain
only as an install's own recovery and the uninstaller's restore. Do not re-register WSGM as the
shell from any new code path.

**Processes WSGM starts inherit its elevation, and that is the point.** An elevated WSGM yields an
elevated Steam, which lets Steam Input reach elevated windows and the Steam Overlay inject into
elevated games; UIPI blocks both otherwise. WSGM's own overlay and edge swipes over elevated windows
ride the same chain. The cost is that an elevated Explorer breaks UWP (touch keyboard, store apps),
which is what de-elevation protects. See [elevation](elevation.md).

**Windows owns device posture and automatic touch-keyboard policy.** Game and desktop mode never
capture or write `ConvertibleSlateMode` or `TouchKeyboardTapInvoke`.

**Desktop Mode is a complete WSGM session, and Game Mode is launched from it.** Starting at sign-in
and starting in Desktop or Game are separate choices, held as `StartAtSignIn` and `StartMode`. In
Desktop Mode WSGM stays resident with its notification icon, keeps plugins, overlay and performance
services, and starts Steam itself so Steam inherits WSGM's elevation. The overlay or the icon enters
Game Mode. Its launch configuration is WSGM policy in Settings: Default uses the main display;
Custom stores an editable display layout, an optional wait for a display and optional plugin
actions. Leaving restores either the layout captured at entry or a configured Desktop layout. The
reference desktop PC shares an HDMI switch with a TV box, and the TV is invisible to Windows until
that switch selects the PC, so entry must be able to drive external routing and wait without a
deadline.

**WSGM owns how Steam starts, and setup asks for it.** Windows starting Steam first produces a Steam
without WSGM's integrity, which silently costs Steam Input its reach over elevated windows, so setup
lists the Run entries, Startup shortcuts and scheduled tasks it found and asks the user to let WSGM
take them over; the Full preset pre-ticks that consent line, and a silent install never gives it.
Nothing is deleted. Each entry is disabled the way Task Manager's Startup tab disables it, its
previous state is recorded before the write, every start re-checks for entries that came back, and
uninstall restores exactly what WSGM changed and nothing a user has altered since. This is the
recorded exception to "Settings configures WSGM itself only" (maintainer, 2026-09-12): owning how
Steam starts is WSGM's own behavior, so setup and Settings > System may both do it. Mechanism in
[setup](setup.md#the-steam-autostart-takeover).

**WSGM keeps the other handheld managers off, and Settings can take over again.** Full mode's
takeover of Handheld Companion and the maker's apps is not a one-time setup step: Handheld
Companion's uninstaller re-enables the maker's services, and a user then meets Armoury Crate's
install dialog on the Armoury Crate button (Ally tester, 2026-09-27). Every shell start re-checks
without prompting, and Settings > System offers "Take over again" beside the Steam autostart button
under the same recorded exception (maintainer, 2026-09-27): being the one manager of the device is
WSGM's own behavior. Mechanism in [setup](setup.md#the-other-handheld-managers).

**The user can start Predator Sense for Handheld (maintainer, 2026-11-07).** Acer delivers Atlas 8
BIOS updates through the app and does not post them separately, so the takeover no longer blocks its
desktop package or closes its window. Its services, tasks, widget and the controller keyboard leaf
stay off. Setup clears the Disabled status earlier versions recorded for the desktop package.

**Focus Zoom stays off on the Atlas (maintainer, 2026-11-08).** The maintainer chose to disable
`AFZsvc` and any installed `FocusZoomUserService` service through the exact Atlas OEM takeover,
despite a tester's controller failure after Acer component update 1.0.1000.4 while AFZsvc was off.
The installed AFZsvc launches FocusZoomUserService and FocusZoom.exe, which handles HID zoom reports
and Windows screen capture. SRUM records CPU energy for that stack, but the attended run did not
establish an extreme-power root cause. Setup no longer re-enables AFZsvc; uninstall restores
recorded start types. Predator Sense's desktop BIOS-delivery exemption is unchanged. See the
[Acer provenance](../external/libhandheld/src/LibHandheld/Families/Acer/PROVENANCE.md).

**WSGM runs on EcoQoS while none of its windows is on screen (maintainer, 2026-11-08).** To keep its
own power draw low the resident process asks Windows for efficient cores through EcoQoS rather than
core pinning, so the scheduler keeps the final say. Boot runs at full speed, and the Overlay,
taskbar and Settings lift it while they are open, and so does an active managed controller: under
EcoQoS its pooled input pumps, including the controller output router, made gyro choppy on the Xbox
Ally X (tester report on 3.0.5, 2026-11-10). Child processes do not inherit it, so Steam and games
are unaffected.

**Steam shows the volume, WSGM only applies it (maintainer, 2026-10-28).** The physical volume
command is always applied in game mode, with the feedback sound. WSGM's own volume popup was removed
once Steam's audio system worked again; Steam's display shows the change.

**WSGM's popups never interrupt an exclusive game.** Small non-activating, click-through popups such
as the Notes countdown are suppressed only for a confirmed `QUNS_RUNNING_D3D_FULL_SCREEN` from
`SHQueryUserNotificationState`, or an absent or locked session. `QUNS_BUSY` stays allowed: Steam Big
Picture and borderless fullscreen report it.

**The splash is always shown on Game Mode entry, and its wait has no deadline.** The splash is the
cancel surface, so an entry that has anything to wait for must show it. Its Big Picture timeout
starts when Steam is actually asked, not when the cover goes up: the reference machine waits for a
TV behind an HDMI switch, and a timeout measured from the cover would fire in the middle of exactly
the wait the cover exists for. `Shell\Boot\SplashPolicy.cs` is that rule.

**Explicit Game Mode entry uses the current desktop (2026-11-14).** An older return snapshot never
blocks an explicit switch or runs before its entry actions. A custom entry captures the current
desktop layout and audio for return, then applies the user's selected Game Mode layout. Startup,
shutdown, crash recovery and normal return still handle their recorded recovery state.

**Desktop recovery is a single transition (2026-09-13).** Normal return and failed Game Mode entry
share ordered, independently guarded cleanup. They restore a responsive Explorer before optional IR
actions and never redirect a failed desktop request back into Game Mode. The shell's window owners
and responsiveness define readiness. Explorer is only ever asked to leave, never terminated (see
**Explorer is never killed**). This replaces waiting for every Explorer process to disappear, which
stranded the attended desktop after its taskbar had already exited.

**Explorer is never killed (2026-09-26).** Game Mode entry posts Explorer's orderly exit and, for a
retired process that outlives its shell surfaces, only `WM_CLOSE` to its windows. Killing it makes
Winlogon respawn the shell; the 2026-09-13 release did that on every Xbox Ally X entry and broke the
return to Game Mode. Desktop return waits, bounded, for a retired process still finishing.

**Steam close and restart requests are enforced (2026-10-14).** An orderly request gets a bounded
grace. If Steam ignores it, WSGM terminates the Steam client and CEF helpers in the current session
and verifies their exit. An install, update or explicit Close Steam request authorizes full Steam
process-tree termination; no additional approval or manual close is required. Automatic CEF recovery
and a hung Big Picture desktop return terminate the client and helpers. OS termination or
locked-file errors are reported as operation failures. Mechanism in
[boot and shell](boot-and-shell.md) and [Steam CEF](steam-cef-system.md).

**Launch-parent capture is independent of UI responsiveness (2026-09-13).** The first deployed
redesign refused a valid medium, jobless Explorer after one 100 ms message timeout, before any
Explorer exit request. Capturing the actual matching shell owner now checks identity and token
semantics without a UI-response gate or extra stability delay. Desktop restoration still verifies
responsive windows and stable ownership before reporting success.

## Profiles, power and display

**A game profile holds only what was changed for that game.** Everything else is read from Global
when it is resolved and never copied in. Each setting falls back on its own: game, then Global, then
the device keeps what it has. One owner drives Steam's per-game toggle, the overlay and every
consumer, and a setting the running game overrides is marked with a way back to Global. Existing
per-game data was wiped on 2026-09-22 when the model was centralized (the maintainer was the only
2.0 user). Rules in [profiles](profiles.md).

**A device control the user moves is remembered.** A `User` capability write the device accepted is
saved to the profile layer in force: the running game's profile while it is on, Global otherwise.
Mechanism in [device runtime](device-runtime.md#controls-and-profiles) and [profiles](profiles.md).

**A driver that keeps per-application values keeps WSGM's per-game values too (2026-09-29).** GPU
drivers apply their own per-application profiles when a game starts, and some settings take effect
only then or only after a restart. Rewriting such a value on every game switch would fight the
driver and still miss the game's launch. A capability therefore says how its value travels
(`ProfileScope`): switched as before, global only, or native per-application, where WSGM keeps each
game's value in the game's profile as always, writes only the Global value itself and hands every
game's values, with its executables, to the plugin that stores them in the driver. WSGM learns a
Steam game's executable the first time it sees the game run, because a store title names none; the
name never activates a profile. Rules in [profiles](profiles.md).

**Custom power profiles belong to their power source.** Changing a value included in an applied
device power profile saves the complete observed profile as Custom for AC or battery. Returning to
that source restores those custom values. Per-game changes override only that game; the inactive
source and global defaults remain unchanged. The assignment mechanism and validation boundaries are
in [power and display](power-and-display.md).

**A Custom reading can become a named preset of the device (2026-11-02).** The maintainer asked for
the current Custom profile to be savable as a new power preset before 3.0. A saved preset holds the
same values a Custom assignment keeps, belongs to the device family it was saved on, and is listed
after the device's own presets, selectable and assignable to AC and battery in the same way. A
declared preset wins over a saved one with the same values. Saving, renaming and updating never
write hardware; deleting turns every assignment of the preset into Custom holding its values, so the
device keeps running what it runs. A preset that no longer fits the device's limits is refused by
name, never clamped. Mechanism in [power and display](power-and-display.md#saved-presets).

**CPU boost is HC's control, carried per game (2026-09-26).** An Xbox Ally X tester asked for
Armoury Crate's and Handheld Companion's CPU boost option in the Performance quick settings, since
some games want it on and others off. WSGM ports HC's mechanism unchanged, HC's five modes written
to Windows' processor boost setting on both power sources with the scheme re-activated, and makes it
a profile value like the frame limit rather than a global switch, so the choice follows the game. It
is Windows power policy, so it lives beside the processor core preference on the overlay's
Performance section and Steam's Performance tab and needs no device plugin.

**AutoTDP has its own target frame rate (2026-10-29).** AutoTDP used to take its deadline from the
active RTSS frame limit, so it could not run without one, and its Quick Access switch vanished
whenever no limit was active. It now aims for its own per-game target, a slider under the switch on
the Overlay, in Quick Access and on Steam's Power page. A lower active frame limit wins, because a
capped game cannot reach a higher target. Details are in
[AutoTDP](autotdp-controller.md#the-service).

**The Atlas 8's extended VRR range is WSGM's, opt-in (2026-11-01).** The maintainer asked for the
Atlas8Tweaks VRR Fix inside WSGM. It is a switch on the overlay's Power page and Steam's Display
page, off by default, mirroring the script: 28 Hz EDID override, Arc Sync Excellent and LFC off at
every start, the saved Intel state back when it is switched off or WSGM is uninstalled. WSGM's start
replaces the script's sign-in task, and a standalone install is shown as managed by that tool until
the user switches it off in WSGM. With Device Integration off nothing is written and an existing
override stays. Since 2026-11-10 (maintainer) a "Low framerate compensation" switch under the active
range keeps LFC on instead; it stays off by default. Details in
[power and display](power-and-display.md#extended-vrr-range-on-the-acer-predator-atlas-8).

**Four display modes became two, and the old Off became Default.** Off, DPI-only and automatic
profiles all collapse into Default, which is the DPI-only posture. Off was never a neutral choice:
it left a handheld running the desktop's scaling inside Big Picture, so DPI-unaware games did not
render 1:1 on the panel, and the setting existed mostly because automatic capture was untrustworthy.
Automatic profiles captured behind the user's back and could learn an exclusive-fullscreen game's
temporary mode as the saved preference. What is left is Default and Custom, and Custom is an
editable saved layout. The 2026-09-13 Display editor provides manual arrangement and per-display
settings, with copying the current desktop optional. See [power and display](power-and-display.md).

## Steam

**WSGM supports both Steam clients, Stable and Beta (2026-11-01).** Support for the Beta was dropped
for a while; then the screensaver shipped on the Beta and moved to Stable unannounced, which broke
WSGM there. Valve moves features between the channels without notice, so following only one leaves
the other to break silently. Every gate and fingerprint must resolve on both channels, or degrade
explicitly on one with a logged reason. Each feature's closing batch checks the installed client and
the newest snapshot of the other channel, and any mismatch is a defect to fix in that task. See
[Checking both Steam channels](steam-cef-system.md#checking-both-steam-channels).

**An unchecked Steam build is reported, never acted on (2026-11-01).** WSGM ships the list of Steam
client builds it was checked with. When the running client is not on it, WSGM logs one warning and
shows a dismissible notice in the Overlay and on its Steam settings page asking the user to report
anything that misbehaves. No feature is gated, disabled or degraded on that comparison: the
fingerprints and gates decide what works, and the notice only tells the user who to tell. It is
dismissed per build, so it returns only when Steam updates again.

**WSGM's own settings can be changed from Steam (2026-09-24).** A WSGM row in Steam's main menu
opens a page with a limited set of WSGM's global settings: which Steam features WSGM injects, how it
starts, Steam Input, the artwork providers (the SteamGridDB key and the Screenscraper switch, which
the Game Library and artwork page point to when a search needs them), and the installed plugins'
settings. It is a second place to reach settings that configure WSGM itself, not a second owner:
each change is one field written through the config store, applied by the shell's reload exactly as
a save from WSGM Settings, and an open Settings window keeps any shared field it did not change
itself rather than writing back what it loaded. Everything on the page is Steam's own UI; an element
Steam does not have would go into the toolkit, reusable and in Steam's exact style. See
[WSGM's settings page in Steam](steam-cef-system.md#wsgms-settings-page-in-steam).

**Themes are CSS Loader's themes, from CSS Loader's store (2026-09-28).** WSGM restyles Big Picture
with CSSLoader-compatible themes rather than a format of its own, and browses and installs them from
DeckThemes, the feed CSS Loader uses, with the same query. A theme written for a Deck works on WSGM
unchanged, profiles and dependencies included, and a themes folder copied over keeps its saved state
because WSGM keeps it in CSS Loader's own file. The one piece taken on with that is the class-name
translation table DeckThemes publishes per Steam build; WSGM fetches it as CSS Loader does and
cannot keep it current itself. The toolkit installs the blocks through Steam's popup manager from
SharedJSContext instead of a debugger session per window, which is the one thing about the mechanism
that is WSGM's. Starring and submissions need an account and are left out.

**Artwork is a WSGM feature, not a plugin (2026-09-22).** The Steam artwork browser was extracted
into a bundled `WSGM.Plugin.Artwork` package and is now folded back into `src/WSGM`. Planning the
Xbox library importer showed the boundary was in the way at every turn: the importer needs the same
providers, the same apply path, the same state store and the same Steam page host. It was also
load-bearing in a way nobody wanted: a second page-owning plugin throws out of
`SteamUiSessionHost`'s constructor, because one patch id belongs to one module, taking every Steam
surface with it. The bundled package had in fact never shipped: `WSGM.csproj` staged it under
`publish\App\Plugins\` and the installer carried no such line, so no installed build ever loaded it.
Page registration is now host-owned and plugins declare routes for the host to merge. The host's own
pages are the artwork browser and the Game Library. The plugin SDK, `src/WSGM.Plugin.Ir` and the
installed third-party path are unchanged.

**The Game Library is one feature, and Xbox is its first source (2026-09-23).** Bringing other
launchers' games into Steam is WSGM's own Steam ROM Manager: one backend with a source for each
launcher, a plan, the user's per-title choices kept across scans, a review, an apply, and artwork as
a stage of that pipeline rather than a neighbouring page. It is reached from both of WSGM's
surfaces, the overlay and Steam's Quick Access plugin tab, and both render the same state. Xbox is
the first source, and shipping it needed the packaged-game launcher. The work first shipped as an
Xbox importer beside a separate artwork page, with no overlay surface, because its plan listed edits
rather than describing the finished product; see [the Game Library](game-library.md).

**The Game Library reads every major launcher, the way Steam ROM Manager does (2026-09-27).** The
maintainer asked for the importer to work like Steam ROM Manager. Sources are detected on their own
and ticked in a sidebar: Xbox, Epic Games, GOG Galaxy, Ubisoft Connect, Battle.net, itch, Amazon
Games, Prism Launcher, ATLauncher and folders of shortcuts. Titles other than Xbox launch by an
exact command, through the launcher or directly, never through Explorer or a PowerShell wrapper.
Artwork is chosen before saving, per title or for every title at once, from the launcher's own
images, SteamGridDB and Screenscraper. A title started through its launcher runs through
`WSGM.PackagedLaunch --follow`, which starts the launcher outside Steam's tree and stays alive while
the game runs, recognised by its install folder or, for Minecraft, its instance folder, so Steam
keeps the title running and its controller layout; it injects nothing. Minecraft is not launched by
a hand-built Java command, which would carry an account token that expires within a day. A
launcher's own SQLite database is read with `Microsoft.Data.Sqlite`, which ships its own SQLite
rather than depending on the copy in Windows. Steam has no file picker, so the toolkit draws one.
ROM folders wait for the emulator installer. See [the Game Library](game-library.md).

**ROMs, managed emulators and removable availability share the Game Library (2026-10-06).** The
first-version lineup is RetroArch with the full published Windows core catalogue, DuckStation,
RPCS3, PCSX2, Eden and Dolphin. Libretro Buildbot supplies RetroArch; Scoop metadata and official
sources supply the other definitions. Steam ROM Manager presets and reviewed EmuDeck Windows
behavior inform launch/configuration defaults. Both Overlay and Steam CEF expose the same backend.
Stable content/emulator ids let the launch helper resolve current mounts and program versions;
disconnected content stays visible with its logical location. Emulator binaries are not Plugin SDK
packages. Builds remain distinct from live Steam, emulator and storage acceptance.

**Portable library inventory follows the content (2026-10-29).** Issue #200 uses a card manifest and
a device index: portable title IDs and relative paths live on the card, while cached offline
metadata and account-local Steam mappings live on the device. Disconnected storage retains its
titles. Moving a game or its root needs a new Library Manager import. How missing content is handled
is recorded in the single-tracker entry below. See [card libraries](game-library.md#card-libraries).

**Launcher games on storage use their executable (2026-10-29).** A launcher title on removable
storage imports its own executable as a managed portable record, as Steam ROM Manager does, and
enters the card inventory. Its other routes keep no content record; the shortcut's own follow folder
decides their availability. See
[launcher games on removable storage](game-library.md#launcher-games-on-removable-storage).

**One tracker reports every shortcut and never removes (2026-10-29).** A single session-owned
tracker covers every non-Steam shortcut in Steam's list, WSGM's and the user's alike, on every local
volume. It publishes one of three states per shortcut (available, library missing, files missing)
from the files and never stores them. It supersedes the automatic pruning recorded above: missing
content no longer removes card entries, cached titles or Steam shortcuts, and a scan offers removal
as an ordinary unticked choice. A drive letter never identifies a card; a card is its manifest UUID
or Steam marker content id read through its volume GUID, and a literal path is bound per shortcut to
the card it was found on. Repair library and Use this card are immediate commands rather than staged
Apply actions. See [shortcut availability](game-library.md#shortcut-availability).

**Game Tools is a routed page backed by one WSGM-owned manifest (2026-10-30).** Issue #218 adds
per-game tools, starting with OptiScaler. The game menu's "Game Tools…" opens a routed Big Picture
page rather than a nested menu, because a tool needs the detected program, upscalers, anti-cheat,
versions, a proxy name and settings in one view; the Overlay has the same page over the same
service. OptiScaler is downloaded from its upstream GitHub release when the user installs it, with
its published digest required, and WSGM never redistributes it. WSGM states it is not affiliated
with OptiScaler. Every change is a journaled transaction recorded in WSGM's own `game-tools.json`:
WSGM removes only files it wrote and whose hash still matches, restores what it backed up, and
refuses any file it cannot classify, including another mod or a copy of the tool installed outside
WSGM, which only an explicit, confirmed replacement may take over. Install waits for an explicit
acknowledgement when anti-cheat is found. See [Game Tools](game-tools.md).

**WSGM writes Steam shortcuts through the running client (2026-09-22).** This reverses the rule
recorded after the September 2026 launcher trials, when CEF shortcut-management calls destabilized a
live Steam session during an attended investigation
([evidence](packaged-game-launcher.md#evidence-the-attended-trials-of-september-2026)). The Game
Library needs to create shortcuts, and the alternative, editing `shortcuts.vdf` offline, requires
Steam stopped, a backup, and preservation of every other entry, which is a worse thing to get wrong.
The reversal is narrow and comes with the rules that make it safe: one write at a time with a settle
between them, never in parallel; a new id confirmed by a before/after diff of Steam's own library,
which is the authority over what the call returned; and an unconfirmed or ambiguous result stops the
run and is never retried, because the entry may already exist. If Steam is not running, the importer
refuses rather than falling back. CEF is still barred from diagnosing packaged games.

**The packaged-game launcher offers two explicit input modes (2026-09-14, shipped 2026-09-22).**
`src/WSGM.PackagedLaunch` delivers [#48](https://github.com/KillerPixelCrew/WSGM/issues/48). Steam
integration for single-player games uses the overlay and input bridge that Moonlighter's attended
trial established. Controller-only mode switches VIIPER to its Xbox 360 target without custom game
injection. Valve controller users could therefore lack controller support for multiplayer games on
this route, which the maintainer first accepted. After
[#295](https://github.com/KillerPixelCrew/WSGM/issues/295) (2026-12-18) a controller-only session
holds the Steam Input lease and WSGM carries external non-Xbox controllers into the Xbox 360 target;
see [external controllers](packaged-game-launcher.md#external-controllers). Controller-only must not
silently enable the injection route. Neither mode carries a general anti-cheat compatibility
guarantee. The choice is per title on the import page, where a multiplayer title reaches the
injecting route only by an acknowledgement the backend enforces.

**Xbox imports select a launcher by runtime (2026-09-14, shipped 2026-09-22).** The Game Library
delivering [#47](https://github.com/KillerPixelCrew/WSGM/issues/47) identifies UWP/AppContainer
versus packaged Win32/GDK and selects the corresponding route in `src/WSGM.PackagedLaunch`. Both are
packaged; an Xbox source or WindowsApps path does not determine the runtime. Moonlighter required an
AppContainer IPC/input bridge and CoreWindow correction. PowerWash Simulator 2 worked by injecting
Steam into its AAM-created launch helper early and letting Steam follow the game child. This
automatic technical routing remains separate from the user's explicit Steam-integration versus
controller-only choice. Unknown classification must not silently enable injection. See
[the packaged-game launcher](packaged-game-launcher.md) for what was built and the evidence it rests
on.

**ES-DE browses the ROM folders and starts emulators itself (2026-11-17).** Emulator Manager
installs ES-DE and writes its systems, its ROM folder links and its ROM folder setting from the ROM
sources, the installed emulators and the System defaults. ES-DE runs each emulator directly with
WSGM's own launch arguments; WSGM's launcher and the Steam Input lease apply once, to ES-DE's Steam
shortcut. This adds no launch path and no launcher mode. The accepted cost is that ES-DE's scanner,
not WSGM's, decides what it lists, and WSGM's pre-launch checks do not run for games started there.
A ROM folder's Steam choice is Library Importer's source switch, not a second setting.
[Game Library](game-library.md#es-de) holds the mechanism.

## Devices and plugins

**Plugin categories share common contracts.** Independent extensions use the MIT common SDK. Native
handheld integration is a directly linked library, not a plugin category, and the common host
refuses `wsgm.device`. Category multiplicity is host policy. Trusted in-process execution remains
the initial model, with no claim that loading or permission declarations provide a sandbox. The
slices and ownership boundary are described in [common plugin contracts](plugin-system.md).

**Graphics drivers are independent of the handheld.** Variable refresh, sharpening, colour and
latency belong to the GPU driver and also work on machines with no handheld definition. Intel,
NVIDIA and AMD now use the directly linked LibGPUDriverInteract library. Matching adapters run by
default unless explicitly disabled. Each publisher has its own capability router and profile key; it
is never merged into the native handheld router. The common `wsgm.gpu` category remains available
for third-party contributions, while retired first-party vendor packages are refused. Variable
refresh keeps its typed profile value. Mechanism in
[common plugin contracts](plugin-system.md#graphics-packages-wsgmgpu).

**WSGM is not a controller remapper.** Native OEM button facts belong to LibHandheld and action
policy belongs to WSGM. The closed `OemAction` vocabulary has no authoring UI on purpose. Every
handheld on the market today maps cleanly onto a Steam Deck controller with no buttons or functions
left over, so a rebinding surface would answer a problem no supported device has while making WSGM
responsible for input policy that belongs to Steam. The one button left over, the Xbox Ally's
Armoury Crate beside its Xbox and Library buttons, is marked as the companion-application button and
opens the WSGM overlay by default (maintainer, 2026-09-26). See
[device runtime](device-runtime.md#physical-input-oem-controls-and-haptics).

**A Steam Deck's own pad is never emulated (2026-10-20).** On a Steam Deck the Steam Deck target is
the physical pad itself, so WSGM takes nothing: no virtual pad, no HidHide entries, no Neptune
mapping, IMU or haptic writes. Steam drives the pad as it does without WSGM. Choosing Xbox 360 or
DualShock 4 takes the pad, hides it and emulates the chosen controller as on every other handheld.
The choice follows the profile like any other target, so a game profile can cross the boundary and
WSGM hands the pad over in either direction (maintainer, 2026-10-20). See
[device integration](device-integration.md#wsgm-owns-the-cloak).

**The frame limit and the refresh rate are separate controls (2026-11-03).** The frame limit is a
cap and changes no display state. The refresh rate is a second slider limited to the rates Windows
lists for the mode, written as a Windows mode change. This replaces the unified row whose slider
changed meaning with the cap, the pairing strategies, and holding any whole rate through the Arc
Sync Custom profile (maintainer, 2026-11-03). See
[power and display](power-and-display.md#refresh-rates-what-a-panel-advertises-is-not-what-a-driver-accepts).

**Visibility is decided at start (2026-10-21).** Nothing is hidden at runtime: a control that is on
screen stays there for the session, whatever its value or the outcome of a write. Each service
settles what it can as it starts: it reads a readable setting, and writes a write-only one's neutral
value (curve offsets and undervolts at 0) and publishes it. A setting the firmware refuses outright
during that start (SMU "unknown command" or "failed", or a nonzero Intel OC mailbox status) is not
offered. A refusal of a later write is answered as unsupported, leaves the control in place and is
remembered per processor and BIOS, so the next start hides it from the first frame; a BIOS update
forgets the record. A slider without a known value stays visible as "Unknown", resting at 0 where
its range includes 0. Writes are never gated on readback (maintainer, 2026-10-21). See
[device integration](device-integration.md#shared-controls-and-profiles).

**Claw chord suppression retains the working state machine (2026-10-01).** The incomplete firmware
sequence cannot be handled by ordinary shortcut remapping. The orphan-only rewrite opened Game Bar
alongside WSGM. The maintainer directed restoration of the implementation before `24368aef` and
provided the working `BlockWinG.zip` PoC. Preserve interception of G down and orphan G up, target
repeat/release state and the synthetic Win release. Details are in
[device integration](device-integration.md#claw-oem-chord-suppression-also-runs-on-desktop).

**Device Lab drives hardware for an attended tester (2026-09-24).** The attended wizard may change
machine state directly: HidHide's allowed-programs list, a PawnIO install and reviewed native device
commands. Changes are recorded before dispatch, restored and confirmed by the tester; uncertain
writes are never retried automatically. Crash recovery handles unfinished sessions. Its knowledge
records are evidence, not runtime drivers. Production support comes from a native LibHandheld
contribution. AllyXLab was retired on 2026-09-25, once the wizard covered it.

**Intel power limits can go through IPF (2026-11-01).** Where Intel's Innovation Platform Framework
is installed, the power-limit path offers IPF beside the firmware path and PawnIO. WSGM opens IPF's
elevated client session and requests PL1/PL2; IPF applies them through its own Intel-signed driver,
so no driver blocklist or Memory Integrity change is needed, and closing the session releases the
request. IPF stays running on this path and off on PawnIO (and on the Atlas firmware path), where it
fought the limits. On the Atlas this held 45 W sustained under OCCT where the firmware path fell to
35 W, but 45 W kept the APU at its temperature limit, so the Atlas PL1 maximum stays the firmware's
40 W on every path and it has no Extreme Power preset. IPF arbitrates and the lowest request wins,
so the path never exceeds what Intel's own policy asks for. Evidence is in the Atlas
`PROVENANCE.md`.

**KX is removed again; the Atlas firmware path holds Manual (2026-11-01).** KX and its HwRwDrv
driver are gone from LibHandheld, setup and the WSGM payload, and setup no longer forces Memory
Integrity or the driver blocklist off for any model. Intel handhelds keep the choice between their
firmware path (Atlas EC, Claw WMI) and PawnIO MSR 0x610; a model without a firmware path has only
PawnIO and shows no choice. PawnIO cannot write the MCHBAR mirror, so on the Atlas every limit write
on every path selects Manual again, the firmware path rewrites the Manual profile and selects Manual
every three seconds while Manual is held, and Intel's IPF service stays off on both paths while WSGM
owns the limits. The Claw keeps IPF off only on PawnIO. Evidence is in the Atlas `PROVENANCE.md`.

**Intel power limits have selectable paths (2026-10-31).** Every Intel handheld offers its firmware
path where it has one and PawnIO MSR 0x610, in both the Overlay and Steam Quick Access, stored
globally. On the Atlas the firmware path lagged in games and Intel's IPF service kept lowering
MCHBAR PL1 to 35 W, so the PawnIO path disables and stops IPF while selected and restores it
afterwards. This entry briefly brought KX back as a third path; the entry above removes it again.

**Device Lab and KX are removed (2026-10-28).** Device Lab, its tests, publishing scripts and skill
were deleted from the repository. Hardware evidence is gathered in attended sessions and recorded in
the family `PROVENANCE.md` beside the LibHandheld code it supports. Handheld Companion's KX helper
and its blocked HwRwDrv driver were removed too: Intel package power limits and OC-mailbox settings
use the signed PawnIO IntelMSR module. Only MSR 0x610 carries power limits, so the MCHBAR mirror is
left as the firmware set it, and Intel GPU clock control is no longer offered.

**Handheld Companion is the Ally plugin's primary reference, buttons included (2026-09-25).** The
ROG Ally plugin was first built with HHD as the authority for buttons, because HC's button handling
had been reported buggy. WSGM runs on Windows, and HC 1.3.1.6 is the reference that ships and is
used on these devices under Windows, so its event semantics now lead: 0x93 is a separate Library
control and 0xA7/0xA8 are M2 press and release. HHD stays the cross-check and the source for what HC
does not do. HC's controller tables are sent as HC sends them, even where they differ from HHD's: an
Xbox Ally X refused the HHD-layout set. An attended hardware observation beats both. The per-fact
record is `external/libhandheld/src/LibHandheld/Families/RogAlly/PROVENANCE.md`.

**WSGM owns HidHide's cloak (2026-09-28).** WSGM used to treat the cloak switch as a prerequisite it
only read, and Handheld Companion's uninstaller turns it off. Anyone who removed HC would then run
WSGM with no virtual pad and Steam on the physical controller, and nothing would say so. Controller
management turns the cloak on when it is off, and every exit, handoff, update and uninstall path
turns it off again after WSGM's entries are removed. Sleep and fault recovery keep the pad hidden,
because WSGM takes it again at once, with a 20-second active-time limit if nothing comes back. WSGM
closes, the original controller comes back; nobody is stranded on a hidden pad. Other owners'
entries are still never touched. Evidence is in
[device integration](device-integration.md#wsgm-owns-the-cloak).

**WSGM handles the power button where the device can read both edges (2026-11-01).** #21 asked for
SteamOS's behaviour: a short press sleeps, a hold opens the power menu. It was closed as a dead end
after #116 found the Claw 8's button to be an ACPI fixed-feature button that Windows reports with a
press edge only. The Atlas 8 proved other models differ: its Intel HID Event Filter exposes a
Portable Device Control collection with press and release as they happen, while Windows' own path
sees a short press only after release and drops some quick taps, which is why the stock Atlas seemed
to react only to a hold. The button is therefore a LibHandheld `Power` control published by a source
that reads both edges, not a remappable OEM control, and WSGM takes Windows' power-button action and
slide-to-shut-down screen over only while that control is published, restoring both when it goes,
when WSGM stops and from every recovery path. A hold opens Steam's power menu in Game Mode and the
overlay's on the desktop. On supported devices, a Game Mode short press always runs Steam suspend;
the choice on both Power pages configures the desktop action. Sleep on a Modern Standby machine
enters standby through the display, because every Windows sleep call hibernates there, and Steam
suspend runs Steam's own flow with its PC suspend suppressed before WSGM sleeps. Models whose button
cannot be read keep Windows' handling. Mechanism in
[power and display](power-and-display.md#the-power-button).

**Firmware updates run inside WSGM (2026-12-18).** A model whose maker publishes firmware feeds gets
a Firmware updates page: Device > Info in the overlay and a subpage of Steam's Power settings.
Nothing is checked until the page opens, and every install needs the user's confirmation of the
exact version, AC power, 30 % battery, no running game and an elevated WSGM. Controller firmware is
flashed by LibHandheld while the device runtime is stopped. A BIOS is applied by the maker's own
signed installer, which WSGM downloads, checks and starts. WSGM ships JieLi's closed
`JL_upgradeUtility_x64.dll` for the Atlas controller flash, because users uninstall Predator Sense
and a native port of the DFU protocol would risk the controller. The updater needs device
integration, since a flash is a hardware write.

## User interface

**Only the boot movie is replaceable (2026-09-28).** Issue #43 asked for a toolkit primitive to play
SteamOS's suspend animation on Windows. The Windows client turned out to honour
`config\uioverrides\movies` through its generic override route, so no primitive is needed and #45 is
file, catalog and choice work. The suspend movies are overridable too, but they play only in Steam's
own suspend flow, which nothing on Windows drove then: the Claw 8's power button delivers one press
edge and no release (#116). The power button's Steam suspend choice (Devices and plugins) now drives
it on a model whose button WSGM can read. #45 offers the boot movie alone, under the name the bundle
asks for on Windows, `bigpicture_startup.webm`, not Animation Changer's `deck_startup.webm`. The
movie is copied, not linked. Content and choice are kept apart so a shuffle and a return to Steam's
own never touch the downloads, and the choice is applied before Steam starts because the client
caches the lookup for the life of the document.

**A Windows power profile is offered only when there is a choice (2026-09-28).** A machine whose
Windows installation has one power plan showed a dropdown with one entry in the overlay's Power page
and on Steam's Performance tab. Both now show the picker only when Windows enumerates more than one
plan: the overlay hides the section and its pin, and the Steam row publishes no options, which is
how a processor with one kind of core already hides its row.

**Overlay glass uses one live compositor backdrop (2026-09-24).** A reusable Avalonia attachment
owns a native companion window behind the Overlay and applies one 8-pixel blur to shared desktop
visuals. Settings > Quick Access adjusts it from 0 to 60 pixels. Its panels contribute translucent
tint, so nested groups do not repeat the blur. The Windows Transparency Effects preference does not
control this path; an unavailable compositor attachment leaves the Overlay opaque and readable. The
backend's private DWM exports are an explicit compatibility risk. The Claw confirmed the separate
sample and integrated Overlay over Steam and a game with no noticeable frame-time change. Details
are in `src\Avalonia.LiveBackdrop\README.md` and `docs\overlay-and-input.md`.

## RTSS lifetime

**RTSS starts with WSGM and stays running (2026-10-03).** Enabled integration probes immediately,
starts only the verified executable when it is absent, and restarts a discovered or started process
after its exit. The session poll remains active without a performance UI. There is no restart
cooldown; the one-at-a-time session refresh owns the launch and its 10 s initialization settle.
Disabled integration never launches or writes, and WSGM never kills RTSS. An unresolved game
executable holds only the frame limit; the overlay level applies through the global profile
meanwhile. Details are in [RTSS integration](rtss.md#wsgm-starts-rtss).
