# Overlay surfaces and the input stack

How WSGM's fullscreen sheet works: its layout and navigation, the in-window utility, keyboard and
power-menu surfaces, the controller and raw-touch input stack, and the findings that shaped them.
Styling and headless rendering are in [UI mechanisms](ui.md). The
[Steam Input lease](steam-input.md) and the [device runtime](device-runtime.md) document their own
integration boundaries.

The sheet and Game Mode taskbar open on Windows' primary display, independent of the cursor or
foreground window's monitor. Each new surface resolves the current primary display, so the selected
Game Mode layout determines placement after a display switch. If no primary is available, placement
falls back to the summoning window's display, then the surface's display or first screen.

## Code ownership and an open/close cycle

All paths below are under [`src/WSGM`](../src/WSGM). The [repository source map](source-map.md)
covers the other executables and libraries.

| Owner                            | Entry files                                                                                                                                                                                                                                                  | Responsibility                                                                                                                                                                                                                                                                                                                                                                                              |
| -------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Resident composition             | `Shell/Session/ShellSession.cs`, `Overlay/OverlaySources.cs`                                                                                                                                                                                                 | Supply the session's services; the window borrows them. `SimulatedDeviceOverlaySource` and `SimulatedGraphicsOverlaySource` provide preview publications.                                                                                                                                                                                                                                                   |
| Overlay lifetime                 | `Overlay/OverlayController.cs` and `.Lease`, `.Requests`, `.Apps`, `.Taskbar`, `.Keyboard`, `.Notes`, `.Power`, `.Programs`, `.Hotkeys` partials; `OverlayActivation`, `QuickAccessPinStore`, `OverlayPowerState`, `OverlayOpenApps`, `OverlaySheetServices` | Lifetime and summon, capture claims, Steam Input claims, close deferral, focus return and pending-operation cancellation. The owners hold the hotkey, chord and edge swipes; the pin list and its saves; Keep awake, the idle timeouts and the Windows policies; the Open apps strip; and how each sheet connects to the session services.                                                                  |
| Window and routes                | `Overlay/OverlayWindow.axaml`, `.axaml.cs`, `.Navigation`, `.Workspace`, `.Rail`, `.Placement`, `.Surfaces`, `.Header`, `.Sources`, `.Device`, `.Pins`                                                                                                       | The shell: header, destinations and section rail, workspace selection, navigation and Back, live-refresh coalescing, surface and placement hosting, and the borrowed sources it refreshes from. `OverlayPage.cs` holds stable page identities; the `SubViews` table declares each page's host, parent, availability, entry and leave, and the pin id of a section that pins as a card.                      |
| Capability presentation          | `Overlay/DevicePages.cs`, `DevicePage`, `DeviceGroup`, `DeviceRow`, `DeviceGroupRenderer.cs`, `DeviceRowFactory.cs`, `DevicePageView.cs`                                                                                                                     | Describe each Device, GPU, performance and pinned page from the snapshots, draw it with one keyed renderer, create each row with the commands of its device, graphics or performance source, and show the missing-prerequisites banner.                                                                                                                                                                     |
| Destination pages                | `Overlay/SteamLibraryPage`, `LaunchFixesPage`, `SystemToolsPage`, `PerformancePage`, `StoragePage`, `DisplayPage`, `AboutPage`, `PluginsPage`, `PowerSessionPage`, `PowerWakePage`, `PowerTimeoutsPage`, `PowerActionsPage`                                  | One view per Steam, Tools and Power section, owning its controls and handlers and raising its requests; the controller subscribes to the page that raises one. `OverlayPowerEditors`, `WindowsPolicyRows` and `PowerActionConfirms` fill and confirm rows on the Wake, Idle timeouts, System, Session and Power pages.                                                                                      |
| Quick Access pins                | `Overlay/QuickAccessPins.cs`, `QuickAccessPin.cs`, `DevicePins.cs`, `ProgramsView.ResolvePin`, `HotkeysView.ResolvePin`                                                                                                                                      | Each pin source resolves its own ids to a title, availability and control: action rows and section cards, programs, hotkeys, and Device, performance, graphics and composite view groups.                                                                                                                                                                                                                   |
| Utility and content presentation | `Overlay/StatusPanel.cs`, `RadioPanel`, `AudioPanel`, `EjectPanel`, `KeyboardPanel`, `ServiceSubView.cs`, `OverlaySubView.cs`, `OverlayProgress.cs`                                                                                                          | Own transient presentation, nested navigation and subscriptions. `ThemesView`, `AnimationsView`, `SoundsView`, `ArtworkView` and `GameLibraryView` borrow durable services. A level that shows running work registers it with `ServiceSubView.SetLiveContent`, so a publication that changes only the progress updates its `OverlayProgress` in place and only a change to what the level draws redraws it. |
| UI input                         | `Input/SdlGamepads.cs`, `GamepadService.cs`, `GamepadNavigation.cs`, `FocusSearch.cs`, `Overlay/OverlayInput.cs`                                                                                                                                             | One SDL owner, UI sampling, edge/repeat decisions, focused-control dispatch and navigation.                                                                                                                                                                                                                                                                                                                 |
| Managed input                    | `Shell/Controller/ControllerManager.cs`, `ControllerForwarding.cs`, `UiCaptureState.cs`, `Input/ManagedControllerRouter.cs`, `ManagedUiPad.cs`, `ControllerOutputRouter.cs`                                                                                  | Publish managed pad state to UI and suspend/resume game forwarding around capture. Physical transport and firmware interpretation belong to LibHandheld.                                                                                                                                                                                                                                                    |
| Touch activation                 | `Overlay/RawTouchInput.cs`, `TouchSwipeMonitor.cs`, `EdgeSwipeRecognizer.cs`                                                                                                                                                                                 | Observe digitizer reports, recognize one gesture, and request an action without intercepting the desktop input stream.                                                                                                                                                                                                                                                                                      |
| Rendering support                | `Controls/`, `Themes/`, `Avalonia.LiveBackdrop`                                                                                                                                                                                                              | Shared editors, focus and color tokens; one native backdrop per overlay window. See [UI](ui.md) and the [backdrop API](../src/Avalonia.LiveBackdrop/README.md).                                                                                                                                                                                                                                             |

