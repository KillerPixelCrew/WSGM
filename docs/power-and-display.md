# Display profiles, power and wake locks

Display profiles finish driver color encoding and bit depth before enabling HDR. When a layout
requests HDR plus output color controls, activation holds that output in SDR during those writes,
then enables the requested HDR once. Output format precedes bit depth. The same ordering applies to
Game Mode entry, Desktop return and recorded recovery, without a 10-bit/12-bit toggle.

This follows the color-before-final-HDR ordering in
[ColorControl's NVIDIA preset application](https://github.com/Maassoft/ColorControl/blob/master/ColorControl/Services/NVIDIA/NvService.cs)
and
[DisplayMagician's NVIDIA override](https://github.com/terrymacdonald/DisplayMagician/blob/main/DisplayMagicianShared/NVIDIA/NVIDIALibrary.cs).

The [GPU-scaled source-resolution editor](scaled-resolutions.md) lives in Settings > Display and
Steam Display Settings. Its vendor catalogs are separate from display layouts and the existing
Overlay/Quick Access active-mode pickers. Those pickers validate driver modes at the current refresh
rate. Their legacy-mode filter uses the pixel count of 800x600, so useful widescreen modes such as
960x540 and portrait equivalents remain available. The active mode is retained even below that
threshold.

What WSGM does with the display and the power state of a handheld: Windows power schemes and
processor policy, device power presets and their assignments, Game Mode display layouts and audio
profiles, muting during screen-off downloads, the keep-awake wake lock, the refresh rate slider, and
variable refresh over IGCL. The established display and wake-lock paths were verified on the
reference MSI Claw. Boot and shell transitions are in [boot and shell](boot-and-shell.md); the frame
limit itself in [RTSS](rtss.md).

Windows Device Control owns the first reusable CCD display-profile primitives. `DisplayTopology`
captures active paths in Windows priority order, identifies monitors by EDID manufacturer/product
and serial when available, and skips a display whose name cannot be read rather than failing the
rest. Friendly names and GDI `DISPLAY1` numbering are presentation metadata; adapter LUID and target
ID are current route coordinates and are refreshed after hotplug. Enumeration is read-only. The
library has no wait of its own: WSGM's `Shell\Display\DisplayArrivalWaiter.cs` is the one display
wait, settling on two equal `DisplayLayouts.Observe` fingerprints. That fingerprint covers target
identity, availability, active status, placement, dimensions and refresh rate; it does not establish
that rotation, HDR or scaling has settled. `DisplayTopology` captures topology for observation and
diagnostics; its public API does not replay a captured native path array. `DisplayLayouts` holds the
editable form: a `DisplayLayout` names each display's placement, mode, scaling and advanced colour
state by value. `Validate` rematches each saved target to the current topology and asks Windows to
validate without changing anything. `Apply` snapshots rollback state, writes once and takes Windows'
acceptance as the result without reading it back; a refused application gets one rollback to the
snapshot, scaling and colour included. A failed rollback reports its own status, never a claim that
the prior desktop was restored. `AlreadyActive` skips the topology write but still applies requested
HDR and scaling. Every display write (layout, mode, scaling, HDR) shares one gate in the library,
and its results are codes and native statuses; `Core\Display\DisplayText.cs` words them for
Settings, the overlay and the log. A layout output with rotation 0 keeps the display's current
rotation. The design uses DisplayMagician as behavioral reference while the MIT library
implementation comes from documented Windows CCD contracts rather than copied GPL source.

## Windows power schemes

Windows Device Control owns power actions, source/battery queries, scheme/mode APIs, wake requests,
request-list decoding, wake sign-in policy and native notification registration. WSGM owns user
intent, policy serialization, logging, window message dispatch and persisted recovery snapshots.
Lifecycle requests do not block the UI; successful shutdown dispatch is not a claim that shutdown
completed. Wake-policy capture must succeed before any mutation. Restoration failures retain the
saved snapshot.

Disabling Device Integration releases handheld-only pages. Shared Power stays open, keeping the
Windows power-profile picker reachable.

The Core policy in `PowerSchemes` consumes Windows Device Control's `WindowsPower` API for installed
schemes and the active GUID. The library owns `powrprof`, native buffers, policy values and
power-mode overlays. GUIDs identify schemes; localized friendly names are display text only. An
empty name falls back to the GUID. Enumeration failures are surfaced rather than returning a partial
list. The existing idle-timeout controls share its active-scheme reader.

### No automatic display hold for running applications

WSGM does not hold a DISPLAY power request because an application is running. Applications keep the
display awake themselves, at least through audio output. An automatic hold tied to the
running-application snapshot became permanent on the desktop, where any foreground application is
Active so the frame limit can apply. The Power tab's manual Keep Awake is the only display hold WSGM
takes.

### Sleeping again after an unexplained wake

`Core\Power\ModernStandbyPolicy` decides, and `Shell\Power\ModernStandbyGuard` owns the
subscriptions, the timer and the attempt count. Off by default and switched on from Settings >
System > Power: it decides on its own to suspend the machine, so it is the user's to enable.

Once an unattended wake qualifies, the guard waits three seconds, then checks wake attribution,
display state, input and the setting again. A new resume or a lit display cancels the pending
request. This uses the current Windows power plan.

Steam process polling and the periodic audio and removable-drive checks park on system suspend or
when the Modern Standby display goes dark. They refresh after both holds clear. Audio and drive
notifications continue to report changes. The overlay also parks its clock and battery timer while
inactive. These reductions apply independently of the optional re-suspend setting.

`ModernStandby.WasLastResumeUnattended` is the whole basis: Windows says whether a person woke the
machine. A wake it attributes to the user is never undone. Beyond that the guard refuses on a lit
display, on any input since the wake, inside a settle period, and after three unattended wakes in a
row; only a wake a person causes resets that count, so a wake source that keeps firing cannot hold
the machine in a loop. Only this session's display may report the screen dark, as for the download
mute, and the guard registers the display notifications itself rather than relying on the mute
feature having done so. Desktop wake actions run on an attended resume or when the session's display
lights after going dark, including a display-only wake with no system resume notification. The two
signals share one physical-wake claim, so they do not repeat an action. An unattended resume leaves
the claim pending for the person returning to the display. The display-on path resumes the session's
power queue before admitting the action list. A prior session lock suspends common plugins as well
as the device, so joining the old queue tail alone leaves IR stopped until Windows unlocks. Wake
actions await the resumed queue and resolve the plugin's current generation before dispatch; they
remain suppressed in Game Mode.

The display gate is the one that does not depend on Windows counting a device as input. A gamepad
does not advance the last-input time, the same fact behind the idle-timeout bug in #69, so a player
holding a controller reads as idle by that measure alone. Suspending a machine under someone's hands
is the one failure this feature must never produce, and a dark screen is the evidence that nobody is
looking. Anything the guard cannot read leaves the machine awake: staying on is recoverable by the
user, suspending on an unestablished state is not. The bounded attempt count exists for the same
reason: a machine waking for a cause WSGM cannot see must not be suspended in a loop the user cannot
escape.

#### What the settings page reports

`Core\Power\ModernStandbyDiagnostics` reads Windows' own account for the row under the toggle. It
reports three things and refuses a fourth:

- whether the machine does S0 low-power idle at all, so a machine that cannot use the feature is
  told plainly instead of being offered it;
- how long the last standby lasted and how long the machine has been awake since;
- which devices are currently **allowed** to wake it, named as Windows names them.

It never names what woke the machine, because Windows exposes no documented call that says. The
attribution is reported exactly as far as it goes: whether the resume was put down to a person.
Anything more would be a guess printed as a diagnosis.

The armed-device list is the actionable half. Measured on the reference handheld on 2026-09-10: two
of three wake-capable devices were armed, the Intel Wi-Fi 7 BE201 and the USB4 root router, after a
22.7-hour standby that Windows attributed to a person. On a handheld that list is usually the answer
to "why did it come back on in my bag", and `ModernStandby.TrySetWakeArmed` could act on it. WSGM
deliberately does not, because disarming a wake source is a global change that outlives the process,
which is exactly what this feature's design avoids.

**Not measured:** no battery-drain comparison has been run. The re-suspend behaviour and the
diagnostics are implemented and testable; whether they add up to less drain over a night in a bag is
an attended measurement nobody has done yet.

### Processor core preference

`Core\Performance\HybridCores` offers the same class of control for a hybrid CPU, on the Device
Power page beside the energy plan and as a second dropdown on Steam's Performance tab. Both surfaces
drive the one policy, so a change from either is the same write and the next read on the other
reports it. Neither caches: activating a power scheme can carry a different preference with it.

WSGM writes only Windows' thread scheduling policy for ordinary and short-running threads, which
Windows itself names: performant processors, prefer performant, efficient, prefer efficient,
automatic. It reads and restores the heterogeneous-policy value beside them but never chooses one,
because `powercfg /qh` enumerates that setting as "use heterogeneous policy 0..4" with no published
meaning, and an undocumented write cannot be verified against what it claims to do. Handheld
Companion assigns meanings to those values; that is an assumption, not a Windows contract.

A mode is one value applied to both thread settings and to both power sources. A stored pair that
disagrees with itself, or carries a value WSGM does not offer, reads back as no mode at all rather
than the nearest one: something else set it, and naming a WSGM mode there would claim WSGM did.
Processor policy takes effect on scheme activation, so the writes and activation happen together
under one gate. Both unrelated heterogeneous-policy values are captured before either write; no
confirming read follows. The control is hidden on a CPU with one efficiency class.

A manual selection calls `PowerSetActiveScheme` once and publishes the written GUID when Windows
accepts it. No read follows the write, and a failed write never triggers a retry or rollback.
Windows remains authoritative through independent refreshes, including subsequent changes made by
Settings or OEM tools. Native failures retain their error codes.

Overlay â†’ Device â†’ Power offers a Windows power-profile dropdown inside the Windows energy plan
card, shown only once Windows has been read and enumerates more than one plan; a single plan is
nothing to choose, and the card and its pin stay hidden. It stays available with Device Integration
off. It draws the same row Steam's Quick Access does, from `NativeQamPowerProfileService`: the same
options, selection and status line. A settled choice writes Windows at once, as on Steam; browsing
an open dropdown commits nothing. The current scheme is read when the sheet opens and when Device is
selected. The write publishes its selection. Duplicate names include their GUIDs. An unknown active
scheme leaves the picker unselected; an empty or failed read disables it. A failed write keeps the
published options available for another explicit attempt. QAM validates against its published option
list and has no refresh-required write latch. Its first publication after an accepted write uses
that value; later independent refreshes read Windows. Explicit display-timeout selections also write
without a prior read and publish the accepted value. Preview mode allows reads only. Native calls
run off the UI thread, and closing the overlay discards late UI updates. Idle-timeout selectors
refresh after the active scheme is read.

WSGM saves no copy of the selection: Windows keeps the active scheme, and WSGM never reapplies one
at startup, config reload or a session transition. Timeout edits and scheme selection share one
mutation gate so an idle-timeout edit cannot reactivate a stale scheme during selection.

Synthetic tests cover the backend, selection workflow and Core-only Device navigation. No live power
settings were changed for validation. No session-mode or per-application scheme policy is installed,
and the selector has no device-plugin dependency. WSGM Settings configures WSGM itself; this Windows
control belongs in the overlay and Steam QAM.

Steam QAM â†’ Performance offers a Windows power profile dropdown, built on Valve's dropdown field,
when Windows enumerates more than one plan; with one plan the row publishes no options and is not
drawn. Selecting an entry applies it immediately through the same Core backend and saves the
verified GUID. Each publication reads the active GUID. The installed scheme list is cached for one
minute and invalidated after a selection, so schemes created or renamed outside WSGM appear on the
bounded refresh while routine publications avoid repeating the native enumeration. The backend
rejects unknown or removed GUIDs and requires a fresh read after an uncertain write. The row shows
failures and disables input while its request is pending. The toolkit owns row placement and command
validation; WSGM owns Windows access.

### Processor boost mode

`Core\Performance\CpuBoost` is Handheld Companion's "CPU boost mode" as a per-game profile value,
ported because some games run better with boost off (Doom: The Dark Ages) and others with it on
(Sonic Frontiers). It writes Windows' `PERFBOOSTMODE` processor setting exactly as HC does
(`PerformanceManager.RequestPerfBoostMode`, `PowerScheme.WritePowerCfg`): HC's five choices,
Disabled, Enabled, Aggressive, Efficient enabled and Efficient aggressive, as values 0 to 4; the
setting revealed in Windows' own power options; plugged-in and battery written to the same value on
the active scheme; and the scheme re-activated so the policy takes effect. The value is read back
afterwards only for a warning, as `RequestPerfBoostMode` does, and the written mode is what WSGM
publishes. A scheme whose read is refused offers nothing. Windows' modes 5 and 6 are shown as "not
set by WSGM".

The value is a `ProfileValues.CpuBoost` layer like the frame limit: a game profile that sets it wins
while that game runs, Global applies otherwise, and an unset layer leaves Windows alone.
`ApplicationPerformanceReconciler` carries it on every running-application change, with or without a
native handheld integration, and restores the mode it found before its first write once no layer
prefers one. The overlay's Performance section (Device > Power, present with RTSS and device
integration off) and Steam's Performance tab (`steam-ui.cpu-boost`) show and set the same value
through that one carrier; both mark a game override and offer the way back to Global.

## Device power presets

Steam QAM â†’ Performance offers AC and battery profile assignments when the native definition
declares presets. The Claw A2VM supplies:

| Preset              | PL1 / PL2 | Windows power mode | EC scenario on AC | EC scenario on battery |
| ------------------- | --------- | ------------------ | ----------------- | ---------------------- |
| Super Battery       | 8 / 9 W   | Better Battery     | Eco               | Comfort                |
| Balanced            | 17 / 18 W | Balanced           | Green             | Comfort                |
| Extreme Performance | 30 / 31 W | Best Performance   | Sport             | Comfort                |
| Full Power          | 37 / 37 W | Best Performance   | Sport             | Comfort                |

Full Power uses the Claw native definition's supported maximum of 37 W for both limits. The other
three presets are the A2VM values from the local `_ref/HandheldCompanion` source. `ClawA2VM`
overrides the watt pairs and inherits `ClawA1M.PowerProfileManager_Applied` for the scenario
selection. HC's battery `ShiftType.None` becomes active Comfort (`0xC0`). WSGM uses the same mapping
through optional definition-authored AC/battery scenario targets; the host contains no MSI register
knowledge. A Windows mode is the performance/efficiency overlay on a power plan, separate from the
scheme selector above. CPU boost, Intel Endurance Gaming and fan controls remain independent. The
exact firmware effects of each EC scenario still require attended AC/battery measurements.

Applying a preset:

- Changing the assignment for the active power source applies it immediately, serialized with manual
  power, scenario and AutoTDP writes.
- The order is the firmware scenario first, then power limits ordered from current published control
  state, including independent fast PPT when declared, then the Windows mode. Native writes do not
  wait for readback.
- Each device write must be applied, verified or not, before the next step; a rejected or uncertain
  write stops the preset. Device and descriptor generations and the power source are checked between
  steps; an unknown power source blocks scenario presets, and a source change stops the remaining
  writes without retry.
- The manual TDP funnel pauses AutoTDP and records the underlying values through their existing
  owners. Preset scenario commands are not persisted as desired values.
- With AutoTDP on, the Global limit is only where the slider was last left, and the per-application
  restore does not impose it. Replaying it paused AutoTDP after every wake and application change
  until AutoTDP was switched off and on. A limit the running game's own profile sets still applies
  and pauses AutoTDP for that game.
- The native library journals the exact original scenario and watt pair and restores the scenario
  first, then the pair, when releasing its temporary state.

Reading the current preset:

- Both UIs derive it from observed PL1, PL2, the firmware scenario for the current power source, and
  the effective Windows mode. A mismatch, including an external Windows mode change or a resumed
  AutoTDP adjustment, shows Custom.
- After a successful assignment, a complete current reading that differs from it replaces that
  source's assignment with Custom, including PL1, PL2, Windows mode and the firmware scenario when
  the preset includes it. The other source remains unchanged.
- The open overlay refreshes once per second; QAM refreshes with its regular state publication.
  Unavailable, stale or faulted capability states disable selection. An available capability with
  unknown readback remains commandable; missing observed values prevent a named preset match and
  therefore show Custom, rather than disabling a supported write.
- Disabling Device Integration removes the preset choices and leaves the Windows scheme picker.

A failure can leave some underlying values changed. WSGM reports that partial result, stops, and
does not retry or roll back across Windows and device controls. Native services retain their own
temporary-state restoration policy and do not immediately roll back an uncertain power command.
Preview surfaces cannot apply presets, and closing the overlay cancels remaining work and prevents
late UI updates. Validation uses fake device/Windows backends and emitted dropdown fixtures; it does
not change live power settings or a running Steam client.

## AC and battery assignments

Device â†’ Power and Steam QAM â†’ Performance provide **When plugged in** and **On battery**
profile assignments and a read-only active-profile status. There is no separate active-profile
selector. Background reads do not block assignment selection or overwrite an open dropdown. Global
assignments are the defaults; with the per-game profile on, an assignment made for the running game
overrides Global for that source only, and an unset one inherits Global ([profiles](profiles.md)).
References include the native family identity so changing definitions cannot silently apply another
family's similarly named preset.

When an assignment is applied:

- The session applies an assignment once on source, application, assignment or device-cycle changes.
  Nothing polls: the coordinator reconciles when the message window reports an AC/DC switch
  (`GUID_ACDC_POWER_SOURCE`), when Windows reports an effective power mode change, on every profile
  snapshot, on each device-cycle state change and once the cycle's restore pass has finished, and
  when the observed values or availability of PL1, PL2 or the firmware scenario change. The power
  control trigger applies a preset whose controls arrive late and, with the power mode trigger,
  adopts an out-of-band watt or Windows mode change as Custom.
- Every preset checks the selected power source before each device or Windows write, including
  presets without firmware targets. A source change stops the remaining steps.
- Unknown power sources and unavailable device observations defer application.
- A failed or uncertain write is recorded before dispatch and never retried by polling; explicitly
  saving an assignment permits another attempt.
- Automatic application pauses AutoTDP without overwriting the saved manual watt limit.
- Editing an inactive assignment never reapplies the active preset. Windows power-plan selection
  remains independent of these device preset assignments.

When an assignment is saved:

- Assignment saves reject changes to the application, native family, device cycle, enabled state,
  power source or performance configuration during the read. The coordinator checks the assignment
  scope again under its transition gate before persistence.
- Saved family and preset IDs are trimmed before validation.

Custom values:

- Custom values persist per source and are restored on the next source, application or device-cycle
  transition through the same validated, ordered write path as named presets.
- Manual changes to an inherited assignment create a per-game Custom override without changing the
  global default. Further changes update that source's Custom values; unchanged observations do not
  save or write hardware.
- Missing, stale or uncertain readings and partially failed applications never become saved Custom
  profiles.
- Each assignment dropdown displays Custom when it is saved for that source. The dropdown for the
  source in use also shows Custom while AutoTDP owns power. That is display only: AutoTDP's readings
  are never saved as Custom, and the saved assignment shows again once AutoTDP is off or paused by a
  manual change.
- Custom is a reading; selecting a named preset replaces that source's Custom values.

## Saved presets

A Custom reading can be kept as a named preset of the device. Saved presets sit after the device's
own presets in both assignment lists and in the OEM "next performance profile" cycle, and are
assigned to AC or battery exactly like them.

Storage and identity:

- `AppConfig.DeviceIntegration.PowerPresets` holds them, each with the device family's `PluginId`
  (the same identity `DevicePowerPresetReference` uses), an `Id` beginning `user.`, a `Name` and the
  `Values` a Custom assignment keeps: sustained and slow watts, the independent fast limit when the
  device declares one, the Windows power mode and the firmware scenario when the device's presets
  carry one. Another handheld never sees them.
- Normalization trims ids and names and drops entries that are incomplete, use a non-`user.` id,
  repeat an id or repeat a name on the same device (ignoring case).
- A name is trimmed, must be non-empty and a single line, and must be unique per device ignoring
  case. There is no length limit; the surfaces wrap or ellipsize it.

Reading and applying:

- `DevicePowerPresets.Project` matches declared presets first, then saved ones, against the same
  observed PL1, PL2, fast limit, scenario and Windows mode. A match shows the saved preset's name
  instead of Custom.
- A saved preset applies through the declared presets' ordered path: scenario, the watt pair in its
  safe order, fast limit, Windows mode, with the same generation, power-source and AutoTDP pause
  behaviour as a Custom assignment.
- Values that no longer fit the device's current limits or scenario choices are listed with "Does
  not fit this device's current power limits" and refused on apply with the preset's name. Nothing
  is clamped or written. A deleted preset still named by an assignment is refused the same way.
- With Device Integration off, or a device without declared presets, there are no saved presets.

Commands, in `DevicePowerAssignments` and persisted by `DevicePowerPolicy` under the transition
gate:

- **Save as preset** stores the current Custom reading under a name. It is offered only while the
  reading is complete, matches no preset, fits the device and AutoTDP is not moving the limits. The
  suggested name is the first free "Custom preset N". Nothing changes on the device.
- **Rename** keeps the id, so assignments are untouched.
- **Update** replaces the values with the current Custom reading and keeps the id and name. An
  assignment that names the preset keeps naming it and applies the new values the next time it is
  applied; the update itself writes nothing.
- **Delete** first turns every AC and battery assignment naming the preset, in Global and every game
  profile, into Custom holding its values, then removes it. Reconciliation sees the device already
  running those values and writes nothing.
- A refused name, a changed device or a missing preset raises the reason, which both surfaces show
  where the command was made.

Surfaces:

- The Overlay's power assignments show **Save as presetâ€¦** with the current values while the
  profile reads Custom, and **Saved presets** once there is one. That opens an in-window utility
  listing each preset's name, values and status with Renameâ€¦, Updateâ€¦ and Deleteâ€¦. Names are
  typed on the in-window keyboard; Update and Delete ask in the centred confirmation with Cancel
  focused.
- Steam's Quick Access and the Power settings page show **Save as presetâ€¦** under the assignments,
  which asks for the name in the toolkit's prompt. The Power page's **Saved presets** section lists
  each preset as one action row with Renameâ€¦, Updateâ€¦ and Deleteâ€¦ buttons
  (`SteamSettingsAction`), and says when there are none.

## Game Mode display layouts

`AppConfig.GameModeLaunch` says what entering and leaving Game Mode do to displays. It has two
kinds, not four modes:

- **Default** is the scaling posture in `Core\Display\DisplayScale.cs`: capture every display's
  scaling, drop them all to 100% so DPI-unaware games render 1:1, and restore on the way back.
  Nothing else about the desktop changes. This is what the four retired modes collapse into,
  including the old Off, which left a handheld running desktop scaling inside Big Picture.
- **Custom** applies a saved `DisplayLayout`: which displays are on, which is primary, where each
  sits, its resolution, refresh rate, scaling and advanced-colour state. Settings edits these values
  directly. Copy current desktop is an optional starting point, not a prerequisite.

A layout is keyed by `DisplayTargetIdentity`, so it survives GDI renumbering and a hotplug.
`WindowsDeviceControl.DisplayLayouts` owns the writing: validate, capture the rollback set, apply
once, and one rollback only when Windows refuses the apply, never a retry. `DisplayLayouts.Describe`
is the pure rule set (at least one display, exactly one at 0,0, no duplicates, no overlaps, all
connected, scaling within range); Settings and configuration normalization both use it, so a layout
that could never describe a desktop is refused before it reaches a display.

Displays WSGM has seen are remembered in `GameModeLaunch.KnownDisplays`, along with the modes,
advanced-colour support and scaling range each reported while it was active. That is what lets a TV
behind an HDMI switch be configured while it is unplugged, which the reference machine requires: the
TV exposes no EDID until the switch selects this PC. Settings > Display shows one row per remembered
display whether or not it is connected, badges the absent ones, and offers Forget to prune the
catalog. Discovery runs on a worker and refreshes rows in place without discarding either draft. New
custom layouts start from the observed arrangement; Game Mode starts at 100% scaling.

EDID serial identity is persisted with each monitor, so driver updates and shuffled Windows routes
do not create another remembered display. Discovery reads the exact interface's cached registry
descriptor without activating the monitor. Without a valid serial, the library retains exact-path
matching. Settings recovers an older catalog entry by EDID model only when exactly one connected
monitor has that model, at most one retired identity needs recovery, and no conflicting saved serial
exists. It merges duplicates, retains both drafts and the display-wait selection, and removes
retired entries on Save. Ambiguous same-model entries stay disconnected rather than being guessed.
Names, display numbers and connector numbers are never used to choose a replacement.

Connected displays disabled in Windows are queried through their monitor interface's EDID, including
DisplayID detailed timings for high-refresh and ultrawide modes. Those advertised candidates are
merged with remembered driver modes, so refreshing an inactive screen does not discard its broader
saved list. The normal layout apply still validates the requested arrangement. Discovery never
enables a screen to obtain its modes. A read-only check on Windows build 26200 on 2026-09-13
returned 3840x2160 at 165 Hz for the disabled G7, 2560x1440 at 165 Hz for the disabled X32, and
5120x1440 at 240 Hz for the disabled G93SC.

The Game Mode and Desktop selectors choose independent drafts. A numbered arrangement supports
selection and drag positioning; the inspector separates resolution, refresh rate, scale, HDR,
primary selection and placement. It stays editable when a display is disabled. Disabled values
remain in the open draft; the saved runtime layout contains enabled outputs. Undo restores one edit
or copy operation. Saving stages the next transition and never changes the current desktop. Invalid
enabled layouts block saving. Disconnected displays use their remembered modes. Resolution and
refresh choices keep the same item list while a selection changes; rebuilding that list during the
ComboBox commit reset the chosen value. UI regressions select through the actual pickers, including
while the source is disabled in Windows.

G-SYNC is configured per monitor in each display profile. The inspector uses the NVIDIA output's
Adaptive Sync control and saves the physical display identity, so applying a profile rematches that
monitor rather than changing a global DRS value. Driver-wide G-SYNC preferences from older profiles
remain stored but are not applied or copied to every output; select each monitor's setting
explicitly. The global NVIDIA G-SYNC driver policy remains a separate graphics control. The new
output write path requires manual hardware acceptance.

CCD discovery bounds possible routes separately from the number of monitors. A read-only check on
2026-09-13 found 284 possible routes, 568 mode records and three active displays on the desktop,
exceeding the former 256-route bound. The library now admits up to 4,096 routes and 8,192 modes; the
updated observation returned Odyssey G7, HP X32 and Odyssey G93SC. No layout was applied.

Choosing a primary display normalizes the whole arrangement so that display sits at 0,0, which is
where Windows puts it. That one rule is corrected rather than reported, because making a user do the
subtraction themselves is only a way to fail it. Everything else is `DisplayLayouts.Describe`, so
the editor refuses exactly what the apply would.

The scaling snapshot recovery is unchanged: a surviving snapshot never authorizes lowering a newly
docked display that is absent from it, and panic, uninstall and shell repair restore it. The layout
a running Game Mode session owes the desktop is separate and lives in
`AppConfig.GameModeLaunchRecovery`, which the runtime owns and Settings never writes.

HDR uses DisplayConfig advanced-color get/set against the path target. A persisted flag is neither
shown nor applied when the target reports no advanced-colour support.

## Game Mode audio profiles

Each Game Mode launch configuration carries an optional audio preference for Game Mode and another
for Desktop, beside the layouts they already own. Every value in one is independently optional:
default playback endpoint, default recording endpoint, playback volume, mute, playback device format
and spatial sound format. An endpoint is stored by its Core Audio ID with the friendly name it last
had, so a profile keeps naming a device that is currently off or unplugged. Saving a profile never
changes Windows audio.

`Shell\Audio\AudioProfileService.cs` performs every Core Audio read and write off the dispatcher and
serializes them behind one gate, so the overlay, Steam Quick Access and a mode transition cannot
interleave writes. Apply order is render endpoint, capture endpoint, volume and mute, device format,
then spatial format; the format and spatial writes target the endpoint the profile selected, after
it has been selected. Volume and mute go through whatever is default at the time, so they are
skipped and reported when the profile named a playback endpoint that did not become the default: the
alternative is changing an unrelated device in the same breath as reporting that the configured one
was left alone. A missing endpoint, an unsupported format, an HRESULT failure or a spatial refusal
leaves that one value unchanged, reports the reason and does not fail the transition. There is no
automatic retry write: the next explicit action or mode switch is the retry.

When a configured endpoint is absent, one application waits up to 3 seconds for Core Audio's
endpoint notification to bring it, which is what lets an HDMI audio endpoint appear as the TV wakes.
The wait wakes on each arrival or state change rather than polling. The budget is for the whole
application rather than per direction, so two absent endpoints cannot hold a desktop return for
twice the wait. After it expires the endpoint is logged as unavailable and left alone.

A custom Game Mode entry captures the desktop audio snapshot wherever it captures the return layout,
and persists both in `AppConfig.GameModeLaunchRecovery` before Explorer leaves. That happens even
when the launch sets no Game Mode audio, because the return falls back to that snapshot whenever the
Desktop profile carries no audio preference of its own. Crash recovery restores from the same
persisted snapshot and clears it only after the return path has finished. The return restores the
layout before the audio, so an HDMI endpoint is back before anything is asked to select it.

Settings edits the profiles and never probes or writes, and never reads Core Audio on the
dispatcher: the endpoint and capability reads run on a worker behind a generation guard, so a wedged
audio driver delays the lists filling in rather than the Settings window opening. A saved endpoint
the machine is not currently reporting stays in the list under its saved name and stays selected,
and a saved format or spatial value that the selected endpoint does not report right now is held as
latent draft state rather than cleared, so an unrelated save cannot silently delete it. Choosing a
different endpoint does clear both, because a format belongs to the endpoint that reported it.

The Overlay Audio panel and the Steam Quick Access row are live controls on the current playback
endpoint, not profile editors. Each read is tagged with the endpoint it described and with the
refresh that produced it, so a read that lands after the default output has already changed is
discarded instead of describing the wrong device, and a selection made against a superseded read is
refused rather than applied to whatever is default now. A command is one explicit write followed by
an observed refresh.

## Mute during screen-off downloads

Keep-awake (below) lets the display time out while downloads continue, and Steam then plays a sound
for every finished download into a dark room. `Shell\Display\DisplayOffMuteService.cs` mutes for
exactly that case. Config `MuteWhileDisplayOff`, default off, Settings â†’ System â†’ Power.

The condition is the conjunction of three facts: the setting is enabled, this session's display is
off, and Steam is actively downloading. Screen-off alone never mutes. A download that starts while
the display is dark mutes then. Display wake restores immediately. The first usable idle Steam
snapshot starts a 10 s restore grace; a new active snapshot cancels it. A transient CEF failure
keeps the last usable activity answer rather than inventing a completion; a confirmed dead Steam
process counts as inactive.

Only a mute WSGM applied itself is undone, so a user who muted on purpose stays muted. The Core
Audio edge reads the endpoint's mute before claiming, then writes an absolute
`IAudioEndpointVolume.SetMute` value, which avoids a read/toggle race during recovery. The service
restores on `ProcessExit`; a hard kill can still strand the device muted, which is why the toggle
defaults to off.

### The display signal is GUID_SESSION_DISPLAY_STATUS

`RegisterPowerSettingNotification(hwnd, GUID_SESSION_DISPLAY_STATUS, DEVICE_NOTIFY_WINDOW_HANDLE)`
on the process message-only window (`Interop\MessageWindow.cs`) delivers `WM_POWERBROADCAST` /
`PBT_POWERSETTINGCHANGE` with a DWORD `MONITOR_DISPLAY_STATE`: 0 off, 1 on, 2 dimmed. Microsoft
documents the session setting as the one for interactive user-mode applications;
`GUID_CONSOLE_DISPLAY_STATE` is for services and kernel mode and `GUID_MONITOR_POWER_ON` is the
superseded legacy setting. Dimmed is not off: the screen is still lit in front of the user. The
notification does fire when the Claw's screen times out under Modern Standby (Claw, 2026-08-13).

### Every wake source is registered; only the session source may report dark

No user-mode API reports display power (`GetDevicePowerState` excludes displays), so notifications
are the only mechanism, and WSGM registers all three display settings plus `WM_WTSSESSION_CHANGE` /
`WTS_SESSION_UNLOCK` on the same window. `DisplayMuteDecider.MayReportDark` enforces the asymmetry:
only the session setting may say the screen went dark, because console state describes whichever
session owns the console and would mute the wrong session after a fast user switch. Every source may
report the screen coming back. The extra registrations do not replace the documented one.

The `GetLastInputInfo` net below does not see gamepads or the power button. A user who wakes with
the power button and navigates by controller (HandheldCompanion blocks controller wake by design)
depends entirely on the notifications.

### A face button wakes a dark display

Windows does not count gamepad input as activity, so a display the idle timeout switched off came
back only for the power button. `Shell\Controller\ControllerDisplayWake` follows the same session
display signal and, while it reports off, turns an A, B, X or Y press on the managed controller into
one injected zero-distance mouse move, which Windows does count. The press itself is withheld from
the game until released, so waking Big Picture does not also activate the focused item.
`Shell\Controller\ControllerWakeGate` counts the display as lit as soon as Windows accepts that
move, so only the waking press is withheld. Earlier builds waited for the display-on notification,
and when it never arrived (around standby, for example) every later A, B, X and Y press stayed away
from Steam while the D-pad kept working. The display-on notification still clears the dark state
after a wake by the power button, keyboard, mouse or touch, so the first face button after those
reaches the game. A refused move leaves the display dark for the next press. It needs Device
Integration and an unlocked session: a lock suspends the device cycle, and the lock screen does not
accept injected input. The log records `Display off: a controller face button woke the display.`

### The mute claim keeps the endpoint it muted

The service captures the endpoint ID before muting and restores that same endpoint, even if Windows
changes the default playback device while the screen is dark. It clears the claim only after the
endpoint accepts the unmute write. A failed attempt retains the endpoint ID and is retried on the
existing 2 s timer while the claim is outstanding. Restore does not require a volume read before or
after the write.

### Input while muted restores

While muted, the same timer compares `GetLastInputInfo` against a baseline taken at mute time
(wrap-safe signed tick compare). Keyboard, mouse or touch input means a lit screen, so the mute is
undone even if the display-on notification never arrives.

### Any display state other than off restores

Only state 0 establishes the dark half of the mute condition. Every other value restores, dimmed and
any value Windows adds later, because an unrecognised state must not keep a device silent.

### Log lines

These are the remote test surface; keep their shape.

| Line                                                                                                                              | Meaning                                                                                  |
| --------------------------------------------------------------------------------------------------------------------------------- | ---------------------------------------------------------------------------------------- |
| `Display state: off\|on\|dimmed\|unknown (n) (via Session\|Console\|LegacyMonitor).`                                              | Every notification with its source. A missed wake is diagnosed from which sources spoke. |
| `Mute on display off: Steam downloads active\|inactive.`                                                                          | Activity answer changed.                                                                 |
| `Mute on display off: screen dark without an active Steam download, leaving audio unchanged.`                                     | The no-op branch.                                                                        |
| `Mute on display off: muted.` / `already muted, leaving it alone.` / `unmuted.`                                                   | Claim taken, declined, released.                                                         |
| `Mute on display off: downloads inactive, waiting 10 s before unmute.` / `downloads remained inactive for 10 s, restoring audio.` | Restore grace started, elapsed.                                                          |
| `Mute on display off: user input while muted, restoring â€¦`                                                                      | The input net fired.                                                                     |

## The power button

On a model whose definition can read both edges of the power button, WSGM handles it: a short press
runs Steam suspend in Game Mode or the configured desktop action, and a hold opens a power menu,
Steam's in Game Mode and the overlay's on the desktop. Elsewhere, including with Device Integration
off, Windows keeps the button. The user can also give it back to Windows on a supported model with
the Power button handling switch (#294).

### Where the press comes from

Windows itself only learns of a power-button press late. On the Atlas 8 the button reaches Windows
through Microsoft's Button Converter, which reports a short press after release, as a press and
release together, drops some quick taps and reports a hold only after about two seconds; Windows
runs its action 0.6 to 0.9 s after release. The Intel HID Event Filter's Portable Device Control
collection under it (`HID\INTC816`, usage 0x0D, button 0x81) reports both edges as they happen and
opens for shared reading. LibHandheld's `IntelPdcPowerButtonService` reads it and publishes a
control with the `Power` placement, only while its reader runs. The Claw 8's button is an ACPI
fixed-feature button with a press edge only (#116), so it gets no such control and Windows keeps it.
Evidence is in the Acer provenance (2026-11-01).

### Taking the button over

`Shell\Power\PowerButtonCoordinator` sees the `Power` control arrive and takes Windows' handling
over through `Core\Power\PowerButtonTakeover`. That saves each power plan's power-button action to
the configuration first (`PreviousPowerButtonActions`), then sets every plan to Do nothing. Windows
also starts its own slide-to-shut-down screen when the button is held on a touch-screen PC, whatever
the action says, so an Image File Execution Options redirect for `SlideToShutDown.exe` starts
`WSGM.exe --slide-blocked` instead, which `Program.Main` answers by exiting before any other work. A
redirect another program registered is never overwritten or removed.

The control leaving, the device stopping, WSGM exiting or the user turning handling off restores the
saved actions and removes the redirect, so the sign-in screen and a machine without WSGM behave as
Windows does. A suspend keeps the takeover, because the press that wakes the machine must not run
Windows' action. Restore-shell, panic recovery, the next session start and uninstall restore a
takeover a crash left behind. Restore writes every saved value once and keeps the record when any
step fails.

### Turning handling off

`DeviceIntegration.PowerButtonHandling`, on by default, decides whether WSGM handles a button the
device reads. It is offered as Power button handling above the short-press choice on the overlay's
Power > Power page and in Steam's Power settings under Screen and sleep, through the one
`PowerButtonSetting` owner, whenever the device publishes the control. Off gives a takeover in place
back at once, takes none while the control is published and ignores its presses, so Windows' own
power-button action runs, without the hold menu, the wake guard or Steam suspend. The short-press
choice is hidden while it is off. Turning it on again takes the button over at once. It is meant for
a model whose wake misbehaves with WSGM's handling, as the Atlas 8 in #294 did.

### What a press does

A hold of one second opens the power menu while the button is still down. A shorter press acts on
release, because suspending with the button held left Windows thinking it was held through the sleep
and it offered slide-to-shut-down after the wake. A press on a dark display, or after WSGM requested
standby and before it saw the display go off or the system resume, turns the display on and runs no
action. Windows' own action is Do nothing during the takeover, and Modern Standby can freeze WSGM
before it handles the display-off notification, so the waking press may arrive first (#294). A press
within 1.5 s of the display lighting or the system resuming also belongs to that wake and does
nothing. A press that starts while a short press is still being handled never runs another action. A
short press on the desktop while the overlay's power menu is open closes the menu.

On a supported device, a Game Mode short press always runs Steam's suspend flow before standby,
regardless of the desktop choice. Repeated presses during preparation cannot skip the animation. The
desktop action is chosen on the overlay's Power > Power page and on Steam's Power settings page,
through the one `PowerButtonSetting` owner, and stored in `DeviceIntegration.PowerButtonShortPress`.
An older saved Steam suspend choice behaves as Sleep on the desktop.

| Choice     | Effect                            |
| ---------- | --------------------------------- |
| Sleep      | Modern Standby, entered as below. |
| Hibernate  | Hibernation.                      |
| Shut down  | `shutdown /s /t 0`.               |
| Restart    | `shutdown /r /t 0`.               |
| Do nothing | Only the hold does something.     |

### Entering Modern Standby

A Modern Standby (S0 low power idle) machine has no S3. `SetSuspendState(false)` and
`NtInitiatePowerAction(PowerActionSleep)` both hibernate it (Kernel-Power 187, then a firmware
boot), and an injected Sleep key does nothing. Turning the display off with `SC_MONITORPOWER` enters
Modern Standby (Kernel-Power 506, reason SC_MONITORPOWER). `PowerActions.EnterStandby` therefore
uses that on such a machine and the classic suspend everywhere else; the overlay's Standby action
and the power button share it. All measured on the Atlas 8 on 2026-11-01.

### Steam's suspend flow and power menu

Steam's Big Picture sleep manager (`window.SuspendResumeStore`) can run its suspend flow without the
PC suspend: `InitiateSleep(true)` prepares the games, shows the suspend screen and stops. WSGM then
enters Modern Standby itself, and after the resume, once the Steam UI transport is open again, calls
`InitiateResume()` so Steam resumes its games and shows its resume screen. A flow that times out is
reset the same way. Any outcome but Completed falls back to plain Sleep. The power menu is
`window.SteamUIStore.OpenPowerMenu(null)`, the call Steam's own show-power-menu notification makes;
`steam://longpowerpress`, SteamOS's hook, is accepted by the Windows client but does nothing. When
Steam cannot be reached the hold opens the overlay's power menu instead. The toolkit commands are
`SteamPowerCommands`; both were mapped offline from the 2026-11-01 client.

### Log lines

| Line                                                                              | Meaning                                 |
| --------------------------------------------------------------------------------- | --------------------------------------- |
| `Power button: Windows' own handling is off in N power plan(s).`                  | Takeover applied.                       |
| `Power button: Windows handles it again, because â€¦` / `â€¦ handling restored.`  | Takeover ending, and restored.          |
| `Power button: short press, <choice>.` / `long press, â€¦`                        | A press and what it did.                |
| `Power button: handling turned on.` / `handling turned off.`                      | The user changed the handling switch.   |
| `Power button: the device reads it, but handling is off; Windows keeps it.`       | Control published with handling off.    |
| `Power button: press ignored, it is part of a wake.`                              | The wake guard.                         |
| `Power button: press ignored, it is part of a wake; lighting the display.`        | The wake guard lit a dark display.      |
| `Power button: Steam's suspend screen did not run (<result>); sleeping directly.` | Steam suspend fell back to plain Sleep. |
| `Power: standby (Modern Standby)`                                                 | Standby entered through the display.    |

## Keep-awake wake lock

`Shell\Power\KeepAwakeService.cs` holds Windows Device Control's `WindowsPowerRequest` directly, one
request per hold; the library owns the native handle and reason buffer. A system request blocks
standby while held. The display still times out, but Wi-Fi and Steam keep running, which is what
lets downloads survive "screen off" on a Modern Standby handheld. Downloads during real Modern
Standby sleep are impossible for a Win32 application (DAM suspends every desktop process, no
opt-out), so keep-awake is the whole feature, the same model as SteamOS "Display-Off Downloads".
Windows limits it: indefinite on AC; on battery the request is force-terminated about 5 min after
the sleep timeout expires; the power button always wins. Historical Claw evidence from 2026-08-12
covered the download hold across screen-off, the then-current manual cycle, indicator and
idle-timeout rows. It does not validate the redesigned selectors introduced for #114.

There are two independent holds, each its own request so `powercfg /requests` attributes them.

The manual hold is a Power > Wake selector with session lifetime that survives mode switches.
Automatic leaves the manual hold off; Prevent standby holds a system request; Keep screen on also
holds a separate `DisplayRequired` request. Browsing the dropdown stages a choice until it closes.
Readback preserves an open draft and reconciles the resulting held state after the selection,
including partial or refused native changes. Acquisitions precede releases, and failed requests are
not retried automatically.

The automatic download hold (`Shell\Power\KeepAwakeService.cs`, toolkit `SteamDownloadActivity`)
polls `SteamClient.Downloads.RegisterForDownloadOverview` over the CEF bridge every 30 s as a
one-shot subscribe/unsubscribe; it fires immediately with a snapshot (live Steam client). Active
means `update_state != "None" && !paused`; the Windows client's active string is `Downloading`, not
the `Updating` decky documents for Linux. Release is debounced by two consecutive inactive polls
(`KeepAwakeService.NextDownloadHold`) so queue gaps do not flap the hold, and an unreachable poll
counts as inactive so a dead Steam cannot pin the device awake. The activity answer consumed by
muting is stricter: an unreachable client preserves the prior answer, and only a usable idle
snapshot or a dead process ends activity.

`CefConfig.DownloadKeepAwake` (default on, Settings Integration tab) gates only the automatic hold.
It is also off when the CEF master switch is off and in `--overlay-test`, whose safe-mode contract
excludes autonomous Steam traffic. The poll stays active while either the hold or muting consumes
it. Hold transitions and the config apply share one gate; a disable landing mid-poll must not lose
to the stale sample, or the hold sticks for the session.

### Indicator and holders view

The Power tab row shows an indicator computed from the system-wide power-request list: green free,
yellow standby-blocked, red display-pinned, grey unknown, WakeWatch's colour vocabulary on purpose.
`Core\Power\WakeLockStatus.cs` maps the list to a state plus a collapsed holder summary; WSGM's own
pid colours the state but is excluded from the summary.

A "What's keeping this awake" row opens `Overlay\WakeLockHoldersView.cs`, a Power-tab sub-view
listing every requester, deduplicated on (label, detail, reason) so thirty identical Steam requests
read as `steam.exe Ã—30`, sorted by count then name, with caller kind, pid, path and reason on the
second line. Unlike the summary it does not hide WSGM's own request: the list must not omit an
answer. An unelevated read shows "couldn't read", never an empty all-clear. It belongs to the Power
tab rather than Tools, and it is opened from inside the Wake category, so leaving it restores the
Wake page. Back from the primary page focuses its selected section rail, then returns home.

Windows Device Control's `PowerRequestList` calls the undocumented
`NtPowerInformation(GetPowerRequestList = 45)` on ntdll directly, because the documented wrapper
rejects the class; it needs elevation, and denied yields grey. The version-dependent layout is
decoded by bounds-checked readers ported from WakeWatch's `power.rs` (MIT, same author). Any
structural surprise yields grey, never a false all-clear. The list is polled at 1.5 s only while the
panel is open.

### Idle-timeout rows

The two screen-off rows never turn the display off before Steam's Big Picture screensaver may start.
They select values through `Shell\Display\DisplayTimeouts.cs`, the owner Steam's Screensaver
settings rows share, which excludes presets below Steam's reported screensaver timeout and names
that bound in the row's description. The bound and how it is enforced are in
[the Steam CEF system](steam-cef-system.md#screensaver-settings).

Six selectors (screen-off, standby and hibernate, each for battery and plugged-in) offer 1, 3, 5,
10, 15, 30, 60 min and never, preserving a current custom value. Steam's Power page carries all
three in its "Screen and sleep" section, one row each (Turn screen off after, Standby after,
Hibernate after) with an On battery and a Plugged in dropdown. Windows Device Control locates each
setting and reports whether the machine can hibernate; the hibernate rows are hidden while it cannot
(hibernation off, or a reduced fast-startup file), because the value would do nothing. On Modern
Standby the hibernate timeout counts time spent in standby, not idle time, so it starts after the
standby timeout. A popup stages browsing until it closes; confirmed choices enter an ordered
background queue and re-read the active scheme before one write through
`Core\Power\PowerTimeouts.cs`, using Windows Device Control's policy-value API. Parsing
`powercfg /q` was rejected: its output is localized, the same trap as netstat. The rows are a
convenience over the active scheme, deliberately not snapshotted or restored.

Every machine-wide power change, from scheme selection and these timeouts to processor boost, core
placement and the power mode, takes the lock of the session's one `Core\Power\PowerSchemes.cs`
instance. `Core\Power\WindowsPowerPolicy.cs` builds that instance and the owners that share it, and
the session hands them to the overlay, Steam's Quick Access and the device presets, so a scheme
switch cannot land between another owner's read of the active scheme and its write.

### Log lines

| Line                                                                            | Meaning                                               |
| ------------------------------------------------------------------------------- | ----------------------------------------------------- |
| `Keep awake: download hold acquired (â€¦)` / `released (â€¦)`                   | The automatic hold changed, with the snapshot detail. |
| `Keep awake: download hold released (disabled in settings).`                    | Config apply dropped an engaged hold.                 |
| `Keep awake: manual mode Off\|Standby\|StandbyAndDisplay (quick access).`       | The resulting manual hold state.                      |
| `Steam downloads: active\|inactive (â€¦)`                                       | The activity answer consumed by muting changed.       |
| `Keep awake: PowerCreateRequest\|PowerSetRequest\|PowerClearRequest failed â€¦` | The Windows request itself failed.                    |

## Refresh rates: what a panel advertises is not what a driver accepts

Verified on the reference MSI Claw 8 AI+ A2VM, 2026-08-30. The two lists differ.

`EnumDisplaySettings` reports 30/48/60/75/100/120 Hz at 1920x1200, and
`ChangeDisplaySettingsEx(CDS_TEST)` accepts all six. The panel's EDID advertises only 60 and 120:
two detailed timings, 315.50 MHz and 157.75 MHz over a 2080x1264 total. The other four exist because
the panel declares a 30-120 Hz adaptive-sync range in its display-range-limits descriptor and the
driver synthesizes timings inside it. Arc Sync independently reports the same 30-120 band.

The synthesized modes are real: applying 48 Hz moved DWM's `rateRefresh` from 119.999 to 47.997 and
back. Windows Settings kept showing 120 throughout, because the change was applied without
`CDS_UPDATEREGISTRY` and Settings reads the persisted configuration. That is exactly the property
that keeps the persisted preference unchanged. It does not prove that a process exit or crash
restores the active timing. WSGM explicitly restores the original rate on normal release; Windows
reconstructs display state on reboot.

A resolution or mode the user picks is different: it is their choice, so it is saved with
`CDS_UPDATEREGISTRY`, as Windows Settings saves it, from the Steam menu and the Overlay alike, and
nothing puts it back. The Steam menu's write keeps the current refresh rate on screen and the saved
refresh rate in the saved mode, so a rate chosen on the refresh slider never becomes the default.
Both writes were dynamic before, with the menu restoring the mode found before its first change when
WSGM exited. An Ally X with 1120x630 saved came back at 1120x630 on every boot, and WSGM's exit put
1120x630 back over the 1920x1080 the user had just picked (2026-10-20).

Consequences encoded in `Core\Display\RefreshRateService.cs`, `Core\Display\FrameLimitCaps.cs` and
`Core\Display\PrimaryDisplayModes.cs`:

- The frame limit and the refresh rate are two separate controls (maintainer, 2026-11-03). A frame
  limit is a cap in RTSS and changes no display state. It no longer selects a refresh rate, and no
  strategy setting exists any more.
- The refresh slider offers exactly the rates Windows lists for the current mode, 48/60/75/100/120
  on the Atlas, and writes a Windows mode change through
  `PrimaryDisplayModes.TryRestoreRefreshRate`. WSGM holds no rate between them: the Arc Sync Custom
  profile is no longer used for the refresh rate. LibGPUDriverInteract still puts back a rate a
  previous build left fixed, at the next start of its Intel session.
- A rate that does not come from the list, which only injected JavaScript could send, goes to the
  nearest listed rate, the higher of two equally near. The rate is the user's: it is not saved in a
  profile and nothing puts it back.
- Windows rates are enumerated, never tested with `CDS_TEST`. Right after a resume the test refused
  every mode but the current one, the cached refusal shrank the list from 48-120 Hz to 120 Hz, and
  Valve's refresh slider, reading its stored notch against the shorter list, threw inside Quick
  Settings (Atlas, 2026-11-01). The listed modes are the same before and after a resume; a listed
  mode the driver then refuses is reported by the write itself. Resolutions follow the same rule.
- Valve's own refresh row is not offered, because it offers every whole rate between its bounds. The
  slider is a row of WSGM's on the Performance tab beside the frame limit, and the same row on
  Steam's Display settings page; the Overlay draws it through `DescriptorRange.Stops`. A list of
  another length mounts a new slider rather than one holding a notch past the end.
- Discovery is cached for the primary target, resolution and colour depth. Display-change
  notifications and resume invalidate the snapshot; routine Overlay and Steam state reads reuse it
  without querying display topology. Concurrent readers share discovery, and stale results are
  discarded. A write revalidates the operating point first.
- One display change arrives as a burst of notifications, and each graphics topology refresh rereads
  every driver feature. `CoalescedRefresh` runs one at a time and at most one more after it.

## Variable refresh over IGCL

Verified on the same unit and date, unelevated. `ControlLib.dll` ships with the Intel driver and is
already in `System32`; IGCL initialises at v1.1. The internal panel reports
`IsIntelArcSyncSupported` across 30-120 Hz with the profile at `EXCELLENT`. Writing `OFF` and
restoring the saved parameter struct both succeed, and the read-back confirms each.

The graphics driver drives the panel's adaptive sync, so the transport belongs to the Intel graphics
engine in `external/libgpu-driver-interact`. Its saved WSGM publisher identity remains
`wsgm.gpu.intel`, preserving existing profiles and pins. WSGM projects the capability and owns its
application policy.

Four facts that cost real time to establish:

- Both enumerations are two-call: ask for the count with a null buffer, then fetch. Passing a buffer
  straight away returns nothing.
- A display is recognised by which output answers, never by index. The reference unit enumerates
  twelve display outputs of which one is real; the other eleven return `CTL_RESULT_ERROR_KMD_CALL`.
  An external display when docked is a different output with its own controls; the built-in panel
  carries the variable refresh role that Valve's Performance row uses.
- IGCL's `bool` is one byte. A managed `bool` is four and would shift every float after it.
- Every call passes its own `sizeof` in a `Size` field and the driver refuses a mismatch. That
  refusal is indistinguishable from "this machine has no variable refresh", so a layout drift would
  remove the feature silently. The sizes are 36 / 24 / 28 and are pinned by a test.

Turning the profile `OFF` collapses the reported range to 120/120, a second confirmation independent
of the profile enum. That is why this capability reports a verified read-back rather than an
applied-unverified one.

## Extended VRR range on the Acer Predator Atlas 8

The Atlas 8's BOE NS080WUM-LX1 panel advertises variable refresh from 48 Hz, and Intel's low frame
rate solution (LFC) doubles, triples or quadruples frames below that, which judders. "Extended VRR
range (28-120 Hz)" lowers the floor to 28 Hz the way the maintainer's
[Atlas8Tweaks VRR Fix](https://github.com/KillerPixelCrew/Atlas8Tweaks/tree/main/vrr-fix) does, and
replaces its sign-in task, since WSGM itself starts at sign-in. The panel facts, the floor fields
and the evidence are in the Acer family's
[PROVENANCE](../external/libhandheld/src/LibHandheld/Families/Acer/PROVENANCE.md#extended-vrr-range-2026-11-01).

It is opt-in, on the Device > Power page under "Variable refresh range" in the overlay and beside
the VRR switch on Steam's Display page and in Quick Access's "Display and frame rate". Both draw
`ExtendedVrrService`'s one status. The row appears only when LibHandheld's definition carries an
`ExtendedVrrPanel`, exactly one active display reports that panel's EDID, and the Intel driver
reports Arc Sync for it. An EDID that does not trace back to the validated physical EDID, or an
override another tool wrote, shows a refusal and changes nothing.

- **On**: the Intel state in force is saved once in `ExtendedVrrOriginal` in `config.json`
  (measured; the panel's factory state when an extended EDID is already written or loaded). The
  override is written to the panel's `Device Parameters\EDID_OVERRIDE` key through
  WindowsDeviceControl, read back, and the row says "Restart Windows to apply" until Windows reports
  it.
- **Every start while it is active**: after up to 90 seconds' wait for the Intel driver, WSGM checks
  that Intel reports the 28 Hz floor, writes Arc Sync Excellent through LibGPUDriverInteract's
  policy write when the profile is not already Excellent across 28-120 Hz, and turns LFC off through
  Intel's private VRR escape, unless "Low framerate compensation" is on. That switch appears under
  the range on every surface only while the range is active; its choice is saved as
  `ExtendedVrrLowFrameRateCompensation` (off by default, as the script) and applied at once. The
  high frame rate solution is left alone. Each write is read back and logged once; one that fails or
  gets no answer is reported on the row and never resent. Switching the row on again, or the next
  start, is the retry.
- **Off**: the override is removed, the saved Arc Sync profile and frame rate solutions are put back
  and the record cleared. While the extended EDID stays loaded the row says a restart finishes it. A
  restore that fails keeps the record, so switching it off again retries.

Arc Sync keeps one owner. These writes never go through the user's Arc Sync rows, which would end a
fixed refresh rate and hand the profile to the user, and they share `GpuExtendedVrrDriver`'s ordered
queue off the UI thread. While the range is active WSGM supplies Excellent across the panel's range
as the profile a released fixed refresh rate returns to (`SetRefreshRateBaselineAsync`), so a
refresh write never leaves the panel without its floor. While a fixed rate holds the panel, the
Excellent write waits for its release; turning the range off supplies the saved profile the same
way.

A standalone Atlas8Tweaks install (`%ProgramData%\AcerAtlasVrr\config.json`) is recognized: its
variants, the earlier test build's included, are this feature's own. The row shows it as active and
managed by that tool, and WSGM writes nothing but the baseline. While the tool's range is loaded the
"Low framerate compensation" switch is offered too, and using it hands the range to WSGM: the tool's
sign-in task and folder are removed, its EDID override and saved Intel state are kept, so the range
stays active without a restart and WSGM applies the switch from then on. Switching the row off
removes the tool's "Acer Atlas 8 VRR Repair" task and folder as well, restores the Intel state it
saved, and the row says so.

With Device Integration off there is no definition, so the row is hidden and nothing is read or
written: an override and Intel state already in place stay as they are. The uninstaller's
`--uninstall-restore` one-shot turns the range off when `ExtendedVrrOriginal` says WSGM turned it
on, whatever Device Integration is set to, through its own Intel driver session; a removed override
reports a restart. A standalone install is left in place. The panel's live behavior is the attended
pass's to confirm with the Atlas8Tweaks `VrrTest` tool.

## Driver-level VSync is a presentation mode, not a toggle

Intel has no `CTL_3D_FEATURE_VSYNC`. What it has is `CTL_3D_FEATURE_GAMING_FLIP_MODES`, a flag set
whose members are presentation modes, and the reference driver offers four of them: application
default, VSync on, Smooth Sync and capped FPS. That is why the capability is a choice rather than a
boolean, and why the offered set comes from the driver's own supported mask rather than a fixed
list.

The mode goes through IGCL like every other 3D feature, globally and per game. The Claw's first
implementation wrote `<adapter>\3DKeys\Global_AsyncFlipMode` instead, after a 2026-09-10 probe
concluded that IGCL could not set the mode: it read "an enable byte and a value of zero" and a write
changed nothing. The header explains that result. An enum value is one `uint32 EnableType` at the
start of the value union, so reading it as a flag followed by a value sees the low byte of the mode
as the flag and a permanent zero after it, and writing the mode into the second slot leaves the real
field untouched. The registry path worked, but the driver reads it only at start, so a change needed
a restart. The maintainer preferred direct driver control for that reason on 2026-09-29.

Evidence for the IGCL path, 2026-09-29, on an Alder Lake UHD laptop (`8086:4688`, driver
32.0.101.7088): the driver reports the feature as per-application capable and changeable live
(`LIVE_CHANGE`), and per-application writes of other enum features stored and read back exactly,
landing in the same `3DKeys` store as `<exe>_<Name>` values. That legacy driver refuses every flip
mode itself, so **setting the mode through IGCL is not yet verified on hardware**; it waits for a
Claw run.

## The GPU memory share is a driver setting, not an IGCL call

Intel's Shared GPU Memory Override decides how much system memory the integrated GPU may use. It is
not in IGCL: `ControlLib.dll` has four memory entry points and every one of them is a get. The
driver reads a percentage from `GpuSystemMemoryPinninglimit` under the display adapter's `GMM` key
when it initialises its memory manager, which is the whole reason the change only takes effect after
a restart.

Established on the reference unit on 2026-09-10 by driving Intel Graphics Software and watching what
moved, rather than by reading its exports:

- At rest the value read 57, which is Intel's documented default. Total physical memory was
  33,866,657,792 bytes and the adapter reported 19,327,352,832, which is 57.07% of it. That
  agreement is what ties the registry value to the feature.
- Setting the panel to 44% wrote 44 into exactly that value and nothing else. Not another value
  under the adapter, nothing under `HKLM\SOFTWARE\Intel` or `HKCU\SOFTWARE\Intel`, nothing in
  ProgramData. The only other artifact was Intel Graphics Software's own DPAPI-encrypted per-user
  settings blob, which the driver never reads.
- Pressing reset wrote 57 back rather than deleting the value. There is therefore no separate "has
  been changed" flag, and none is needed: the default is the literal 57. WSGM reports an absent
  value as 57 too, so an untouched machine still shows the control instead of hiding it.
- `qwMemorySize` did not move across either change. That is the restart requirement showing itself,
  and it is why a fresh write and the size the adapter reports legitimately disagree until reboot.

The adapter is matched rather than hard-coded: its index is `0001` on the reference unit and the
class also holds an unreadable `0000` beside it, so the search skips what it cannot read and refuses
when more than one candidate remains. The offered range is 13-87 percent, which is what Intel
Graphics Software shows on this machine. Intel publishes the default and a 10 GB system-memory
requirement but no formula for the bounds, so they are taken from the shipping control.

The setting is a persistent user choice like the charge limit, not a resource the driver runtime
borrows. It is not journalled and not restored on stop: putting it back would silently undo what the
user asked for. It is the one Intel setting still written to the registry, because IGCL has no call
for it, and the only one the Intel driver publishes as global-only with a restart timing. Only the
write is verified; the split itself is not.

## Source routes

| Concern                                    | WSGM policy and lifecycle                                                                                                                                                                                                                                                                                        |
| ------------------------------------------ | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Windows scheme, mode and processor policy  | [WindowsPowerPolicy](../src/WSGM/Core/Power/WindowsPowerPolicy.cs), [PowerSchemes](../src/WSGM/Core/Power/PowerSchemes.cs), [WindowsPowerModes](../src/WSGM/Core/Power/WindowsPowerModes.cs)                                                                                                                     |
| Device presets and AC/DC assignments       | [DevicePowerPolicy](../src/WSGM/Shell/Device/DevicePowerPolicy.cs), [DevicePowerPresets](../src/WSGM/Shell/Device/DevicePowerPresets.cs), [DevicePowerAssignments](../src/WSGM/Shell/Device/DevicePowerAssignments.cs), [IntegerRangeProjection](../src/WSGM/Shell/Device/IntegerRangeProjection.cs)             |
| Saved presets                              | [DevicePowerUserPresets](../src/WSGM/Core/Device/DevicePowerUserPresets.cs), [PowerPresetRows](../src/WSGM/Shell/Device/PowerPresetRows.cs), [DevicePowerSavedPresetsView](../src/WSGM/Overlay/DevicePowerSavedPresetsView.cs)                                                                                   |
| Display entry and return                   | [GameModeEntryTransaction](../src/WSGM/Shell/Desktop/GameModeEntryTransaction.cs), [DesktopReturnSequence](../src/WSGM/Shell/Desktop/DesktopReturnSequence.cs), [GameModeReturnRecovery](../src/WSGM/Shell/Desktop/GameModeReturnRecovery.cs)                                                                    |
| Connected-display settling and diagnostics | [DisplayArrivalWaiter](../src/WSGM/Shell/Display/DisplayArrivalWaiter.cs), [DisplayLayoutDiagnostics](../src/WSGM/Shell/Display/DisplayLayoutDiagnostics.cs)                                                                                                                                                     |
| Resolution, cadence and scaling            | [DisplayResolutionService](../src/WSGM/Core/Display/DisplayResolutionService.cs), [RefreshRateService](../src/WSGM/Core/Display/RefreshRateService.cs), [DisplayScale](../src/WSGM/Core/Display/DisplayScale.cs)                                                                                                 |
| Audio profile capture/apply                | [AudioProfileService](../src/WSGM/Shell/Audio/AudioProfileService.cs)                                                                                                                                                                                                                                            |
| Session display signals and download mute  | [ShellDisplayPresence](../src/WSGM/Shell/Display/ShellDisplayPresence.cs), [ShellDisplayChangeSignal](../src/WSGM/Shell/Display/ShellDisplayChangeSignal.cs), [DisplayPowerSignal](../src/WSGM/Shell/Display/DisplayPowerSignal.cs), [DisplayOffMuteService](../src/WSGM/Shell/Display/DisplayOffMuteService.cs) |
| Keep awake and timeout choices             | [KeepAwakeService](../src/WSGM/Shell/Power/KeepAwakeService.cs), [WakeLockHolders](../src/WSGM/Core/Power/WakeLockHolders.cs), [DisplayTimeouts](../src/WSGM/Shell/Display/DisplayTimeouts.cs)                                                                                                                   |

Reusable Windows calls and their result contracts are documented in the
[Windows Device Control reference](../external/windows-device-control/README.md). GPU-specific
controls belong to the [graphics packages](plugin-system.md#graphics-packages-wsgmgpu).
