# WSGM contributor guide

The maintainer's current instructions win over guides, plans and skills. A nearer AGENTS.md adds
domain rules. Deliver the requested implementation and honest proof; process must shorten delivery.
The validation budget below overrides older gate recipes in skills and documentation.

## Delivery

- Finish the requested backend, controls, runtime transitions, dependencies and both UI surfaces.
  Plans, metadata and fixtures are not implemented features. Correct the responsible owner;
  reuse existing services and avoid speculative frameworks or repeated review handoffs.
- Preserve unrelated changes. Give workers separate writable paths and bounded outcomes. One owner
  runs shared formatting, builds and deployment; do not run those concurrently.
- Continue an already authorized task branch. Otherwise commit and push to `master` here and
  `wsgm` in external/viiper. Create no branch, worktree, clone or PR without direction. Push changed
  submodules before recording their gitlinks.
- An approved implementation needs no second permission round. For an authorized development
  deployment use eng/dev-deploy.ps1; it owns stopping WSGM/Steam, swapping files and restarting.
  Do not ask the maintainer to close WSGM manually or overwrite a running application's files.
- "Release", "release the latest changes" and "publish a release" mean publishing a GitHub release:
  prepare the release version and notes, build the full setup locally with build.ps1, create the tag
  at the released commit and upload the installer and checksum. The request authorizes those steps;
  do not ask again or stop at a local build. Only an explicitly local/test setup request stops at
  local artifacts. Treat the maintainer's release request as acceptance. Keep release notes focused
  on shipped changes and upgrade instructions. Report the release link and checks run briefly.
  Include outstanding acceptance or deferred validation in release communications only on request.
