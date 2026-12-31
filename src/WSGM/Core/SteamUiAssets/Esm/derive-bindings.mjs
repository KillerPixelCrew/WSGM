// Works out where Steam's ES module bundle keeps the bindings WSGM's gates look up.
//
// Steam's Vite client exposes no module registry, and every update renames its chunks and minified
// identifiers. So nothing here is recorded per Steam build: the bindings are found in the bundle that
// is actually installed, by the names its authors typed. The file runs unchanged in two places:
//
//   - in a worker inside Steam's page (SteamUiToolkit starts it, built into SteamEsmDeriver.js), and
//   - in Node, for eng/check-steam-fingerprints.mjs and eng/build-steam-esm-bindings.mjs.
//
// It reads declarations and export aliases and never runs Steam's code. Keep it free of imports and of
// anything only one of the two hosts has.
//
// Every binding group is its own section. A section whose source changed is reported in `missing` and
// leaves only the features that use it unavailable; it must never take the others down with it.

/**
 * Derives the binding plan of one client.
 * @param client `entry` names the entry chunk and `chunks` maps every chunk's file name to its source.
 * @param parser Prettier's meriyah parser: `parse`, `locStart` and `locEnd`.
 * @returns The plan without chunk hashes, and the sections that could not be found, with the reason.
 */