An activation reaches `OverlayController.ShowOverlay`, which cancels any obsolete close/return,
records the foreground target, requests the applicable Steam Input claim, and opens the window over
its supplied services. The capture claim pauses managed-controller forwarding separately from the
Steam Input claim. `OverlayInput` attaches one navigation owner; utility panels and text entry reuse
that owner and the same native window. A changed service publication reaches the dispatcher and
updates retained controls, with pointer gestures and modal input protected from replacement.

Back first gives the active surface or nested editor a chance to consume it, then follows the
section/rail/home route. Final dismissal defers native closure for 150 ms. The close path detaches
navigation and view subscriptions, releases capture and the named Steam Input claim, and disposes
the backdrop. Explicit app switching waits for closure and the lease handoff before returning to the
chosen HWND/PID. Reopening or another action cancels an obsolete return. Closing a borrowed view
never disposes the session's radio, storage, library, theme or graphics owner.

The corresponding seams are exercised under `tests/WSGM.Tests/{Input,Overlay,Shell}` and
`tests/WSGM.UiTests`. Those tests use synthetic state and do not establish live controller routing,
Windows focus, touch timing, Steam behavior or compositor output.

## The quick access sheet

`OverlayWindow` covers the summoning application's display. It requests a transparent Avalonia
window and owns one `Avalonia.LiveBackdrop` attachment while open. A native companion window
directly behind it draws the live desktop through DirectComposition with an 8-pixel Gaussian blur by
default. Settings > Quick Access adjusts the radius from 0 to 60 physical pixels, and a config
reload updates an open sheet without creating another backdrop. The command-deck palette supplies
the translucent glass tint; a failed or unavailable attachment leaves an opaque canvas. The
compositor path works with Windows Transparency Effects disabled on the tested Claw. The fixed
top-right Close control is the touch dismissal path. Closing preserves the 150 ms touch-promotion
grace and the synthesized-mouse filter. No exposed game strip or global tap-outside observer
remains. On 2026-09-24 the maintainer confirmed the integrated Overlay over Steam and a game on the
Claw, including bright/dark readability and no noticeable frame-time change. Battery-saver behavior
and physical touch still need attended validation for issue #114.

The backdrop retains individual DWM window surfaces in desktop stacking order and applies the blur
on the display-owning adapter. It keeps full source dimensions and positions/clips those visuals
through DirectComposition, including during the opening slide and at fractional desktop scaling.
Initialization and failure state are recorded in `wsgm.log`.

The fixed header carries the WSGM context, utility controls and status. Horizontal tabs select Quick
access, Steam, Device, Tools or Power. Each destination has a persistent 240-DIP section rail beside
a controls pane that fills the remaining width; both scroll independently. The workspace supports a
980 × 640 DIP floor and a shared maximum width, and desktop scaling is capped to keep that minimum
usable. Close, the header and the bottom app/tray rail stay outside the scrolling workspace.

Steam offers Library and Per-game launch fixes; Tools offers System, Performance, Storage, Display,
Plugins, CSS Loader, Video Switcher, Sounds, Steam Artwork Changer, Library Importer, Keyboard and
About, with feature-dependent entries hidden when unavailable; Power offers Wake, Idle timeouts,
Power and Session. Those sections open directly beside their rail rather than behind a category
menu. Device has an Overview plus sections derived from the current descriptors. Windows power
schemes and Performance stay available without device integration. Device > Power adds AC/battery
assignments and presets when available; Controller keeps glyph selection and explains unavailable
output.

Two Windows machine policies sit on the overlay, not in WSGM Settings, because they change Windows
rather than WSGM: "Never show UAC prompts on this PC" on Tools > System and "No lock screen after
standby" on Power > Wake. Each runs the existing elevated one-shot (`--set-uac-silent`,
`--disable-lock-on-wake` and their restores), re-reads Windows afterwards, and shows read-only on a
preview surface. These policies and the idle timeouts are read on a worker, so the sheet opens
without waiting on Windows: the values fill in a frame later, and until then the timeout badges show
"—" and the switches stay disabled.

Quick access holds pinned actions, complete sections and plugin widgets. `AppConfig.QuickAccessPins`
stores stable action and section IDs. A pinned action invokes the same handler as its source. A
Device group such as Fans or Charging has one Pin section action in its heading; X, right-click and
touch hold inside a group target that group, including its nested editors. Pinned controls use the
source renderer and keep active drafts through a value refresh. An unavailable section stays
removable. The Game Mode / Desktop switch (`home.desktop`) is always pinned first: configuration
normalization restores it and a toggle never removes it.

On the desktop, Open apps and tray icons share the sheet's bottom rail. In Game Mode the taskbar
owns them, so the sheet hides that rail, Y closes the sheet and opens the taskbar (the footer says
"Open windows"), and the sheet reads the windows once instead of every second.
`AppSwitcherViewModel` reconciles window chips in place, so a refresh does not replace the focused
chip. Y cycles to the next window; X on a tray icon opens its context menu. Process and window
enumeration runs off the UI thread, and only its detached snapshot returns to Avalonia.

## Game Mode taskbar

A swipe up from the bottom edge in Game Mode, or the handheld's taskbar button, opens
`TaskbarWindow`: a slim strip with Start, the open windows and the tray icons, and nothing else.
Wi-Fi, Bluetooth, audio, eject and other status stay in the sheet and Steam's Quick Access. On the
desktop Explorer's taskbar keeps the edge and the button opens the sheet on Open apps instead.

- The strip shows the same `AppSwitcherViewModel` the sheet's Open apps rail uses, so window
  activation (`PickWindow`, preserving HWND and PID through Steam), tray clicks and context menus
  run the same code. Each window chip has a Close action, also X on a focused chip, which posts
  `WM_CLOSE` to that exact window so the application can save or confirm; nothing is terminated and
  Steam's own window offers none.
- Start lists the programs from `IProgramsSource.ReadState` with their icon, name and status.
  Choosing one launches or focuses it through `ActivateAsync` after the bar has closed, as the
  Programs page does; an entry that can do neither opens its editor on the sheet's Programs page,
  and Manage programs opens that page. Opening the sheet replaces the taskbar and returns to the
  window the taskbar opened over.
- The window covers its display. The dimmed area above the strip is the tap-to-close target, so a
  tap there never reaches the game. Back, Escape, a touch or pen swipe down of 48 DIPs that is
  mostly vertical, picking a window, launching a program or a plain tray click dismiss it, after the
  same 150 ms touch grace as the sheet. While Start is open, focus stays in it and Back closes only
  the menu.
