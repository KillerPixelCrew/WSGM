# WSGM setup

This scope owns `WSGM.Setup.exe`: install composition, hardware-driven integration and component
selection, privilege boundaries, updates, repair, rollback and uninstall. Read docs/boot-and-shell.md,
docs/elevation.md, and the relevant device or input document before changing behavior. The approved
screen design is `docs/mockup.html`; keep flow, wording and layout aligned with it. One
deliberate changes since (maintainer, 2026-09-25): Customize is its own step after Profile in every install, update and repair, not a panel on Profile.
Each switch there has a short description, and a NEW badge marks what WSGM 1.0.0 (the tree before
`db0b0527`) did not have. A feature added later gets the badge too. The hardware page lets the user decline the
built-in handheld integration (for Handheld Companion and similar tools); a fresh install's profile starts from Full with
the plugin and Minimal without it, until the user picks a level or changes a switch.

## Invariants

- Setup is one elevated process. The product lives under `%ProgramFiles%\WSGM` (`App`, `Plugins`,
  `Setup`); per-user state stays in `%LOCALAPPDATA%\WSGM`, and setup's own machine records
  (`components.json`, `bundle.json`, `setup.log`) in `%ProgramData%\WSGM`. Keep that boundary
  explicit. Setup starts WSGM itself only after the install, the way the Inno installer did.
  `SetupEngine` takes those three roots from `Detect`, so tests run it against temporary folders.
- Per-user work follows the elevated account, so `Detect` refuses before any change when the
  session's signed-in account differs from it (another account's administrator credentials). This is
  functional correctness, not a security boundary.
- The WSGM csproj Version is the only version source. WSGM.Setup.csproj reads it; do not introduce
  another copy. Setup compares all four assembly version parts; the fourth is the commit-count
  revision, so a newer build of the same release is an update, and a registered version without a
  revision is older than any revisioned build.
- Preserve the supported Windows and architecture checks and the Steam prerequisite. Fail with an
  actionable message before modifying the machine.
- Pure LibHandheld detection selects one exact model without opening hardware. The hardware page
  preserves the model's hardware-verification caution and permits declining integration. Its
  `HasController` and `HardwareAccess` decide optional controller and InpOut components. PawnIO is
  installed on every PC because WSGM's CPU sensors read through it.
  No exact match leaves integration off. A failure of an optional driver step never rolls back WSGM.
  Record components actually installed by WSGM and offer their removal at uninstall; pre-existing
  drivers remain unowned. Restart requirements are typed driver outcomes, never parsed prose.
- Graphics plugins (`wsgm.gpu`) follow the present display adapters, not the device choice: every
  match is recommended and checked, several at once, and nothing else is offered. Every run,
  including updates and repairs, adds matched ones not yet installed; installed ones are kept.
- Setup asks every first-run choice once, through setup answers that WSGM exports and applies
  (`--export-setup-answers`, `--setup --answers`). Never let a repair, an update or a quiet install
  rewrite a start mode or an integration switch the user has already chosen. Apply the Steam
  autostart takeover only on explicit consent, never under `/quiet` on a fresh install.
- Stop the service before replacing runtime files. Stage `App` beside the installed one and swap it
  through `App.previous`, so an interrupted or failed install rolls back to a startable WSGM.
- The exit events, shell mutex, device-owner marker and anchor recovery event are a cross-version
  contract with the running WSGM. Keep their names, access rights, waits and order; the setup
  contract tests pin them.
- Setup asks running WSGM to perform its bounded Steam and launch-wrapper pre-stop. Steam that is
  still running, in any mode including uninstall, gets the same graceful `steam://exit` from setup,
  never a termination; setup never
  terminates Steam or a wrapper, and refuses replacement while either still owns a live game tree.
  Force stops are limited to WSGM's own images in setup's session.
- Turning off other handheld managers (Full mode) changes their start types, tasks and known package
  activation flags. On the exact Atlas definition it also disables only the attributed controller
  keyboard leaf. Record each change before making it, propagate restart-required status, and never
  end a process or uninstall anything. Uninstall restores
  exactly what was recorded. Only the user's choice applies it; a quiet fresh install never does.
- Steam Input shim cleanup must ask the runtime ownership logic to reconcile it. Never delete or
  replace a Steam DLL merely because its filename matches.
- Restart-required state is reserved for the USB/IP step and genuine operating system requirements.
  Quiet runs must not invent an interactive restart; a quiet run that needs the driver-update restart
  below exits with code 6 and leaves it to the caller.
- The USB/IP driver cannot be replaced on a boot where anything has attached to it: the installer restarts the USB hubs
  and its teardown blocks behind the attachment, which hangs the upgrade with no way out but a hard reset (upstream
  #188). WSGM attaches its pad seconds after sign-in, so the upgrade takes two runs: the first only asks the script
  (`-CheckOnly`) and, when an update is due, disables the sign-in service, schedules a `/finishdrivers` RunOnce and
  ends on the restart page (`RestartPage`, one button: Restart now); the second, `/finishdrivers`, is the only run
  that installs, and it runs just the driver step and `--install` for the service. The mode is the authority: no
  marker file and no start-type readback. Never skip the driver step on presence alone, never install outside
  `/finishdrivers`, and never start WSGM while the restart is pending; `docs/device-integration.md` has the reasoning.
- Each page declares what the close box does (`Page.OnClose`: Close, Ask or Refuse, with `CloseQuestion` for the
  Ask text). Progress refuses, finished and refusal pages close, everything else asks through `ConfirmClosePage`.
  `RequestClose` on the view model only dispatches on that; the pages' own buttons close through `CloseRequested`.
- Uninstall removes only WSGM-owned files and restores shell, service, driver and input state in a
  recoverable order. The HidHide cleanup always runs, even when HidHide stays installed; an
  unverified cleanup is reported with the device paths and keeps the ownership ledger. A driver that
  was present before WSGM is never offered for removal.
- RTSS is the only component setup downloads. It installs RTSS only when the answers' `rtss` switch
  is on and no RTSS is registered, fetches exactly the build `RtssInstaller` pins, runs it only when
  the SHA-256 matches, never retries a failed download (a body that stops arriving is one) or
  install, and never lets that step stop setup. Uninstall leaves RTSS installed. Bump the version,
  URL, entry name and hash together.
- A WSGM 1.0 install is removed through its own Inno uninstaller before 2.0 installs. Setup never
  installs on top of it and never carries its files over.

Validate setup work with the setup tests, the full gate under the root validation policy, and
build.ps1 when a real setup artifact is required. Exercise install, update, repair, rollback and
uninstall paths for any ownership or sequencing change; those are live-machine actions and need the
maintainer's direction.