export function deriveSteamEsmBindings(client, parser) {
  const { entry } = client;
  const missing = [];
  const section = (name, bindSection) => {
    try {
      bindSection();
    } catch (error) {
      missing.push({ section: name, error: String(error?.message ?? error) });
    }
  };
  const catalog = new Map();
  const range = (node) => [parser.locStart(node), parser.locEnd(node) - parser.locStart(node)];
  const declarations = (file) => {
    if (catalog.has(file)) return catalog.get(file);
    const source = client.chunks.get(file);
    const program = parser.parse(source, {});
    const entries = program.body
      .flatMap((node) => node.declarations ?? [node])
      .filter((node) => node.id?.type === "Identifier")
      .map((node) => ({
        node,
        file,
        source: source.slice(parser.locStart(node), parser.locEnd(node)),
      }));
    const exports = program.body
      .flatMap((node) => node.specifiers ?? [])
      .filter((node) => node.type === "ExportSpecifier");
    const parsed = { entries, exports, statements: program.body };
    catalog.set(file, parsed);
    return parsed;
  };
  const optional = (tokens, file = null, predicate = () => true) => {
    const selected = [];
    for (const [name, source] of client.chunks) {
      if ((file && name !== file) || !tokens.every((token) => source.includes(token))) continue;
      selected.push(
        ...declarations(name).entries.filter(
          (entry) => tokens.every((token) => entry.source.includes(token)) && predicate(entry.node),
        ),
      );
    }
    return selected.length === 1 ? selected[0] : null;
  };
  const required = (tokens, file = null) => {
    const entry = optional(tokens, file);
    if (!entry) throw new Error("Steam ESM declaration must be unique: " + tokens.join(", "));
    return entry;
  };
  const chunks = new Map();
  const groups = [];
  const bind = (key, file, node) => {
    const offset = parser.locStart(node);
    const text = client.chunks.get(file).slice(offset, parser.locEnd(node));
    // A class-name string the build emitted inline binds as its literal; the chunk hash pins it.
    const literalClass =
      (node.type === "Literal" || node.type === "TemplateLiteral") && /^(`|")[\w-]+\1$/u.test(text);
    if (!literalClass && (node.type !== "Identifier" || text !== node.name)) {
      throw new Error(`The ${key} binding range is outside its owning chunk.`);
    }
    if (!chunks.has(file)) {
      const candidates = [
        ["useStoreQuery called outside of a <StoreQueryRoot>"],
        ["onChangeComplete", "notchCount", "valueSuffix", "explainerTitle"],
        ["GetControllerListHandler"],
        ["Attempting to localize token", "Unable to find localization token"],
        ["flow-children", "onActivate", "focusClassName", "focusWithinClassName"],
        ["ReactQueryDevtools", "offlineFirst"],
        ["CreateVirtualKeyboardRef.bind"],
      ];
      const { exports } = declarations(file);
      let anchor;
      for (const tokens of candidates) {
        const entry = optional(
          tokens,
          file,
          (n) =>
            (n.type === "FunctionDeclaration" || n.init?.type === "ClassExpression") &&
            exports.some((s) => s.local.name === n.id.name),
        );
        if (!entry) continue;
        const aliases = exports.filter((s) => s.local.name === entry.node.id.name);
        if (aliases.length === 1) {
          anchor = range(aliases[0].exported);
          break;
        }
      }
      if (!anchor) {
        // Any exported function closes over the same module scope, which is all the anchor is for.
        const functions = new Set(
          declarations(file)
            .statements.filter((node) => node.type === "FunctionDeclaration")
            .map((node) => node.id.name),
        );
        const exported = exports.find((s) => functions.has(s.local.name));
        if (exported) anchor = range(exported.exported);
      }
      if (!anchor) throw new Error("No exported function anchor for " + file);
      chunks.set(file, {
        url: client.urls.get(file),
        anchor,
        bindings: [],
      });
    }
    chunks.get(file).bindings.push({ key, range: range(node) });
    return key;
  };
  const add = (tokens, keys, direct = false) => groups.push({ tokens, keys, direct });
  const fromDeclaration = (key, tokens, owner = null) => {
    const found = required(tokens, owner);
    return bind(key, found.file, found.node.id);
  };
  const walk = function* (node) {
    if (!node || typeof node !== "object") return;
    if (node.type) yield node;
    for (const child of Object.values(node)) {
      if (child && typeof child === "object") yield* walk(child);
    }
  };
  const property = (node, name) =>
    node?.properties?.find((p) => (p.key?.name ?? p.key?.value) === name)?.value;
  const literal = (node, value) =>
    [...walk(node)].some(
      (n) => n.value === value || (n.type === "TemplateElement" && n.value?.cooked === value),
    );
  const only = (nodes, label) => {
    if (nodes.length !== 1) throw new Error(`Expected one ${label}; found ${nodes.length}.`);
    return nodes[0];
  };
  const published = (key, member) => {
    const assignments = declarations(main)
      .statements.filter((s) => s.type === "ExpressionStatement")
      .flatMap((s) => [...walk(s)])
      .filter(
        (n) =>
          n.type === "AssignmentExpression" &&
          n.left.object?.name === "window" &&
          n.left.property?.name === member &&
          n.right.type === "Identifier",
      );
    return bind(key, main, only(assignments, `${member} publication`).right);
  };
  const qam = optional(["QuickAccessMenuBrowserView"]);
  // The chunk that holds Steam's UI. Any of its landmarks finds it; the largest chunk is the last resort.
  const main =
    qam?.file ??
    optional(["MainNavMenuContainer", "GetVROverlayKey"])?.file ??
    optional(["SetCurrentBrowserAndBackstack", "SetGoBackOverride", "bCanChangeURL"])?.file ??
    [...client.chunks].reduce((a, b) => (b[1].length > a[1].length ? b : a))[0];
  // The module object a member is read from most often, for React and its JSX runtime, whose own source
  // carries no name of its importer.
  const calledOwner = (member) => {
    const source = client.chunks.get(main);
    const seen = new Map();
    for (const match of source.matchAll(
      new RegExp(`(?<![\\w$.])([A-Za-z_$][\\w$]*)\\.${member}\\b`, "gu"),
    )) {
      const found = seen.get(match[1]) ?? { count: 0, at: match.index };
      found.count++;
      seen.set(match[1], found);
    }
    const [name, { at }] = [...seen].reduce((a, b) => (b[1].count > a[1].count ? b : a));
    return {
      type: "Identifier",
      name,
      start: at,
      end: at + name.length,
      range: [at, at + name.length],
    };
  };
  section("quickAccess", () => {
    add(["QuickAccessMenuBrowserView"], [bind("qam", main, qam.node.id)]);
  });
  section("queryClient", () => {
    const queryClient = only(
      declarations(entry).entries.filter(
        ({ node }) =>
          node.init?.type === "NewExpression" && property(node.init.arguments[0], "defaultOptions"),
      ),
      "Steam query client",
    );
    add(["ReactQueryDevtools", "offlineFirst"], [bind("queryClient", entry, queryClient.node.id)]);
  });
  section("mainMenu", () => {
    const mainMenu = fromDeclaration("mainMenu", ["MainNavMenuContainer", "GetVROverlayKey"], main);
    const mainMenuPanel = fromDeclaration(
      "mainMenuPanel",
      ["#MainMenu_Title", "SetFocusedDesktopStream", "onFocusWithin"],
      main,
    );
    add(["#MainMenu_Title", "MainNavMenuContainer"], [mainMenu, mainMenuPanel]);
    add(["#MainMenu_Title", "RunnningAppSeparator"], [mainMenuPanel]);
  });
  section("windowHook", () => {
    const windowProvider = required(["VirtualKeyboardManager", "instance", ".Provider"], main);
    const contextProvider = only(
      [...walk(windowProvider.node)].filter(
        (node) =>
          node.type === "MemberExpression" &&
          node.property?.name === "Provider" &&
          node.object.type === "Identifier",
      ),
      "Steam window context provider",
    );
    const windowHook = only(
      declarations(main).entries.filter(({ node }) => {
        const call =
          node.init?.type === "ArrowFunctionExpression" && node.init.params.length === 0
            ? node.init.body
            : null;
        return (
          call?.type === "CallExpression" &&
          call.callee.property?.name === "useContext" &&
          call.arguments[0]?.name === contextProvider.object.name
        );
      }),
      "Steam window context hook",
    );
    add(
      ["createContext(null)", "VirtualKeyboardManager", "instance"],
      [bind("windowHook", main, windowHook.node.id)],
    );
  });
  section("browserBar", () => {
    const browserBar = optional(["bCanChangeURL", "DisplayURL", "onEnterKeyPress"], main);
    if (browserBar)
      add(
        ["URLInput", "onEnterKeyPress", "bCanChangeURL", "GetGameInputSupportLevel"],
        [bind("browserBar", main, browserBar.node.id)],
      );
  });
  section("browserFrame", () => {
    add(
      ["BrowserBackstack", "SetCurrentBrowserAndBackstack", "SetGoBackOverride"],
      [
        fromDeclaration(
          "browserFrame",
          ["SetCurrentBrowserAndBackstack", "SetGoBackOverride", "bCanChangeURL"],
          main,
        ),
      ],
    );
  });
  section("notices", () => {
    const noticeTemplate = only(
      declarations(main).entries.filter(
        ({ node, source }) =>
          source.includes("Missing activate function") &&
          [...walk(node)].some(
            (n) =>
              n.type === "ObjectExpression" &&
              property(n, "eUIMode") &&
              property(n, "onActivate") &&
              property(n, "children"),
          ),
      ),
      "Steam notification template",
    );
    add(
      ['controller:"notification",method:', "Missing activate function"],
      [
        fromDeclaration(
          "noticeRenderer",
          ["controller:", "notification", "method:", "group"],
          main,
        ),
        bind("noticeTemplate", main, noticeTemplate.node.id),
      ],
    );
  });
  section("controllers", () => {
    add(
      ["GetControllerBySerial", "m_unboundControllerList"],
      [published("controllers", "ControllerStore")],
    );
  });
  section("controllerEditor", () => {
    add(
      ["m_pendingEditingConfiguration", "EnsureEditingConfiguration"],
      [published("controllerEditor", "controllerConfiguratorStore")],
    );
  });
  section("steamUiStore", () => {
    add(
      ["m_GamepadUIAudioStore", "m_bHomeAndQuickAccessButtonsEnabled"],
      [published("steamUiStore", "SteamUIStore")],
    );
  });
  section("settingsStore", () => {
    add(
      ["get clientSettings()", "m_setDeferredSettings"],
      [published("settingsStore", "settingsStore")],
    );
  });
  section("notificationStore", () => {
    add(
      ["m_nNextTestNotificationID", "ProcessNotification(", "RemoveGroupFromTray("],
      [published("notificationStore", "NotificationStore")],
    );
  });
  section("libraryClasses", () => {
    const libraryClasses = only(
      declarations(main).entries.filter(
        ({ node }) =>
          node.init?.type === "ObjectExpression" &&
          property(node.init, "ControllerSupportIcon") &&
          property(node.init, "LibraryItemIcons") &&
          property(node.init, "LibraryItemBox"),
      ),
      "library tile class map",
    );
    add(
      ['ControllerSupportIcon:"', 'LibraryItemIcons:"', 'LibraryItemBox:"'],
      [bind("libraryClasses", main, libraryClasses.node.id)],
      true,
    );
  });
  section("libraryTile", () => {
    const libraryTile = required(
      ["appportrait_", "bHideCompatIcons", "eForceHWCompatDisplay"],
      main,
    );
    const tileCalls = [...walk(libraryTile.node)].filter(
      (node) =>
        node.type === "CallExpression" &&
        node.arguments[0]?.type === "Identifier" &&
        property(node.arguments[1], "overview"),
    );
    const tileBadge = only(
      tileCalls.filter(
        (call) =>
          property(call.arguments[1], "display") && property(call.arguments[1], "className"),
      ),
      "library compatibility badge",
    );
    const fallbackBadge = only(
      [...walk(libraryTile.node)].filter(
        (n) =>
          n.type === "LogicalExpression" &&
          client.chunks
            .get(main)
            .slice(parser.locStart(n.left), parser.locEnd(n.left))
            .includes("BIsMusicAlbum") &&
          n.right.type === "AssignmentExpression" &&
          tileCalls.includes(n.right.right),
      ),
      "library input badge",
    ).right.right;
    add(
      ["ControllerSupportIcon", "appportrait_"],
      [
        bind("libraryTile", main, libraryTile.node.id),
        bind("libraryBadge", main, tileBadge.arguments[0]),
        bind("libraryFallbackBadge", main, fallbackBadge.arguments[0]),
      ],
    );
  });
  section("gameStats", () => {
    const lastPlayedTitle = "#AppDetails_SectionTitle_LastPlayed";
    const lastPlayed = required([lastPlayedTitle, "getLastPlayed"], main);
    const stat = only(
      [...walk(lastPlayed.node)].filter(
        (n) =>
          n.type === "CallExpression" &&
          n.arguments[0]?.type === "Identifier" &&
          literal(property(n.arguments[1], "label"), lastPlayedTitle),
      ),
      "native game stat",
    );
    const candidates = declarations(main).entries.filter(
      ({ source }) =>
        source.includes(lastPlayed.node.id.name) && source.includes("BUserHasContentToClaim"),
    );
    const playBar = only(candidates, "game stats owner");
    const stats = only(
      [...walk(playBar.node)].filter(
        (n) =>
          n.type === "CallExpression" &&
          (n.arguments[0]?.value === "div" || literal(n.arguments[0], "div")) &&
          property(n.arguments[1], "className")?.type === "Identifier" &&
          [...walk(property(n.arguments[1], "children"))].some(
            (child) =>
              child.type === "CallExpression" &&
              child.arguments[0]?.name === lastPlayed.node.id.name,
          ),
      ),
      "game stats container",
    );
    add(
      ['GameStatsSection:"', 'PlayBarDetailLabel:"', 'LastPlayedInfo:"'],
      [
        bind("GameStatsSection", main, property(stats.arguments[1], "className")),
        bind("NativeStat", main, stat.arguments[0]),
      ],
    );
  });
  section("react", () => {
    add(
      ["react.transitional.element", "useState", "cloneElement", "createElement"],
      [bind("react", main, qam?.node.init?.callee?.object ?? calledOwner("useMemo"))],
      true,
    );
  });
  const findMember = (node, property) => {
    const stack = [node];
    const matches = new Map();
    while (stack.length) {
      const value = stack.pop();
      if (!value || typeof value !== "object") continue;
      if (
        value.type === "MemberExpression" &&
        value.object.type === "Identifier" &&
        value.property.name === property
      ) {
        matches.set(value.object.name, value.object);
      }
      stack.push(...Object.values(value));
    }
    if (matches.size !== 1) throw new Error("Expected one native " + property + " owner.");
    return matches.values().next().value;
  };
  section("jsx", () => {
    let owner;
    try {
      owner = findMember(qam?.node, "jsx");
    } catch {
      owner = calledOwner("jsx");
    }
    add(["react.transitional.element", ".jsx", ".jsxs"], [bind("jsx", main, owner)], true);
  });
  section("brightness", () => {
    add(
      ["m_flDisplayBrightness", "is_display_brightness_available"],
      [
        fromDeclaration(
          "brightnessClass",
          ["m_flDisplayBrightness", "m_msgSettings", "RegisterForBrightnessChanges"],
          main,
        ),
      ],
    );
  });
  section("performance", () => {
    add(
      ["SteamClient.System.Perf", "RegisterForStateChanges", "m_msgState"],
      [
        fromDeclaration(
          "performanceClass",
          ["CreateSettingsUpdateRequest", "RegisterForStateChanges", "m_msgState"],
          main,
        ),
      ],
    );
  });
  section("audio", () => {
    const audio = required(
      ["RegisterOrUpdateDevice", "RegisterForDeviceAdded", "m_bAvailable"],
      main,
    );
    const instances = declarations(main).entries.filter(
      ({ node }) =>
        node.init?.type === "NewExpression" && node.init.callee.name === audio.node.id.name,
    );
    if (instances.length === 1)
      add(
        ["SteamClient.System.Audio", "RegisterForDeviceAdded", "m_bAvailable"],
        [bind("audioStore", main, instances[0].node.id)],
      );
  });
  const fields = optional(["onChangeComplete", "notchCount", "valueSuffix", "explainerTitle"]);
  const namespace = (token) => {
    const matches = [];
    for (const [file, source] of client.chunks) {
      if (!source.includes(token)) continue;
      for (const statement of declarations(file).statements) {
        if (statement.type !== "ExpressionStatement" || !literal(statement, token)) continue;
        for (const call of walk(statement)) {
          if (
            call.type !== "CallExpression" ||
            call.callee.type !== "FunctionExpression" ||
            !literal(call.callee, token)
          )
            continue;
          const owner = call.arguments[0]?.left;
          if (owner?.type === "Identifier") matches.push({ file, call, owner });
        }
      }
    }
    return only(matches, `service namespace for ${token}`);
  };
  for (const [key, tokens] of [
    ["bluetoothService", ["BluetoothManager.GetState#1"]],
    ["screensaverService", ["Screensaver.GetActiveState#1", "Screensaver.ForceScreensaver#1"]],
    ["controllerService", ["SteamInputManager.GetControllerList#1", "GetControllerListHandler"]],
    ["storageService", ["StorageDeviceManager.IsServiceAvailable#1"]],
  ]) {
    section(key, () => {
      const service = namespace(tokens[0]);
      const own = bind(key, service.file, service.owner);
      add(tokens, [own]);
      if (key === "screensaverService") {
        add(["Screensaver.GetActiveState#1", "Screensaver.GetLocalScreensavers#1"], [own]);
      }
      if (key === "storageService") {
        const accessors = new Map();
        for (const member of walk(service.call)) {
          if (
            member.type === "MemberExpression" &&
            member.property?.name === "GetDefaultTransport" &&
            member.object?.type === "CallExpression" &&
            member.object.callee.type === "Identifier"
          ) {
            accessors.set(member.object.callee.name, member.object.callee);
          }
        }
        const provider = only([...accessors.values()], "Storage transport accessor");
        add(
          ["GetDefaultTransport", "m_transport"],
          [bind("storageTransport", service.file, provider)],
        );
        // The same accessor hands out the default message handler registry the screensaver activity
        // routes Screensaver notifications through.
        add(
          [
            "Multiple attempts to set a default WebUI message handler registry: overriding previous",
          ],
          [bind("messageRegistry", service.file, provider)],
        );
      }
    });
  }
  const commonTitle = "#QuickAccess_Tab_Perf_Common_Settings";
  section("quickAccessSection", () => {
    const common = required([commonTitle], main);
    const nativeSection = only(
      [...walk(common.node)].filter(
        (node) =>
          node.type === "CallExpression" &&
          node.arguments[0]?.type === "Identifier" &&
          literal(property(node.arguments[1], "title"), commonTitle),
      ),
      "Quick Access section",
    );
    const nativeRow = property(nativeSection.arguments[1], "children")?.elements?.[0];
    const nativeLocalize = property(nativeSection.arguments[1], "title");
    if (
      nativeRow?.type !== "CallExpression" ||
      nativeRow.arguments[0]?.type !== "Identifier" ||
      nativeLocalize?.type !== "CallExpression" ||
      nativeLocalize.callee.type !== "Identifier"
    ) {
      throw new Error("Native Quick Access panel structure changed.");
    }
    add(
      ["PanelSectionTitle", "PanelSectionRow", "spinner"],
      [
        bind("section", main, nativeSection.arguments[0]),
        bind("row", main, nativeRow.arguments[0]),
      ],
    );
    add(
      ["Attempting to localize token", "Unable to find localization token", "LocalizeString"],
      [bind("localize", main, nativeLocalize.callee)],
    );
  });
  section("performancePanel", () => {
    const perfTitle = "#QuickAccess_Tab_Perf_Title";
    const qamTabs = required([perfTitle, "panel:", "useMemo"], main);
    const perfTab = only(
      [...walk(qamTabs.node)].filter(
        (node) =>
          node.type === "ObjectExpression" && literal(property(node, "strTitle"), perfTitle),
      ),
      "Performance tab",
    );
    const perfPanel = property(perfTab, "panel")?.arguments?.[0];
    if (perfPanel?.type !== "Identifier")
      throw new Error("Steam Performance tab root was not identified.");
    add(
      [commonTitle, "#QuickAccess_Tab_Perf_BatteryTimeRemaining", ".ON_FRAME?"],
      [bind("performanceRoot", main, perfPanel)],
    );
  });
  section("performanceRows", () => {
    // Valve's own Performance-tab rows the host draws beside its own: the profile header, the per-game
    // toggle, the reset button, the refresh-rate slider and the overlay-level slider. The gate looks
    // them up under the tokens of the webpack module that held them and picks each by its label token,
    // so every bound row must carry its own label and no other's.
    const perfRowTokens = [
      "#QuickAccess_Tab_Perf_GameSpecificSettings`",
      "#QuickAccess_Tab_Perf_ToggleGameSettings`",
      "#QuickAccess_Tab_Perf_ResetToDefault`",
      "#QuickAccess_Tab_Perf_RefreshRate`",
      "#QuickAccess_Tab_Perf_Overlay_Level`",
    ];
    const perfRows = perfRowTokens.map((token) => {
      const rows = [];
      for (const entry of declarations(main).entries) {
        // SteamVR's headset refresh-rate row carries the same label; it writes SetHMDSettings.
        if (
          entry.node.type === "FunctionDeclaration" &&
          entry.source.includes(token) &&
          !entry.source.includes("SetHMDSettings")
        )
          rows.push(entry);
      }
      const row = only(rows, `Performance row ${token}`);
      const others = perfRowTokens.filter((other) => other !== token && row.source.includes(other));
      if (others.length)
        throw new Error(`Performance row ${token} also carries ${others.join(", ")}.`);
      return row;
    });
    add(
      ["#QuickAccess_Tab_Perf_EnableVRR", "#QuickAccess_Tab_Perf_LimitFrameRate"],
      perfRows.map((row, index) =>
        bind(
          ["profileHeader", "profileToggle", "reset", "refreshRate", "overlayLevel"][index],
          main,
          row.node.id,
        ),
      ),
    );
  });
  section("fields", () => {
    const fieldKeys = [
      bind("slider", fields.file, fields.node.id),
      fromDeclaration(
        "dropdown",
        ["contextMenuPositionOptions", "childrenContainerWidth", "menuLabel"],
        fields.file,
      ),
      fromDeclaration("toggle", ["OnToggleChange", "this.Toggle()"], fields.file),
    ];
    for (const [key, tokens, predicate] of [
      ["secondaryButton", ["DialogButton", "_DialogLayout", "Secondary"]],
      ["primaryButton", ["DialogButton", "_DialogLayout", "Primary"]],
      ["smallButton", ["DialogButton", "_DialogLayout", "Small"]],
      ["listBuilder", ["DialogListBuilderInput_List", "OnBackgroundClick"]],
      ["settingsSection", ["DialogSettingsSection"]],
      [
        "valueField",
        ["inlineWrap", "shift-children-below", "focusable"],
        (node) => node.params?.length === 1,
      ],
      ["textField", ["validateUrl", "validateEmail"]],
      ["dropdownControl", ["SetSelectedOption", "BuildMenu"]],
    ]) {
      const picked = optional(tokens, fields.file, predicate);
      if (picked) fieldKeys.push(bind(key, fields.file, picked.node.id));
    }
    add(["DialogSlider_Container", "DropDownField", "SliderField"], fieldKeys);
  });
  for (const [key, tokens, shape] of [
    ["modalRoot", ["Either closeModal or onCancel should be passed to GenericDialog. Classes: "]],
    ["modal", ["props.bDisableBackgroundDismiss"], (n) => n.type === "FunctionDeclaration"],
    [
      "checkbox",
      ["DialogCheckbox_Container"],
      (n) => n.type === "ClassDeclaration" || n.init?.type === "ClassExpression",
    ],
    ["routedPages", ["disableRouteReporting", "pages"], (n) => n.type === "FunctionDeclaration"],
  ]) {
    section(key, () => {
      const picked = optional(
        tokens,
        key === "routedPages" ? main : key === "checkbox" ? null : (fields?.file ?? null),
        shape,
      );
      if (picked)
        add(key === "checkbox" ? [tokens[0]] : key === "routedPages" ? [tokens[0]] : tokens, [
          bind(key, picked.file, picked.node.id),
        ]);
    });
  }
  for (const [key, fingerprint, selection = fingerprint, predicate] of [
    ["home", ["HomeTabsActive", "#Showcase_RecentGames"], ["HomeTabsActive"]],
    [
      "router",
      ["Settings.Root()", "TopLevelTransition"],
      ["Settings.Root()", "Oobe.Root()", "CreateAccount()"],
    ],
    [
      "routeSwitch",
      ["computedMatch", "TopLevelTransition"],
      ["computedMatch", "navKey:", "accessibility_reduce_motion"],
    ],
    [
      "tabs",
      [".TabRowTabs", "activeTab:"],
      ["activeTab", "cancelSkipTabHeader", "belowHeaderTabsContent", "onShowTab"],
    ],
    ["routes", ["GameAPIOSK:", "/gameapiosk"]],
    ["screensaverSection", ["#Settings_Customization_Screensaver", "ForceScreensaver"]],
    [
      "backstack",
      ["router-backstack"],
      ["router-backstack"],
      (node) => node.type === "FunctionDeclaration",
    ],
    [
      "settingsRoot",
      ["#Settings_Title", "SettingsModal", "SettingsTitleBar"],
      ["#Settings_Title", "show-icon"],
    ],
    [
      "settingsPages",
      [
        "#Settings_Page_Display",
        "#Settings_Page_Power",
        "#Settings_Page_Audio",
        "#Settings_Page_Controller",
      ],
    ],
    ["powerMenu", ["#Quit_Shutdown", "#SwitchToDesktop"]],
    [
      "focusable",
      ["focusableIfEmpty", "onActivate", '"Panel"'],
      ["flow-children", "onActivate", "focusClassName", "focusWithinClassName"],
    ],
    [
      "controllerFocusable",
      ['"flow-children"', "onActivate:", "focusClassName", "focusWithinClassName"],
    ],
    ["downloadEnum", ["k_EAppUpdateProgress_Preallocating=", "k_EAppUpdateProgress_Download="]],
    ["confirmModal", ["strMiddleButtonText", "bProgressDialog", "bAlertDialog"]],
  ]) {
    section(key, () => {
      const picked = optional(selection, null, predicate);
      if (picked) add(fingerprint, [bind(key, picked.file, picked.node.id)]);
    });
  }
  section("setSetting", () => {
    // Steam's client-setting writer (name, value): it serializes one setting and hands it to
    // SteamClient.Settings.SetSetting. The screensaver content reads it beside the settings store.
    const setSetting = optional(
      ["SteamClient.Settings.SetSetting", "serializeBinaryToWriter"],
      main,
      (node) => node.type === "FunctionDeclaration" && node.params.length === 2,
    );
    if (setSetting) {
      const settingsGroup = groups.find((group) => group.keys.includes("settingsStore"));
      settingsGroup?.keys.push(bind("setSetting", main, setSetting.node.id));
    }
  });
  section("collections", () => {
    // The collection store instance the library reads collections from, published on window. Its class
    // is not a usable binding: the library availability gate needs the constructed store.
    add(
      ["Computing localGamesCollection", "local-install"],
      [published("collections", "collectionStore")],
    );
  });
  section("protobufMessage", () => {
    // The protobuf message class whose static InitFromMsg decodes a dispatched notification's body. It
    // shares its declaration with the protobuf base class that serializes bodies.
    const protobufTokens = ["InitFromMsg(", "SetBodyJSON(", "SerializeBody("];
    const protobufMessages = [];
    for (const [file, source] of client.chunks) {
      if (!protobufTokens.every((token) => source.includes(token))) continue;
      protobufMessages.push(
        ...declarations(file).entries.filter(
          ({ node, source: body }) =>
            node.init?.type === "ClassExpression" &&
            ["static InitFromMsg(", "static InitFromObject(", "static InitFromPacket("].every(
              (token) => body.includes(token),
            ),
        ),
      );
    }
    if (protobufMessages.length === 1)
      add(protobufTokens, [
        bind("protobufMessage", protobufMessages[0].file, protobufMessages[0].node.id),
      ]);
  });
  section("useObserver", () => {
    // mobx-react-lite's useObserver(fn, name): the two-parameter function defaulting its name to
    // "observed". Its observer wrapper defaults the same name, so only the one that also builds the
    // reaction's store subscription is taken.
    const observerFile = [...client.chunks].find(([, source]) =>
      source.includes("mobx-react-lite requires React with Hooks support"),
    )?.[0];
    if (observerFile) {
      const hooks = declarations(observerFile).entries.filter(
        ({ node, source }) =>
          node.type === "FunctionDeclaration" &&
          node.params.length === 2 &&
          /[`"]observed[`"]/u.test(source) &&
          source.includes("onStoreChange"),
      );
      if (hooks.length === 1)
        add(
          ["mobx-react-lite requires React with Hooks support"],
          [bind("useObserver", observerFile, hooks[0].node.id)],
        );
    }
  });
  section("keyboardHook", () => {
    // Steam's virtual-keyboard input hook (ref, props): it attaches the keyboard to an input element
    // and hands the ref TakeFocusAndShowKeyboard.
    const keyboardHook = optional(
      ["BIsElementValidForInput", "TakeFocusAndShowKeyboard", "ShowVirtualKeyboard"],
      null,
      (node) => node.type === "FunctionDeclaration" && node.params.length === 2,
    );
    if (keyboardHook)
      add(
        ["TakeFocusAndShowKeyboard", "BIsElementValidForInput", "CreateVirtualKeyboardRef"],
        [bind("keyboardHook", keyboardHook.file, keyboardHook.node.id)],
      );
  });
  section("appFilters", () => {
    // The library's app filter class and its base, which both own the two evaluation methods.
    const appFilters = declarations(main).entries.filter(
      ({ node, source }) =>
        (node.type === "ClassDeclaration" || node.init?.type === "ClassExpression") &&
        source.includes("MatchesScoredImpl") &&
        source.includes("MatchesImpl"),
    );
    if (appFilters.length)
      add(
        ["MatchesScoredImpl", "MatchesImpl"],
        appFilters.map((filter, index) => bind(`appFilter${index}`, main, filter.node.id)),
      );
  });
  section("playAction", () => {
    // The play action's classes: the library availability gate finds a shortcut's play button by its
    // container and button classes and swaps Steam's green Play class for its disabled one. The build
    // passes the container and button as module constants and the two state classes inline: disabled
    // when the app has no action, green when the action is Play, Launch, Stream or Connect.
    const playAction = optional(
      ["GetTextForRemoteClientAction", "ShowStreamingMenu", "m_elActionButtonRef"],
      main,
    );
    if (playAction) {
      const classCalls = [...walk(playAction.node)].filter(
        (n) =>
          n.type === "CallExpression" &&
          property(n.arguments[1], "className")?.type === "CallExpression",
      );
      const containerCall = classCalls.find(
        (n) =>
          property(n.arguments[1], "children")?.type === "ArrayExpression" &&
          [...walk(property(n.arguments[1], "children"))].some(
            (c) => c.type === "MemberExpression" && c.property?.name === "m_elActionButtonRef",
          ),
      );
      const buttonCall = classCalls.find((n) => {
        const ref = property(n.arguments[1], "ref");
        return ref?.type === "MemberExpression" && ref.property?.name === "m_elActionButtonRef";
      });
      const containerArgs = property(containerCall?.arguments[1], "className")?.arguments ?? [];
      const buttonArgs = property(buttonCall?.arguments[1], "className")?.arguments ?? [];
      const constants = containerArgs.filter((a) => a.type === "Identifier");
      const conditional = (test) =>
        containerArgs.filter(
          (a) =>
            a.type === "LogicalExpression" &&
            a.operator === "&&" &&
            test(a.left) &&
            (a.right.type === "Literal" || a.right.type === "TemplateLiteral"),
        );
      const disabled = conditional(
        (left) => left.type === "UnaryExpression" && left.operator === "!",
      );
      // Green follows the flag computed from the Play/Launch/Stream/Connect comparison.
      const playFlags = new Set(
        [...walk(playAction.node)]
          .filter(
            (n) =>
              n.type === "VariableDeclarator" &&
              n.id.type === "Identifier" &&
              ["Play", "Launch", "Stream", "Connect"].every((word) => literal(n.init, word)),
          )
          .map((n) => n.id.name),
      );
      const green = conditional((left) => left.type === "Identifier" && playFlags.has(left.name));
      const button = buttonArgs.filter((a) => a.type === "Identifier");
      // The container's own className prop comes first and is a parameter, not a module constant.
      const container = constants.filter((a) =>
        declarations(main).entries.some((e) => e.node.id.name === a.name),
      );
      if (
        container.length === 1 &&
        button.length >= 1 &&
        disabled.length === 1 &&
        green.length === 1
      ) {
        const buttonConstant = button.find((a) =>
          declarations(main).entries.some((e) => e.node.id.name === a.name),
        );
        if (buttonConstant)
          add(
            ['PlayButtonContainer:"', 'ShutdownAppButton:"', 'ShowingStreaming:"'],
            [
              bind("PlayButtonContainer", main, container[0]),
              bind("PlayButton", main, buttonConstant),
              bind("Green", main, green[0].right),
              bind("Disabled", main, disabled[0].right),
            ],
          );
      }
    }
  });
  return { entry: client.urls.get(entry), chunks: [...chunks.values()], groups, missing };
}