- Before drafting GitHub release notes, read the previous published WSGM releases and follow the
  layout in [WSGM 3.1.2](https://github.com/KillerPixelCrew/WSGM/releases/tag/3.1.2). Keep its order
  for the version heading, short summary, Changed and Fixed, upgrade instructions, compare link,
  Support, and fenced SHA-256 checksums. Copy its Support section with the Ko-fi button and verify
  the published notes against the reference.

## Source and ownership

- Start cross-project work with `.agents/skills/wsgm/SKILL.md`; it maps owners, reusable elements
  and specialist skills. `.claude/skills` aliases those canonical files. Tracked files and WSGM.slnx
  define the topology; retired projects under untracked output are not source.
- docs/README.md starts documentation, docs/decisions.md owns product decisions, and
  `_plan/implementation-todo.md` tracks progress. `_plan/2.0-decisions.md` is outdated.
- `src/WSGM` owns application policy/UI. Launch de-elevates and holds input leases; PackagedLaunch
  launches imported packaged games; LogonService starts WSGM at logon; Setup installs.
  WSGM.Plugin.Sdk is the common MIT extension contract. Read IR's README/protocol.md before editing it.
- LibHandheld owns exact detection, protocols and physical input; LibGPUDriverInteract owns GPU
  drivers; WindowsDeviceControl owns Windows primitives; SteamUiToolkit owns Steam UI mechanics.
  These and other pinned/vendored dependencies live in `external/`. Keep WSGM adapters/policy in WSGM.
- Hardware evidence is attended and recorded in the family PROVENANCE beside its LibHandheld code.
- Search `_ref` with `rg --hidden --no-ignore`; it is evidence, not build input. Its decompiled HC
  1.3.1.6 is newer than public source. HC is primary for Windows and ROG Ally, buttons included;
  HHD cross-checks gaps. Dated hardware notes are historical evidence, never fresh passes.
- Target `net10.0-windows`; use `net10.0-windows10.0.19041.0` only for WinRT or WindowsDeviceControl.
  When moving a feature, account for every declaration in its old home.

## Product invariants

- Run at most one exact LibHandheld definition. Device Integration off means no device lifecycle,
  controller target, hardware writes or AutoTDP; independent features keep working.
- Never gate writes or commands on readback. Write as HC does and publish accepted values. Never
  automatically retry an uncertain write; resolve its state or require a user action. Visibility is
  decided at start: services settle values, and only a setting that fails that test is hidden.
- High-rate input and telemetry allocate and log nothing per sample. Remote testers are ordinary
  users: diagnose from wsgm.log and reference source, never ask them for developer probes.
- Settings configures WSGM. Windows/external-state controls belong in Overlay and Steam Quick
  Access, subject to the two exceptions in docs/decisions.md. Every Big Picture feature has Overlay
  parity through the same backend, actions and state, using each surface's established controls.

## UI design

- Use [WSGM UI](.agents/skills/wsgm-ui/SKILL.md) for UI design, implementation and review. Read the
  owning UI guide, existing controls and current screens before changing a workflow.
  Design the complete browse/create/edit/use/back flow, including empty, loading, unavailable,
  failure and recovery states. Backend integration and a collection of fields alone do not finish UI work.
- Give each screen a clear hierarchy: purpose and current scope, primary action, content, then
  supporting controls. Collections use readable cards or native lists with useful content previews,
  names, status and concise metadata. Show selection and failures without requiring an item to open.
- Editors give the document, image or other content the main workspace. Keep frequent tools compact
  and nearby; put organization, advanced properties and destructive actions in focused secondary
  views or contextual controls. Avoid permanent stacks of every possible command around the content.
- In Steam, use a native control where one fits. A new element is welcome whenever the design needs
  it, provided it is Steam-styled (palette, type, radius, `gpfocus` focus, controller navigation)
  and built once in the toolkit UI kit, never as one-off page HTML. In the Overlay use the
  established controls, shared theme tokens and in-window surfaces. The WSGM Steam and WSGM Overlay
  design systems (linked from the UI skills) are the visual reference. Extend shared helpers for
  reusable behavior. Follow each surface's navigation and visual language, with the same backend,
  actions and state on both.
- Make creation follow the user's task: select the source/context, supply sensible defaults, then
  confirm any required details. Keep names editable, explain failures where they occur, confirm
  destructive actions and preserve files and drafts on cancellation. Never expose implementation
  details as ordinary workflow steps.
- Fit the actual controls pane and the 980 x 640 DIP Overlay floor. Check compact and larger sizes,
  resizing, long names/paths and populated/empty/error cases. Keep primary actions and Back reachable;
  prevent clipped labels, overlapping footers and horizontal overflow. Use deliberate scrolling.
- Preserve keyboard, controller, mouse, touch and pen semantics supported by the feature: visible
  focus, meaningful accessible names, predictable Back, input ownership and draft/selection/scroll
  retention through state refresh. Load previews only when needed and release owned resources on exit.
- Render affected layouts and personally inspect the images. Review live Steam screenshots for
  authorized Steam UI work before claiming visual acceptance; compilation and synthetic component
  checks do not establish appearance or input usability. Correct visible defects within the same
  task, follow the validation budget below, and state genuine live/hardware gaps plainly.

## Validation budget

- Manual testing comes first: build, perform the authorized deployment and let the maintainer try
  it. Tests/coverage wait for that report unless requested sooner. A manual regression report
  already satisfies this condition for its fix.
- Choose one useful batch from the diff: warning-free Release compilation, relevant tests and
  affected asset/UI checks. Reuse successful results while their inputs are unchanged. Committing,
  pushing or a documentation-only edit does not invalidate code checks.
- Every feature's closing batch also checks that Steam's UI still takes WSGM's patches, whether or
  not the feature touched Steam code: eng/check-steam-fingerprints.mjs against the installed client
  and the latest snapshot of the other channel (Stable and Beta are both supported), plus
  `npm run steam-assets:claims`. After an authorized deployment, once Steam has fully started,
  confirm from wsgm.log (eng/check-steam-patch-health.mjs) that every patch reached Verified. A missing or ambiguous fingerprint, an
  Incompatible patch or one that never verifies is a defect to fix in the same task; never set it
  aside as unrelated or pre-existing. That is how silent Steam UI changes get caught.
- Verified means a patch installed, not that its rows render. Before any release, and after any
  Steam client update, take live CEF screenshots (after the Steam debugging preflight) of every
  surface WSGM touches: each Quick Access tab, including Valve's own rows WSGM redraws such as
  Performance's overlay level, every WSGM Settings page and every routed WSGM page. Compare them
  with the previous release's screenshots or the UI baselines. A missing or empty row is a release
  blocker. Never report Steam acceptance from logs, fingerprints or patch health alone; if the
  screenshot pass did not run, say so and do not publish.
- Do not automatically run eng/verify.ps1 for an initial feature, follow-up, PR or push. The full
  gate needs an explicit request, or a change to shared validation infrastructure that requires it.
  Name that concrete reason before starting; "there is a PR" or "broad impact" alone is insufficient.
- A requested full gate owns formatting, compilation, tests and coverage. Never precede it with a
  separate solution-wide cleanup and another complete build/test batch. If those checks already
  passed on the same source, reuse that proof instead of launching a duplicate gate merely for
  a committed-head result. Fix isolated failures and rerun only their affected checks.
- Rider Full Cleanup remains the C# authority. Keep the whole project clean and formatted, but
  do not launch cleanupcode for every small edit. When whole-project cleanup is requested, run it
  once over src/tests for the coherent increment; do not repeat it inside another validation pass
  on unchanged C#. Ordinary work does not implicitly request it. Match existing style for tiny fixes.
- C#: expanded braces, `var` locals, no trailing commas in multiline lists, explicit `new` types
  when the target is not evident, named arguments on literals. Overrides live in .editorconfig;
  WSGM.slnx.DotSettings supplies Rider's profile settings.
- Format changed Prettier-owned files before committing. Avoid repository-wide formatting for a
  small Markdown/JSON/JS edit. Instruction-only edits need no Rider, compilation or full gate.
- For changed UI layout, render affected cases, review images, promote only named baselines with
  eng/update-ui-baselines.ps1, then rerun those cases. VIIPER changes require
  eng/build-viiper.ps1 -Validate; build scripts retain their required native validation.
- Do not enable or poll CI. Long commands get one tracked execution and bounded completion waits;
  retain raw output in artifacts and return compact results. Do not repeatedly read unchanged log
  tails, narrate polls or spend reasoning tokens waiting. Delegate a long build/check batch when
  useful so the main chat stays available. A slow command gets one targeted health check.
- Record source/artifact identities and proof limits once. State deferred tests; never call an
  interrupted check a pass or lower an acceptance requirement to fit a budget.

## Live safety and maintenance

- Opening Settings and --overlay-test are safe. Early restore-shell must work without config,
  logging, Avalonia or GPU initialization. Shell/boot changes, plugin/service installation,
  attended hardware probes and deployment require the maintainer's direction; authorization persists.
- Before a live CEF connection, confirm from this run's Steam logs that Steam and Big Picture fully
  started. Endpoint reachability/a visible window is insufficient. Follow the Steam debugging skill;
  an incomplete preflight authorizes neither connecting nor force-closing Steam.
- Inspect known Steam modules by literal ID. Never sweep the registry, instantiate unknown exports
  or evaluate arbitrary JS. tools/WsgmLibTest scripts and close_page are attended mutations.
- CLAUDE.md symlinks to its sibling AGENTS.md. Edit AGENTS.md only and run the lightweight
  eng/check-agent-guidance.ps1 after guidance changes.
- build.ps1 stages the complete setup. src/WSGM/WSGM.csproj owns the release Version; its fourth
  component is the commit count so prerelease installers update each other. Never bump Version
  for a test build. Write natural, concise prose without canned AI phrasing or em dashes.

## Skill routing and discovery

Use `.agents/skills/wsgm-contributor/SKILL.md` for code conventions, cleanup and contribution review,
paired with `.agents/skills/wsgm/SKILL.md` for ownership. Then use the owning skill:

- Application lifecycle, config and services: `wsgm-core`; workflows and controls: `wsgm-ui`.
- Handheld host integration: `wsgm-device-sdk`; library detection/protocols/recovery: `libhandheld`.
- Steam feature implementation: `wsgm-steam-cef-toolkit`; diagnosis: `wsgm-steam-cef-debugging`;
  reusable transport, bridge, patches and UI kit: `steam-ui-toolkit`.
- GPU driver mechanisms: `libgpu-driver-interact`; Windows primitives: `windows-device-control`.
- Steam Input leases and recovery: `steam-input-lease`; virtual controller backend: `viiper`.

All names resolve under `.agents/skills/<name>/SKILL.md`; `.claude/skills/<name>` aliases them.
Submodule skills are canonical inside the owning submodule's `.agents/skills` and are linked into
both root discovery directories. Resolve a link to its owner before interpreting repo-relative
paths. Do not copy their instructions into WSGM or rely on nested skill auto-discovery. When adding
a submodule skill, expose it in both root directories and retain the submodule's local Claude alias.