- The taskbar holds its own Steam Input lease owner and capture claim (`taskbar`), disarms the edge
  recognizer while open, and restores focus to the window it opened over unless an activation moved
  it. It never shows together with the sheet.

## Sections, nested pages and navigation

The session remembers each destination's selected section across tab switches and window reopen.
Rail selection and keyboard/controller focus are independent: moving focus to a peer does not change
the selected controls. Right from a rail row selects that section and enters its controls. LT/RT and
LB/RB switch destinations with wrap. The one exception is Tools › Emulators: while it is open, LB/RB
switch its five views (`GamepadNavigation.ShoulderTabs`) and LT/RT still switch destinations. An
open utility, keyboard or power surface confines input to itself; see "In-window surfaces" below.
Re-summoning an open sheet returns to the selected section. An ordinary focus or activation change
leaves the current page intact.

B, Escape and the header Back button share one route. From primary controls, Back focuses the
selected rail row; from that rail, Back returns to Quick access; at home, Back dismisses the sheet.
A deeper editor pops one level and restores its invoker, so the Wake-lock list returns to Wake and
the Card Manager to Steam library. Switching destination unwinds nested views, then restores the
remembered primary section.

`OverlayNavigation` owns stable routes and section IDs. `OverlayWindow`'s `SubViews` table declares
the host, parent, entry and teardown for nested pages, the Device section and GPU pages included.
Steam, Tools and Power have no root page: their rail sections have no parent, and a page opened from
a section names that section. A page asks the window to open a nested page; a pinned copy asks from
Quick access, so the window selects the page's section first. Add a nested page through that owner,
so Back, DefaultFocusTarget and leaving the destination agree. Pages are in-window controls, while
selector popups keep their owning ComboBox as the controller target. The fixed Back control stays
reachable when the content scrolls.

## Device sections, performance profiles and lighting color

Shell always publishes the shared Power, RGB, Controller and Info pages (`DeviceSections`), before a
descriptor set arrives and with integration off too, followed by the sections a plugin declares. It
gives every row one of them where it projects the row: a capability its publisher left unplaced goes
to the page of its role (`CapabilityRowProjection.DevicePageFor`; OEM buttons to Controller, generic
controls and readings to Info), the graphics package's variable refresh row to Power, each
host-owned row to the page in its `DescriptorRow.SectionId`, and the performance rows to
`PerformanceOverlaySnapshot.SectionId`. The Overlay draws pages only from that publication, so there
are no WSGM-owned fallback pages and no rules folding them into declared ones. The Device root is
the one Overview.

The rail lists a page while it draws something, and its badge counts the rows it draws:
capabilities, host rows, the performance rows other than the per-application switch, and on Power
the Windows plan, power assignment, manual power and processor core controls.
`OverlayPage.DevicePluginSection` carries the open section's id in the route rather than adding an
enum value per section. Rows are grouped under declared category headings in sort-then-snapshot
order, with full-width folding groups stacked vertically. The SDK's closed prominence and pairing
hints guide presentation without allowing plugin markup. A section that vanishes while its page is
open renders a plain "no longer available" line, and a page whose section the snapshot no longer
publishes returns to the Device root. Device sections and the GPU page are sub-views of the one
`DevicePageView`: entering one draws its description, and leaving releases the glyph sample lease
and draws the page beneath.

Each page is a description built once per refresh (`DevicePages`): an ordered list of groups, each
with its pin id, title and pin title, fold policy, rows and nested groups. Shell owns the split into
groups (`DeviceOverlayGroups`), including the Power page's lead limits, fan group and titles and the
Controller page's leading configuration. The Overview is the per-application toggle above the Power
page's groups; the pin chooser and Quick Access read the same groups. `DeviceGroupRenderer` turns a
description into controls and keys what it drew by group id: an unchanged group refreshes its rows
in place, a changed one is rebuilt alone, and nested groups in the shared Power fold are matched on
their own. Pinned copies take their `pin:` scope as they are created.

Every pin id is resolved by the source that owns it, once per render and once per pin toggle: an
action row or a Tools section card (`QuickAccessPins`), a program (`ProgramsView.ResolvePin`), a
hotkey (`HotkeysView.ResolvePin`), or a Device, performance, graphics or composite view group
(`DevicePins`). Each resolves to a title, whether its source offers it now and its control. A pin is
offered to toggle while its source offers it or while it is pinned, so a pin whose provider is gone
can still be removed. Tools sections pin as cards under the pin id their `SubViews` entry declares
(`system.notes`, `system.themes` and the others), and a card opens its section.

Tiles fill the two-column grid in pin order. Row mirrors and section cards come from
`QuickAccessPins`; a source whose pin is a tile of its own, such as a hotkey, draws it and
`QuickAccessPins.PlaceTiles` places it among the mirrors.

Quick Access pins saved while Device drew WSGM-owned fallback pages (`section.device.power`,
`.controller`, `.controller-and-motion`, `.lighting` and `.diagnostics`) are read as the
`.configuration` group of the matching shared page, through `QuickAccessPins.CurrentId`.

## Graphics sections

Device > GPU holds the graphics packages' (`wsgm.gpu`) controls directly. Adapter and display
categories are collapsible groups on that page, with their section titles included in the headings.
GPU controls remain available with Device Integration off. A package that has not published any
settings shows a status line; a stopped publisher leaves an unavailable message while core Device
controls remain available.

The rows are the Device destination's own `DeviceCapabilityControl`s: toggles, the debounced slider,
choices and readings, grouped under the declared category headings in measured columns. They are
projected by `GraphicsOverlayBridge` through the same `ToOverlayCapability` as a device row, so an
unavailable row explains itself and cannot be changed, and a row the running game overrides carries
the override marker with Use global. On top of that, a row that applies later says "Applies when a
game next starts" or "Applies after restart", a Global-only row never shows a game override, and a
native per-application row shows the running game's value, which its driver applies at launch. A
write or Use global goes to `GpuCoordinator` through `IGraphicsOverlaySource`; the Device page keeps
showing variable refresh on Power, and WSGM's RTSS frame cap stays the frame limiter, so the
driver's frame rate limit is a row of its own.

Each Graphics group pins to Quick access the way a Device group does: one Pin section action in its
heading, and X, right-click or touch hold anywhere in the group. `GraphicsSectionPins` owns the ids:
`section.graphics.<pluginId>/<sectionId>` for rows in no declared category and that id plus
`.category.<categoryId>` for a category. An id is matched against the current snapshot, never
parsed. Quick access draws a pinned group from `IGraphicsOverlaySource` with Steam Display's rows,
headed by the section and category titles, and refreshes it in place on every `GpuCoordinator`
change, so values, the override marker, timing notes and unavailable reasons follow and commands go
to the coordinator. The Device overview's Quick Access pins list offers the Graphics groups while a
graphics publisher runs, with device integration off too. A pin whose publisher, section or category
is absent stays in `AppConfig.QuickAccessPins` and shows as an unavailable section until it returns.

`--overlay-test` loads no plugin, so it attaches `SimulatedGraphicsOverlaySource`: an Intel-shaped
Graphics section and Built-in display section with a game override, a Global-only row that applies
after restart, a row that applies at the next game start, the frame rate limit and a row unavailable
until variable refresh is on. Its writes change only that object.

Per-application performance profiles are switched on at the top of the Device overview. They are not
a second detector and not a device-plugin feature: `PerformanceOverlayBridge` projects the session's
one `PerformanceService` into closed rows. The value rows sit beside the power controls on the
Device overview and Power page, and under Tools → Performance while Device is unavailable. An
identity-only Steam game stays visible as "executable pending", with its edits stored for that AppID
until foreground observation supplies the RTSS profile. Descriptor and layout identity changes
rebuild the affected rows; value publications update retained editors and readings in place.

Device lighting color opens `DeviceColorView` rather than cycling an opaque integer in the row. The
hue field, RGB sliders and exact `#RRGGBB` entry are staged locally, and only the explicit Apply row
invokes the capability. That is a persistence constraint: the Claw has no volatile RGB path, so a
write on every controller step would wear and repeatedly commit its non-volatile lighting profile.
`DeviceColorSpectrum` consumes Left/Right like a horizontal slider, so Up/Down still move focus.

Brightness is not part of that editor. `lighting.brightness` is one device-wide value, because the
Claw's committed lighting profile carries a single brightness byte for all zones and separate colors
per zone. It renders as its own debounced slider row on the Lighting page; repeating it inside each
zone's color editor claimed a per-zone brightness the firmware does not have.

## Collapsible groups and GPU preparation

Device capability groups, power assignments, manual power, Windows energy plans, performance,
Processor cores, the Overview's Quick Access pins, display and common plugin categories use
`CollapsibleSection` over the native Expander. The title and optional summary form one vertically
centered header block; summary headers have extra height and line spacing. Its focusable header
follows the QAM's folding model: activation toggles the mounted body, Left collapses and Right
expands while the header has focus, and Down enters expanded controls through normal navigation.
Collapsing a focused body returns focus to its header before hiding it. Pinning remains an
independent, vertically centered tack icon button. Its tooltip names the action and its accent color
marks a pinned section. Hidden bodies keep their state and subscriptions but leave controller and
Tab navigation.

Groups start folded, matching QAM. Device, pinned and plugin group expansion is remembered by stable
section identity for the resident session, including Overlay reopen. Unlike QAM's small
cross-session fold file, Overlay state is not written to disk because its capability groups are
transient. Simple utility pages, destructive storage confirmations and deep editors retain their
existing layout and navigation.

Device > GPU renders the typed capabilities published by `wsgm.gpu` packages through the existing
graphics coordinator. Multiple vendors and adapters may coexist independently of Device Integration.
The Device entry shows an unavailable line when no graphics publisher runs. Graphics groups and
their Quick Access pins use the shared folding primitive; there is one GPU capability/profile
backend and no duplicate common-action renderer.

| Surface                                                        | Grouping decision                                                                                                             |
| -------------------------------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------- |
| Device power, thermals and capabilities                        | Fold task/category groups; retain curve and color editors as deep pages.                                                      |
| Windows energy plan, assignments, manual power and performance | Independent folding groups; keep live editor instances during telemetry.                                                      |
| Controller and motion                                          | Stack full-width folds: one configuration group for output and glyphs, then plugin categories.                                |
| Display                                                        | Fold brightness and display-mode controls together.                                                                           |
| Common plugins and GPU                                         | Fold declared categories, retaining normal host action routing.                                                               |
| Quick Access                                                   | Fold whole pinned groups with a separate pin action.                                                                          |
| Audio, Wi-Fi and Bluetooth                                     | Keep the existing utility surfaces and their task tabs; selectors, pairing and credentials remain in their established flows. |
| Storage                                                        | Keep the compact eject action and deep card/format workflows; do not hide destructive confirmations in a folded group.        |
| Wake, timeouts and session/power actions                       | Keep the small flat sets of explicit actions and selectors.                                                                   |
| Themes, animations, sound packs and game library               | Keep browse/detail workflows as deep pages; sound libraries and previews fold as meaningful groups.                           |

## Text entry

Text entry in the panel is a press-to-edit row, never a bare `TextBox`. Every editable name is a row
whose current value stays visible and whose click opens the in-window keyboard through
`OverlaySurfaceStack.RequestText`. A `TextBox` in a panel looks editable but is unusable on a
controller: `GamepadNavigation` skips TextBoxes so the Windows touch keyboard cannot pop, so focus
never lands on one and nothing types. When `OverlaySurfaceStack.RequestText` returns false there is
no way to type at all; report the unavailable keyboard and log it rather than leaving a row that
silently does nothing when pressed. `OverlaySubView.EditText` supplies this behavior for service
pages.

## The on-screen keyboard

Tools → Keyboard holds On-Screen Keyboard. It dismisses the sheet before invoking the current mode's
keyboard: Steam in Game Mode, the existing Windows touch-keyboard integration in Desktop Mode. A
failed request reopens the sheet with a warning. The Steam invocation replays Steam's native
Keyboard action through SteamUiToolkit on the window it observed; it never hands the physical
controller to Steam
([Steam surfaces from OEM buttons](steam-input.md#steam-surfaces-from-oem-buttons)).

## In-window surfaces

Radio, audio, brightness, removable-drive, text-entry and power controls share the fullscreen
overlay window. `OverlayController` creates one `GamepadNavigation` for that window. Opening a
utility surface keeps the overlay capture and input lease in place, and closing it returns focus to
the control that opened it. A transparent shield blocks pointer input to the deck without dimming it
or switching its controls to disabled styles. Keyboard Tab cycles within the surface. Controller
shoulders switch radio tabs and otherwise stay inside the current surface.

`RadioPanel`, `AudioPanel` and `EjectPanel` keep their manager operations, error reporting,
selectors and confirmation flows. Radio scanning ends when the panel is detached, and an unfinished
Bluetooth pairing ceremony is declined before its subscription is removed. Utility panels create no
native windows and acquire no navigation, input capture or lease of their own.

A confirmation opens through `ShowConfirm`: the same utility surface centred in the window rather
than anchored below its invoker, so the whole question and both answers stay visible at the 980 ×
640 floor. The safe answer is focused first and Back cancels. Game Tools asks this way before an
install into a game with anti-cheat, a takeover, a configuration-replacing update and Remove.

### Keyboard and credentials

`OverlaySurfaceStack.RequestText` opens `KeyboardPanel` for an internal text field. The keyboard
stretches across the bottom of the overlay, with four 44-DIP key rows, one-DIP gaps and a single
entry bar. The letter layout keeps typing, Shift, Ctrl, Backspace, Enter and cursor movement nearby.
**&123** opens symbols; **More** holds function/navigation keys and the number pad. Secondary
layouts retain the same height. The normal keyboard fits within 240 DIPs, including its editor, and
long prompts keep their full accessible name and tooltip.

Done returns the text once; cancel leaves the original value unchanged. Its multiline variant
inserts a line on Enter and commits with Done; an optional change callback retains drafts. Notes
uses that full-width surface for its multiline editor. Radio password and PIN entry use the same
keyboard with masked input. The radio panel stays attached below the keyboard, so its pending
pairing ceremony and subscriptions stay alive. Closing the keyboard restores the radio prompt, whose
explicit Cancel action can decline the ceremony.

The editor keyboard includes F1–F12, one-shot Ctrl/Alt/Shift/Win modifiers, latched Caps Lock, and
navigation and editing keys. Ctrl+A/C/X/V, selection and navigation use the local TextBox's real key
handling. Function and system keys raise local key events and issue no Windows shortcuts. The Num
pad view includes the numeric keys, Insert, Print Screen, Scroll Lock, Pause and Menu; Num Lock
switches the numeric keys between digits and navigation. Both views keep six rows with at least
44-DIP key targets, and switching views returns focus to their visible toggle.

The header, Tools and OEM on-screen-keyboard actions are external application requests. They use the
session's Steam or Windows keyboard integration and are separate from internal text editing.
Reopening the overlay cancels a pending external keyboard request, including its deferred-close
wait.

### Power menu

The centred 640-DIP power menu projects the Power destination's action controls into two columns.
Titles, explanations, availability and click handlers come from those same controls, so standby,
hibernate, restart, shutdown, sign-out and the Desktop/Game Mode transition share one handler each.
Restart, shutdown and sign-out keep the same five-second second-press confirmation in both
presentations, and closing the menu clears those confirmations. Focus starts on Keep playing. Back,
the close control, controller X and a repeated menu request cancel without executing a power action.
The window only reports the confirmed action. The controller carries it out through the action the
session gave it, so the Settings Test sheet, `--overlay-test` and headless tests dismiss without
touching the machine.

`OverlayController.ShowPowerMenu` opens the menu from the desktop or from an existing overlay. A new
desktop power surface acquires no Steam Input lease. Cancelling that standalone menu closes its
containing overlay; a menu opened from an existing overlay returns to that deck. `TogglePowerMenu`
treats a repeated request as cancellation. A hold of the handheld's power button on the desktop
opens the menu through `TogglePowerMenu`, and a short press while it is open closes it; the button
capture and Windows' power-button policy belong to `Shell\Power\PowerButtonCoordinator`, described
in [power and display](power-and-display.md#the-power-button). The Power > Power page also carries
the power button's short-press choice, shown only while the button is handled.

### Closure and validation

All temporary controls live in `OverlaySurfaceStack.cs`. Surface closure disables its controls at
once and keeps the 150 ms touch promotion grace, and the containing window keeps its
synthesized-mouse filter. Overlay closure releases all surface contents before disposing their
managers. There is no raw-pointer outside-window hit test and no separate-window activation handoff.
Native file pickers still suspend controller navigation while open, because they own a separate
Windows dialog.

Headless regression source covers safe initial focus, cancellation and invoker focus return,
keyboard nesting and a single commit, credential masking, real editor key handling, numeric-keypad
navigation, 720p/980-DIP/4K-scaled keyboard bounds, shared power actions and confirmation reset.
Execution follows the repository's validation timing unless the maintainer explicitly requests early
tests. Native touch promotion, actual radio/audio/eject actions, desktop/game focus and the Steam
input handoff still require attended checks.

### Explicit choices in nested editors

Library-tab filter modes, category presets, review sources, time units, conditions and SD-card
scopes use labeled ComboBoxes. The option list includes every supported choice and keeps an existing
category preset or unavailable card reference until the user changes it. Selecting a local filter
value updates the staged model in place. A popup selection commits only when the popup closes, so
browsing intermediate values issues no repeated card-library writes. The card manager likewise
chooses explicit Steam-tab and hidden-state values rather than cycling state on an action button.

## Input stack

`Input\SdlGamepads` is the process-wide SDL3 owner with a single event pump. Two `GamepadService`
instances exist while Settings is open, and per-instance pumps would steal each other's hotplug
events. A 16 ms UI-thread `DispatcherTimer` poll produces edge-triggered `ButtonPressed` (with
direction auto-repeat) and full-state `StateChanged` (for chords), feeding `GamepadNavigation` and
`GamepadChordWatcher`. `GamepadNavigation` moves focus through tab order, synthesizes Enter to
activate, mirrors arrow keys with a 250 ms dedupe and skips TextBoxes.

`Overlay\TouchSwipeMonitor` observes the raw HID digitizer (`RIDEV_INPUTSINK`) for four configurable
edge swipes. It registers no mouse sink and consumes no touch input, so the foreground application
still receives its events. `RawTouchInput` owns the one registration per process: its message-only
window reads each report once and hands the decoded primary contact to every subscribed monitor, and
the last subscription to go removes the registration and frees the digitizer data on the UI thread.
The thresholds below live in the pure `EdgeSwipeRecognizer`. Settings exposes each edge binding:

| Edge   | Action                                                                       |
| ------ | ---------------------------------------------------------------------------- |
| top    | opens the sheet                                                              |
| bottom | on by default (`Gestures.BottomEdgeTaskbar`); opens the taskbar in Game Mode |
| left   | sends Steam's installed-client mapping Ctrl+1 (Steam menu)                   |
| right  | sends Ctrl+2 (Quick Access Menu)                                             |

A swipe must start within 2 mm of the edge. The width comes from the digitizer's HID physical
extents, about 22 pixels on the Claw 8. A digitizer that reports no plausible length unit uses 2 %
of the panel axis instead, and the result is clamped to 8–48 pixels. Windows allows a precision
touchpad's first edge-swipe report to land up to 2 mm inside the edge, and the Claw's own digitizer
placed deliberate swipes 10 and 36 pixels in, so the earlier 4-pixel zone rejected real swipes.
Coordinates still map the digitizer's logical range to the primary panel.

Direction is decided once, when the net displacement from the first contact passes 16 pixels, and
that must happen within 400 ms. The contact is admitted when its inward movement exceeds its net
sideways movement; otherwise that edge is dropped and cannot recover. After entry, the swipe
triggers once it has moved 48 pixels inward within 800 ms of contact, with inward displacement at
least twice the net sideways displacement. Only net displacement counts. The previous recognizer
summed every report's sideways change and needed entry within 120 ms; on 2026-09-26 that rejected 8
of 9 deliberate top swipes, because digitizer jitter added up to 170–210 pixels of "sideways travel"
on swipes that ended 15 pixels off their starting column, and a finger resting 125–280 ms on the
bezel missed the entry window. The rule follows Android's back gesture, which judges direction from
net displacement after a slop within 250 ms, GNOME's edge drag, which starts within 20 pixels and
decides at 20 pixels, and HHD, which starts within 2 % and allows 400 ms.

An edge swipe is one finger. A report whose Contact Count exceeds one cancels the gesture until
every finger lifts. A hybrid-mode continuation report, whose Contact Count is zero, is skipped,
because its first slot holds a later contact rather than the primary one. Gesture timing uses the
high-resolution `Stopwatch` rather than the 15.6 ms `TickCount64`.

For calibration, enable Settings > System > Diagnostics > Verbose logging. `Touch edge trace:`
summarizes contacts within 64 pixels of an enabled edge, including starts rejected outside the zone.
Each summary records the first raw and physical coordinates, digitizer ranges, screen geometry, the
start-zone widths, time to the first 2-pixel motion, the 16-pixel entry time, elapsed time, summed
path length and outcome. The digitizer's physical size and Contact Count support are logged once per
device. Output is limited to one summary per contact and 12 per minute, with no per-report logging.
The regression traces in `EdgeSwipeRecognizerTests` are synthetic; the ones modelled on the
2026-09-26 rejections are reconstructions from those summaries, not attended recordings.

Live device and performance publications may request a redraw while a finger or mouse button is
down. The sheet coalesces those redraws and defers them until the routed pointer release has
completed, because replacing a release-mode Avalonia `Button` between its press and release drops
its `Click` and looks exactly like a control that needs a second tap.

The bottom edge's key is `Gestures.BottomEdgeTaskbar`, on by default. It replaced `BottomEdge`,
which opened the sheet on Open apps and was off by default; that key is ignored, so a stored false
from it does not hide the taskbar. While the desktop runs, `OverlayActivation` logs once that the
bottom edge is on but ignored.

On the desktop Explorer's taskbar owns the bottom edge; falling back to the sheet there read as a
regression (device-reported). Left and right always send their keys, including while a game is
foreground, because bringing Steam's menu over the game is their purpose.

## Managed-controller capture and source switching

Each owning top-level WSGM window has a named capture claim, and in-window overlay surfaces keep
that window's claim and navigation owner. The first claim neutralizes the virtual target, nested
claims keep capture active, and the last close resumes game forwarding only after every control the
UI used is released. Sleep, session lock, controller release and source faults share one
forwarding-blocked state, cleared by a successfully created or replaced target, or by
`ControllerForwarding.ResumeForwardingAsync` on wake and unlock. There is no parallel enum of
hypothetical zero reasons: capture, routing admission and target state decide delivery.

WSGM's own navigation reads the managed controller as one more pad. Every sample the plugin
publishes writes its buttons into `ManagedUiPad`, allocation-free, and `GamepadService` reads that
pad on its 16 ms UI-thread poll exactly as it reads an SDL pad, so edges, direction auto-repeat and
chords behave the same and a control already held when a surface opens produces no press. Both turn
their axes into buttons through `UiPadAxes`: the left stick folds into the D-pad at a 16000/32767
deadzone, and a trigger presses at half travel. While controller management is Active the managed
pad replaces only WSGM's own pads in SDL's list, because SDL sees the same hands through them: the
virtual target, matched by the USB vendor and product ID VIIPER gives the target in effect, and the
hidden physical pad that WSGM's HidHide allowlist entry still lets it read, matched by the IDs of
the interfaces the handheld published. External controllers stay readable. A real controller with
the virtual target's IDs, such as a wired Xbox 360 pad while the target is Xbox 360, is left out
too, and while any own interface has no known USB ID every SDL pad counts as own. SDL is still
pumped for hotplug, and the left-out pads go through the ordinary stale-pad release so a chord in
progress on one cannot stay held. `Managed UI pad: own physical controller …` records the set on
each publication. When management leaves Active the managed pad clears its buttons and the UI reads
SDL again.

A VIIPER submission failure is also a target-lifetime event: `DeviceRemove` runs before WSGM forgets
the handle, because the native device object and feedback callback otherwise outlive the managed
bookkeeping.

## Curve editing

A focused `CurveEditor` consumes directions before window navigation, for both Steam's mirrored
arrow keys and SDL input. Both paths use the same semantics (left/right select a point, up/down
change its output), so whichever duplicate arrives first cannot change the result. Shift+left/right
stays the keyboard path for moving an interior point's input. Refused edits log the requested
operation and the current selection instead of appearing dead.

## Findings

### Raw input is observed, never intercepted

Never intercept mouse or keyboard input globally; `TouchSwipeMonitor` is the pattern, raw-input
observation only. The main-app low-level keyboard hook, in `KeyRecorder`, exists only during
explicit shortcut recording, and device-specific interception belongs to its plugin. The overlay
uses explicit dismissal rather than deactivation, because Next-app cycling can deactivate a sheet
that must stay open.

### Avalonia's touch promotion produces a ghost click; the close is deferred 150 ms

Avalonia never marks touch raw events handled, so `WM_POINTER` reaches `DefWindowProc`, which
synthesizes a delayed mouse click (root-caused in Avalonia source). `OverlayController.CloseOverlay`
therefore defers the actual `Close()` by 150 ms, and `OverlayWindow`'s WndProc hook eats
`MI_WP_SIGNATURE`-tagged mouse messages. Removing either brings back ghost clicks that press buttons
in whatever sits under the sheet.

Historical evidence, reference device, 2026-09-01: a promoted click carried `WM_MOUSEACTIVATE` and
raised the sheet above a separate topmost status window one frame after it opened. The old design
suppressed that activation while its peer window was open. Window ownership did not fix it: Avalonia
reassigned `ShowInTaskbar=false` owners to its hidden helper, leaving the windows as siblings in
z-order captures. The in-window surfaces introduced for #114 removed that peer-window handoff, so
those dated captures do not validate the new surface lifetime.

### Avalonia's three-argument DispatcherTimer constructor auto-starts

`DispatcherTimer(interval, priority, callback)` starts the timer. This once made `IsRunning`
permanently true and silently broke every "start if not running" guard. Use the parameterless
constructor, `Tick +=` and an explicit `Start()` wherever `IsEnabled` is consulted.

### The focus-restore target and its suppression must not outlive an abandoned close

Picking an Open apps chip waits for the sheet's 150 ms deferred close and its Steam Input lease
release before activating the destination. The chip keeps both HWND and owning PID: a reused handle
replaces the chip, and activation refuses a changed owner. Reopening the sheet, selecting another
chip or shutting down cancels the pending return.

For a non-console destination, the resident session makes one experimental Steam activation attempt
through `SteamGameWindowActivation`. Steam must already expose exactly one game-overlay window for
that PID; its full GameID string supplies `RaiseWindowForGame`, and WSGM then restores and focuses
the exact selected HWND, even if Steam chose a mod loader's console. This uses the selected window
and Steam's own overlay association directly, rather than guessing an HWND from RTSS's process
identity or Steam's preferred main window. Multiple games do not authorize a fallback to another
process. CEF disabled, unavailable or incompatible leaves ordinary exact-window activation
available.

The call borrows the session's Steam transport and requires a ready SharedJSContext generation. It
has a one-second budget and an in-page expiry check, and involves no launch, subscription, retry or
Big Picture fallback. A timed-out or cancelled call may already have reached Steam and cannot be
recalled, so no later WSGM focus action runs after a cancellation.

`Game return:` logs distinguish completion of the Steam call from verified Windows foreground.
Neither proves overlay rendering or controller routing recovered. The maintainer's successful
Balatro return test is recorded in [steam-cef.md](steam-cef.md); other games and a comparison with
keyboard Shift+Tab remain unverified. The implementation does not reinject DLLs or continuously
force foreground focus.

On close the sheet refocuses the window that was foreground when it opened (`_restoreFocusTo`,
captured in `ShowOverlay`), because an exclusive-fullscreen game sits minimized after the sheet took
focus. The refocus goes through the same `GameWindowReturn` as an Open apps pick, so Steam treats
the game as focused again and opens Quick Access over it rather than behind it; a desktop window has
no overlay to raise and is only focused. `GameWindowReturn` is the one way WSGM brings a game window
forward: launched-window focus uses it too. Reopening the sheet or shutting down cancels a refocus
still waiting on Steam. The refocus fires only in game mode (no Explorer in the session) and only
when no overlay action redirected focus. Every focus-redirecting action sets
`_suppressFocusRestore`: Next-app cycling via `PickWindow`, picking an Open apps chip, activating a
tray icon. That suppression is load-bearing, because the app the user just chose has to stay
foreground.

A close that is cancelled because the sheet is re-shown inside the 150 ms deferral must clear both
fields. A latched suppression would silently disable the refocus for the rest of that sheet's life,
and a stale target would call back a window the user has since left. The fields live in
`OverlayController`, which is why they are reset in the cancelled-close path and not only in
`Closed`.

Panel brightness is available in Tools → Display through the resident session's shared brightness
service. Steam QAM and the Overlay use the same serialized writes and confirmed readback. The slider
stays in place during updates, disables when readback is unavailable, and works with CEF disabled.

The same page shows resolution and refresh for the display the overlay sheet is on. Pickers hold
driver-validated modes, and changing resolution updates the offered refresh rates. A committed
dropdown selection applies the mode and saves it, as Windows Settings does; browsing an open popup
does not. A fresh observation on every display change Windows announces replaces stale choices after
a reconnect, resume or profile change; a change while a popup is open is read once it closes.
Windows Device Control rechecks target identity and driver validation before applying and writes
once. A write Windows accepts is the result and is not read back; a refused one gets one write-back
of the original mode, never a retry. Ambiguous clone sources are unavailable. None of this
establishes physical visibility.

Device provides a manual TDP mode selector when a paired capability is available. Selecting Unified
saves the active global or per-game preference without writing hardware, and later sustained-slider
edits coordinate both limits through the plugin. Advanced mode keeps independent edits. In unified
TDP mode the primary row is labeled TDP and the boost row becomes read-only; switching to split
restores independent editing without changing the observed limits.

Open ComboBox popups keep their owning selector as the controller navigation target even when
Avalonia focuses a popup item. D-pad selection stays inside the selector, and confirmation closes
the popup and restores focus to the selector before another control is activated.

## Display controls

The brightness slider uses the session brightness owner. After one accepted hardware write, that
owner waits up to 500 ms for readback to settle without repeating the write. The percentage stays in
the heading; unavailable or unconfirmed results get a separate message below the slider.

Resolution and refresh-rate dropdowns apply the committed selection directly. Browsing an open popup
does not switch display modes; closing it commits once, and selecting the already active mode does
nothing. Editors are disabled during a mode change, then restored from fresh readback. There is no
separate Apply display mode button. Windows Device Control keeps its route checks, validation and
rollback behavior. Every other overlay dropdown that writes (power timeouts, keep awake, device
choices, device power assignments, manual TDP mode, audio devices and formats) follows the same rule
through `ComboCommit`: a change while closed commits at once, browsing an open popup commits
nothing, and closing it commits the settled choice once.

### Application profiles

Global / Per-application stays in the top bar on every destination. The adjacent profile-list button
opens a scrollable editor for saved profiles, their names, activation executable names and
performance overrides. The name and each activation executable are press-to-edit rows that open the
overlay keyboard, so a controller reaches them; Add process appends a name and clearing a row
removes it. Profiles can be configured while their applications are closed. Disabling preserves
values; deleting requires a second explicit click. See [RTSS](rtss.md) for matching, persistence and
device scope.

## Storage and audio controls

Format SD Card is under Tools > Storage. Card Manager manages tracked libraries and does not offer
formatting. The format picker, target revalidation and erase confirmation are unchanged; Back
returns to Storage.

Audio has separate Channels, Format and Spatial sound selectors in compact labeled rows alongside
volume and endpoint selection, without a card or folding section per selector. Channel choices carry
a complete supported format, preserving the current encoding whenever the selected layout supports
it. Format choices stay within the current channel layout. Spatial Off is displayed as Off. Tools >
Plugins contains only independent common-plugin controls; device and GPU controls stay on Device.
The Plugins entry is hidden when no independent controls remain.

## Hotkeys

Tools › Hotkeys ([`HotkeysView`](../src/WSGM/Overlay/HotkeysView.cs)) keeps key combinations the
Overlay sends to the game in front, such as Insert for OptiScaler's menu or Lossless Scaling's
Ctrl+Alt+S. [`HotkeysService`](../src/WSGM/Shell/Applications/HotkeysService.cs) owns the list in
`AppConfig.Hotkeys`, its edits and the sends. The page keeps only editor drafts, which survive Back
and publications until they are saved or discarded; an unsaved edit is marked on its hotkey and an
unsaved new hotkey is listed as one to finish. Hotkeys are global, not per game.

A new configuration starts with two ordinary hotkeys, OptiScaler menu (Insert) and Lossless Scaling
(Ctrl+Alt+S), which pin, edit and delete like any other. The editor shows the name and keycaps on
top, then the name row (in-window keyboard), Ctrl, Alt, Shift and Win switches, the key picker
grouped like a keyboard, Press the keys… and the press delay. Press the keys… reads the window's own
key events. WSGM cannot tell a keyboard from a handheld's built-in HID keyboards, so it is always
offered. The capture field ignores keys for 300 ms after it opens, because the press that opened it
and Steam's keyboard echo of a controller press arrive then. It takes back focus a navigation key
moved and consumes Enter, Space and Tab; Esc or B cancels. Delete asks with the hotkey's name and
also removes its pin.

A hotkey pins as `hotkey:<id>` and draws as a Quick Access tile with its name and keycaps
(`HotkeyActionRow`, `Keycaps`). X, touch hold, right-click and the editor's heading pin toggle it,
and the Hotkeys section itself pins as a card (`system.hotkeys`). Pressing a hotkey on the page or
its tile closes the sheet through `OverlayController.RunAfterClose`, which here keeps the focus
restore. Once the window has closed and the input lease is released, `HotkeysService.SendAsync`
checks the foreground window with `ForegroundApplicationFilter`: WSGM, Steam, launchers, Explorer
and the shell surfaces are never the game. If something else is in front it brings back the window
the sheet opened over and checks again after 150 ms. With no game in front nothing is typed, and the
hotkey's row and tile say so until the next press or edit. Each send or refusal writes one log line.

### Sending keys

[`KeyboardInput.SendChord`](../src/WSGM/Interop/KeyboardInput.cs) is the one synthetic keyboard
sender; Steam's Big Picture shortcuts (`SendControlChord`) use it too. It mirrors Handheld Companion
1.3.1.6, whose `KeyboardCommands` call GregsStack InputSimulatorStandard's `InputBuilder`:

- One `INPUT_KEYBOARD` per key event, with `wVk` set and
  `wScan = MapVirtualKey(vk, MAPVK_VK_TO_VSC) & 0xFF`; never `KEYEVENTF_SCANCODE`.
- `KEYEVENTF_EXTENDEDKEY` exactly for that list: Numpad Enter (`0x4000000D`), Alt, right Alt, Ctrl,
  right Ctrl, Insert, Delete, Home, End, Page Up, Page Down, the arrows, Num Lock, Cancel, Print
  Screen and Numpad /. Ctrl and Alt are sent extended because the list includes them; Win is not.
- Every key down in press order in one `SendInput`, then the press delay (0 to 5000 ms), then every
  key up in the same order.
- A partly accepted press releases the keys that went down. A partly accepted release sends the
  remaining releases once. The result carries the accepted and requested event counts and the Win32
  error for the log.

Steam reads the scan code, so a record without one does nothing in Big Picture; the scan code above
covers that. Games that read raw input, run above WSGM's integrity level or filter injected input
may still ignore the keys.

## Complete Tools content workflows

Tools exposes CSS Loader, Video Switcher, Steam Artwork Changer and Library Importer through the
same section registry that supplies their entry/leave actions. Themes and movies use shared durable
services with separate browser contexts; artwork has one context per surface over the shared
providers and state store. CEF browsing cannot replace an Overlay detail, and committed changes
publish to the other surface. The importer's current-artwork action nests the Artwork host and
restores the review on Back. Staged import artwork stays separate from immediate artwork writes.

The shared file/folder picker stays in the Overlay and works without Explorer. Its centered surface
has a drives/user-folders rail, an editable current path, a virtualized directory/file list and
fixed Open, Choose this folder and Cancel actions. Enter/A opens a folder or selects a file; Back
cancels. The list scrolls independently so navigation and selection stay reachable in large
directories. WebM import, local artwork, shortcut folders and sound-pack ZIP import use it. Both
frontends borrow the toolkit's file-listing rules; reads run off the UI thread and canceled/stale
results are discarded.

Preview images load near the visible viewport, decode straight from the file or bounded download,
validate dimensions and decode at a bounded size; nothing is cached. Movie and animated-image
details use one explicit WebView2 viewport; all controls stay Avalonia. Playback starts only on Play
and stops when the page leaves. Native content is hidden and paused behind modal surfaces. A failed
decode has a visible error. Setup carries the pinned, Microsoft-signed Evergreen offline runtime and
installs it only when missing; no feature view installs software and uninstall leaves the shared
runtime alone.

Service publications reconcile keyed commands and editors in place. Dropdowns, color drafts, sliders
and focus survive updates. Nested tool levels consume Back before section-rail/home rules; config
changes remove disabled routes and close their transient surfaces. Library pickers use the toolkit's
typed library result, so connection/schema failures remain distinct from a valid empty library.
Theme/profile/movie deletion uses an explicit confirmation and preserves failure context.

Headless captures use explicit backend/media data fakes and establish layout only, not current Steam
or native playback.
