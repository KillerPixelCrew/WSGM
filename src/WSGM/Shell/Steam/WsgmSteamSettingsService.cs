using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SteamUiToolkit;
using WSGM.Core;
using WSGM.Plugin.Sdk;

namespace WSGM.Shell;

/// <summary>WSGM's own settings, reached from a WSGM row in Steam's main menu.</summary>
/// <remarks>
///     Borrows configuration and plugin callbacks shared with WSGM Settings. Changes use the config
///     store's atomic read-modify-write path; startup settings include boot.json in that transaction.
///     Steam Input reconciliation runs after persistence and is tracked for shutdown.
/// </remarks>
internal sealed class WsgmSteamSettingsService : ISteamNavigationPanelBackend
{
    /// <summary>The main menu row's id.</summary>
    internal const string MenuItemId = "wsgm.settings";

    /// <summary>
    ///     WSGM's mark for the main menu, drawn from <c>docs/branding/wsgm-icon-24.svg</c> in Steam's
    ///     menu convention: one solid shape in the row's colour, the device outline with its sticks and
    ///     the play mark.
    /// </summary>
    internal const string Glyph =
        "M1 6h22v12H1ZM3 8v8h18V8ZM5 11h2v2H5ZM17 11h2v2h-2ZM10 9.5v5l4.5-2.5Z";

    private const string PluginEnabledPrefix = "plugins.enabled:";
    private const string PluginSettingPrefix = "plugins.setting:";
    private const string StartModeKey = "startup.mode";
    private const string ShimStateKey = "steamInput.shim";
    private const string SteamGridDbKeyKey = "artwork.steamGridDbKey";
    private const string BuildNoticeKey = "steamClient.buildNotice";
    private const string AccentKey = "appearance.accent";

    /// <summary>The longest key Settings accepts, which this page accepts too.</summary>
    private const int MaximumKeyLength = 128;

    private static readonly SettingToggle[] Toggles =
    [
        new("cef.enabled", "Steam CEF integration",
            "Everything WSGM adds to Steam, including this page. Off leaves Steam's debug port closed.",
            WsgmSharedSettings.Get("Cef.Enabled"),
            new SteamSettingsConfirmation(false, "Turn off Steam integration?",
                "This page and every WSGM feature in Steam go away. Turn it back on from WSGM's overlay "
                + "or WSGM Settings.", "Turn off")),
        new("cef.libraryTabs", "Library & tabs", "Custom filter tabs, tab order, and hiding native Steam tabs.",
            WsgmSharedSettings.Get("Cef.LibraryTabs")),
        new("cef.cardManager", "SD-card library manager",
            "Per-card library tabs, the library badge on game tiles, and live library labels.",
            WsgmSharedSettings.Get("Cef.CardManager")),
        new("cef.sdFormat", "Format SD Card + add library",
            "Format a card as a Steam library and register it into the running Steam.",
            WsgmSharedSettings.Get("Cef.SdFormat")),
        new("steam.storageFormat", "Allow formatting from Steam's storage page",
            "Let Steam's own Format Drive dialog erase a card through WSGM's format flow.",
            WsgmSharedSettings.Get("SteamStorageFormatEnabled")),
        new("cef.connectedLibraryCarousel", "Connected-library Home carousel",
            "Home shows every game on the libraries attached right now, last played first.",
            WsgmSharedSettings.Get("Cef.ConnectedLibraryCarousel")),
        new("cef.carouselShowUninstalled", "Show uninstalled games in the carousel",
            "Also list owned games that are not installed, greyed, after the installed ones.",
            WsgmSharedSettings.Get("Cef.CarouselShowUninstalled")),
        new("cef.wifiIndicator", "Wi-Fi indicator", "Make the header's Wi-Fi icon reflect the real connection.",
            WsgmSharedSettings.Get("Cef.WifiIndicator")),
        // Off does not remove this page: WSGM's pages follow CEF itself, not native Quick Access.
        new("cef.nativeQuickAccess", "Native Quick Access bridge",
            "WSGM's controls in Steam's Quick Access menu. An incompatible Steam build stays untouched.",
            WsgmSharedSettings.Get("Cef.NativeQuickAccess"),
            new SteamSettingsConfirmation(false, "Turn off the Quick Access bridge?",
                "WSGM's controls in Quick Access go away until you turn this back on. This page stays.",
                "Turn off", false)),
        new("cef.downloadKeepAwake", "Keep awake during downloads",
            "Hold a wake lock while Steam downloads, so standby cannot interrupt them.",
            WsgmSharedSettings.Get("Cef.DownloadKeepAwake")),
        new("cef.downloadQueueSort", "Download queue sorting",
            "Add Name, Size and Type sort buttons to the download queue.",
            WsgmSharedSettings.Get("Cef.DownloadQueueSort")),
        new("startup.atSignIn", "Start WSGM at sign-in",
            "The WSGM service starts WSGM once Windows finishes signing you in. Takes effect at the next sign-in.",
            WsgmSharedSettings.Get("StartAtSignIn"), Boot: true),
        new("steamInput.lease", "Block Steam Input while WSGM's panels are open",
            "Keeps the controller usable in WSGM's panels by leasing it away from Steam Input.",
            WsgmSharedSettings.Get("SteamInputLeaseEnabled")),
        new("steamInput.management", "Steam Input management",
            "Puts a small WSGM file next to Steam so WSGM can take the controller for its own panels. "
            + "Off leaves Steam's folder alone.",
            WsgmSharedSettings.Get("SteamInputManagementEnabled"), SteamInput: true),
        new("artwork.screenscraper", "Search Screenscraper.fr",
            "A ROM database, so it answers for retro titles and rarely for PC ones.",
            WsgmSharedSettings.Get("Artwork.ScreenscraperEnabled")),
        new("general.checkForUpdates", "Check for updates",
            "Looks once a day. Nothing downloads until you choose Update in WSGM Settings.",
            WsgmSharedSettings.Get("CheckForUpdates")),
        new("general.muteScreenOff", "Mute screen-off downloads",
            "Silence download audio while the screen is off. A mute you set yourself is left alone.",
            WsgmSharedSettings.Get("MuteWhileDisplayOff")),
        new("general.sleepAgain", "Sleep again after an unexplained wake",
            "Puts the handheld back to sleep when it wakes with nobody using it.",
            WsgmSharedSettings.Get("ResuspendUnexplainedWakes")),
        new("device.integration", "Device Integration", "Off stops every hardware write. Other features keep working.",
            WsgmSharedSettings.Get("DeviceIntegration.Enabled")),
        new("device.controller", "Controller", "Take the built-in controller and present the target below.",
            WsgmSharedSettings.Get("DeviceIntegration.ControllerManagementEnabled")),
        new("device.autoTdp", "AutoTDP", "Offer automatic power limits in the Overlay and Quick Access.",
            WsgmSharedSettings.Get("DeviceIntegration.AutoTdpEnabled")),
        new("gestures.top", "Swipe from the top", "Opens quick access. Game Mode only.",
            WsgmSharedSettings.Get("Gestures.TopEdge")),
        new("gestures.bottom", "Swipe from the bottom", "Swipe up from the bottom to open the taskbar. Game Mode only.",
            WsgmSharedSettings.Get("Gestures.BottomEdgeTaskbar")),
        new("gestures.left", "Swipe from the left", "Opens Steam's menu, also over a running game.",
            WsgmSharedSettings.Get("Gestures.LeftEdgeSteamMenu")),
        new("gestures.right", "Swipe from the right", "Opens Steam's Quick Access Menu, also over a running game.",
            WsgmSharedSettings.Get("Gestures.RightEdgeSteamQuickAccess")),
        new("performance.rtss", "RTSS controls", "What the frame limit rows in the Overlay and Quick Access offer.",
            WsgmSharedSettings.Get("Performance.Enabled")),
        new("startup.bootSplash", "Boot splash",
            "Hides startup app windows until Big Picture is on screen. Its look is in WSGM Settings.",
            WsgmSharedSettings.Get("BootSplashEnabled")),
        new("diagnostics.autoTdpTrace", "AutoTDP trace", "A CSV of every AutoTDP decision, saved beside the log.",
            WsgmSharedSettings.Get("AutoTdpTraceEnabled"))
    ];

    private static readonly SettingNumber[] Numbers =
    [
        new("quickAccess.blur", "Background blur", "0 leaves the game behind the sheet sharp.",
            WsgmSharedSettings.Get("OverlayBlurRadius"), 0, 60, 1, " px"),
        new("startup.firstDelay", "Before the first app", "Gives Windows time to settle after sign-in.",
            WsgmSharedSettings.Get("StartupDelayMs"), 0, 30000, 250, " ms"),
        new("startup.betweenDelay", "Between apps", "Wait after each app before the next one starts.",
            WsgmSharedSettings.Get("StaggerDelayMs"), 0, 30000, 250, " ms")
    ];

    private static readonly SettingChoice[] ChoiceRows =
    [
        new("device.target", "Controller target", "How games and Steam see the controller.",
            WsgmSharedSettings.Get("Profiles.Global.ControllerTarget"), typeof(ManagedControllerTarget),
            nameof(ManagedControllerTarget.SteamDeckComposite),
            [
                new SteamSettingsChoice(nameof(ManagedControllerTarget.SteamDeckComposite), "Steam Deck Composite"),
                new SteamSettingsChoice(nameof(ManagedControllerTarget.Xbox360), "Xbox 360"),
                new SteamSettingsChoice(nameof(ManagedControllerTarget.DualShock4), "DualShock 4"),
                new SteamSettingsChoice(nameof(ManagedControllerTarget.DualSense), "DualSense"),
                new SteamSettingsChoice(nameof(ManagedControllerTarget.DualSenseEdge), "DualSense Edge")
            ]),
        new("device.glyphs", "Button glyphs", "Labels Steam shows for the physical buttons.",
            WsgmSharedSettings.Get("DeviceIntegration.GlyphSelection"), typeof(DeviceGlyphSelection),
            nameof(DeviceGlyphSelection.Automatic),
            [
                new SteamSettingsChoice(nameof(DeviceGlyphSelection.Automatic), "Automatic exact profile"),
                new SteamSettingsChoice(nameof(DeviceGlyphSelection.NativeSteam), "Steam native"),
                new SteamSettingsChoice(nameof(DeviceGlyphSelection.ManualReviewedProfile), "Reviewed profile")
            ]),
        new("quickAccess.browserMemory", "Browser memory",
            "Unload frees memory and opens a fresh page next time. Site sign-in stays saved.",
            WsgmSharedSettings.Get("Browser.MemoryBehavior"), typeof(BrowserMemoryBehavior),
            nameof(BrowserMemoryBehavior.UnloadWhenClosed),
            [
                new SteamSettingsChoice(nameof(BrowserMemoryBehavior.UnloadWhenClosed), "Unload when closed"),
                new SteamSettingsChoice(nameof(BrowserMemoryBehavior.KeepAlive), "Keep alive")
            ])
    ];

    private readonly Action<AppConfig> _applySteamInput;

    private readonly SteamClientBuildNotice? _buildNotice;
    private readonly Func<Action<AppConfig>, bool, AppConfig> _commit;
    private readonly Func<AppConfig> _config;

    private readonly Func<string, string, JsonElement, long, CancellationToken, Task<SteamUiCommandResult>>?
        _configurePlugin;

    private readonly Func<IReadOnlyList<BuiltinGpuDriver>> _detectedGraphics;

    private readonly Lock _gate = new();
    private readonly Func<IReadOnlyList<InstalledCommonPlugin>> _installedPlugins;
    private readonly Func<IReadOnlyList<CommonPluginSettingsView>> _pluginSettings;
    private readonly Func<string> _shimStatus;

    // One shim apply at a time, and always of the latest save: two quick toggles would otherwise run
    // in either order and could leave the shim matching the older one.
    private readonly SemaphoreSlim _steamInputGate = new(1, 1);
    private AppConfig? _pendingSteamInput;
    private long _revision = 1;

    // The last Steam Input apply started. Each run takes the newest pending save, so this one ends
    // after every earlier one. Guarded by _gate.
    private Task _steamInputApply = Task.CompletedTask;
    private AppConfig? _written;

    /// <summary>Creates the page's backend.</summary>
    /// <param name="config">The configuration the session is running on.</param>
    /// <param name="commit">
    ///     Applies one change through the config store and answers what was persisted; the flag asks
    ///     for boot.json to be rewritten in the same transaction.
    /// </param>
    /// <param name="applySteamInput">Reconciles the Steam Input shim with a saved configuration.</param>
    /// <param name="shimStatus">The shim's last known state, described for the page.</param>
    /// <param name="installedPlugins">The installed common plugin packages.</param>
    /// <param name="pluginSettings">Every running plugin's declared settings.</param>
    /// <param name="configurePlugin">Changes one running plugin's setting, or null without plugins.</param>
    /// <param name="detectedGraphics">Reads the matching built-in graphics drivers.</param>
    /// <param name="buildNotice">The unchecked Steam client build notice, shown above the integration rows.</param>
    internal WsgmSteamSettingsService(
        Func<AppConfig> config,
        Func<Action<AppConfig>, bool, AppConfig> commit,
        Action<AppConfig> applySteamInput,
        Func<string> shimStatus,
        Func<IReadOnlyList<InstalledCommonPlugin>>? installedPlugins = null,
        Func<IReadOnlyList<CommonPluginSettingsView>>? pluginSettings = null,
        Func<string, string, JsonElement, long, CancellationToken, Task<SteamUiCommandResult>>? configurePlugin =
            null,
        Func<IReadOnlyList<BuiltinGpuDriver>>? detectedGraphics = null,
        SteamClientBuildNotice? buildNotice = null)
    {
        _config = config;
        _commit = commit;
        _applySteamInput = applySteamInput;
        _shimStatus = shimStatus;
        _installedPlugins = installedPlugins ?? (() => []);
        _pluginSettings = pluginSettings ?? (() => []);
        _configurePlugin = configurePlugin;
        _detectedGraphics = detectedGraphics ?? BuiltinGpuDrivers.Detect;
        _buildNotice = buildNotice;
        if (buildNotice is not null)
        {
            buildNotice.Changed += ConfigurationChanged;
        }
    }

    /// <summary>Completes when every Steam Input apply this page started has finished.</summary>
    /// <remarks>The session joins it at shutdown, so a shim change never outlives WSGM.</remarks>
    internal Task SteamInputApplyCompletion
    {
        get
        {
            lock (_gate)
            {
                return _steamInputApply;
            }
        }
    }

    /// <inheritdoc />
    /// <remarks>
    ///     WSGM's menu row carries a route, so Valve's own entry navigates and this is never asked. An
    ///     activation that does arrive names nothing this answers.
    /// </remarks>
    public Task<SteamUiCommandResult> ActivateAsync(string id, CancellationToken cancellationToken)
    {
        return Task.FromResult(new SteamUiCommandResult(false, "This menu entry opens its page directly."));
    }

    /// <summary>Changes one setting.</summary>
    /// <param name="key">The row's key, as published.</param>
    /// <param name="value">The new value, in the row's own shape.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <returns>Whether it was saved, and why not when it was not.</returns>
    public Task<SteamUiCommandResult> SetAsync(string key, JsonElement value, CancellationToken cancellationToken)
    {
        if (Toggles.FirstOrDefault(toggle => toggle.Key == key) is { } found)
        {
            return value.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? CommitAsync(config => found.Write(config, value.GetBoolean()), found.Boot, found.SteamInput,
                    cancellationToken)
                : Invalid();
        }

        if (Numbers.FirstOrDefault(number => number.Key == key) is { } range)
        {
            return value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)
                                                           && number >= range.Minimum && number <= range.Maximum
                ? CommitAsync(config => range.Field.Write(config,
                        range.Field.Read(config) is double ? number : (object)(int)Math.Round(number)), false, false,
                    cancellationToken)
                : Invalid();
        }

        if (ChoiceRows.FirstOrDefault(choice => choice.Key == key) is { } chosen)
        {
            return value.ValueKind == JsonValueKind.String
                   && chosen.Choices.Any(choice => choice.Value == value.GetString())
                   && Enum.TryParse(chosen.EnumType, value.GetString(), false, out var parsed)
                ? CommitAsync(config => chosen.Field.Write(config, parsed), false, false, cancellationToken)
                : Invalid();
        }

        if (key == AccentKey)
        {
            return value.ValueKind == JsonValueKind.String && IsHexColor(value.GetString())
                ? CommitAsync(config => WsgmSharedSettings.Get("AccentColor").Write(config, value.GetString()!),
                    false, false, cancellationToken)
                : Invalid();
        }

        if (key == BuildNoticeKey)
        {
            // The notice's one action: dismiss it for this build. A notice already dismissed elsewhere
            // answers the same, since the row is gone either way.
            if (value.ValueKind != JsonValueKind.True)
            {
                return Invalid();
            }

            _buildNotice?.Dismiss();
            return Task.FromResult(SteamUiCommandResult.Applied);
        }

        if (key == SteamGridDbKeyKey)
        {
            // Empty clears the key; the field is a password box, so only a typed value arrives.
            if (value.ValueKind != JsonValueKind.String
                || value.GetString()!.Trim() is not { Length: <= MaximumKeyLength } apiKey)
            {
                return Invalid();
            }

            return CommitAsync(config => WsgmSharedSettings.Get("Artwork.SteamGridDbApiKey").Write(config, apiKey),
                false, false, cancellationToken);
        }

        if (key == StartModeKey)
        {
            return value.ValueKind == JsonValueKind.String
                   && Enum.TryParse<SessionStartMode>(value.GetString(), false, out var mode)
                   && Enum.IsDefined(mode)
                ? CommitAsync(config => WsgmSharedSettings.Get("StartMode").Write(config, mode), true, false,
                    cancellationToken)
                : Invalid();
        }

        if (key.StartsWith(PluginEnabledPrefix, StringComparison.Ordinal))
        {
            return SetPluginEnabledAsync(key[PluginEnabledPrefix.Length..], value, cancellationToken);
        }

        if (key.StartsWith(PluginSettingPrefix, StringComparison.Ordinal))
        {
            return SetPluginSettingAsync(key[PluginSettingPrefix.Length..], value, cancellationToken);
        }

        return Task.FromResult(new SteamUiCommandResult(false, "This setting is no longer available."));
    }

    /// <summary>Raised when what the page shows may have changed.</summary>
    internal event Action? Changed;

    /// <summary>The main menu's WSGM row, immediately before the final Power entry.</summary>
    /// <param name="pageReady">Whether this page can be drawn; without it there is no WSGM row.</param>
    /// <returns>The navigation panel's state.</returns>
    internal static SteamNavigationPanelState ReadMenu(bool pageReady)
    {
        List<SteamNavigationItem> items = [];
        if (pageReady)
        {
            items.Add(new SteamNavigationItem(
                MenuItemId, "WSGM", Before: "power", Route: SteamWsgmSettingsSurface.Route, Glyph: Glyph));
        }

        return new SteamNavigationPanelState(items, []);
    }

    /// <summary>Tells the page the configuration or the plugins changed outside it.</summary>
    /// <remarks>
    ///     Called on the shell's config reload, which is also how this page's own writes come back:
    ///     from then on the reloaded configuration is the authority again.
    /// </remarks>
    internal void ConfigurationChanged()
    {
        lock (_gate)
        {
            _written = null;
            // A package change is not a config change, but it comes with one: the device cycle that
            // follows it rewrites the cached declaration. Read the slot again then.
            _revision++;
        }

        Changed?.Invoke();
    }

    /// <summary>The page as it should be drawn now.</summary>
    /// <returns>The page model.</returns>
    internal WsgmSteamSettingsState ReadState()
    {
        AppConfig config;
        long revision;
        lock (_gate)
        {
            // What this page just wrote, until the shell's reload catches up with it: without this the
            // row would show the old value for the half second the file watcher debounces.
            config = _written ?? _config();
            revision = _revision;
        }

        // The same sections as WSGM Settings, in the same order. A row here applies when it changes; an editor
        // that needs the desktop window (startup apps, display layouts, the splash, the widget table) says so.
        return new WsgmSteamSettingsState(
        [
            new SteamSettingsPage("general", "General",
            [
                new SteamSettingsSection("Start",
                [
                    Row("startup.atSignIn", config),
                    new SteamSettingsRow(StartModeKey, SteamSettingsRowKind.Choice, "Start in",
                        "Game mode switches to Big Picture. Desktop mode keeps Windows Explorer and waits in "
                        + "the notification area. Takes effect at the next start.",
                        Text: ((SessionStartMode)WsgmSharedSettings.Get("StartMode").Read(config)).ToString(),
                        Choices:
                        [
                            new SteamSettingsChoice(nameof(SessionStartMode.Game), "Game mode"),
                            new SteamSettingsChoice(nameof(SessionStartMode.Desktop), "Desktop mode")
                        ])
                ]),
                new SteamSettingsSection("Updates", [Row("general.checkForUpdates", config)]),
                new SteamSettingsSection("Power", [Row("general.muteScreenOff", config), Row("general.sleepAgain", config)])
            ], PageGlyphs.General),
            new SteamSettingsPage("steam", "Steam",
            [
                .. BuildNoticeSection(),
                new SteamSettingsSection(null, [Row("cef.enabled", config)]),
                new SteamSettingsSection("Library",
                [
                    Row("cef.libraryTabs", config), Row("cef.cardManager", config), Row("cef.sdFormat", config),
                    Row("steam.storageFormat", config), Row("cef.connectedLibraryCarousel", config),
                    Row("cef.carouselShowUninstalled", config)
                ]),
                new SteamSettingsSection("Client",
                [
                    Row("cef.wifiIndicator", config), Row("cef.nativeQuickAccess", config),
                    Row("cef.downloadKeepAwake", config), Row("cef.downloadQueueSort", config)
                ]),
                new SteamSettingsSection("Steam Input",
                [
                    Row("steamInput.management", config),
                    new SteamSettingsRow(ShimStateKey, SteamSettingsRowKind.Note, "Status", Text: _shimStatus())
                ])
            ], PageGlyphs.Integration),
            // Steam › Artwork in Settings. It has its own entry here because the Game Library's Fix match and
            // the artwork page link straight to it (/wsgm/settings/artwork) when SteamGridDB has no key, and
            // the renderer cannot land on a section inside a page.
            new SteamSettingsPage("artwork", "Artwork",
            [
                new SteamSettingsSection(null,
                [
                    new SteamSettingsRow(SteamGridDbKeyKey, SteamSettingsRowKind.Secret, "SteamGridDB key",
                        $"Your own free key from {SteamGridDbProvider.KeyPageUrl}. Without one SteamGridDB is "
                        + "not searched.",
                        Text: config.Artwork.SteamGridDbApiKey.Trim().Length > 0 ? "Set" : "Not set",
                        MaximumLength: MaximumKeyLength),
                    Row("artwork.screenscraper", config)
                ])
            ], PageGlyphs.Artwork),
            new SteamSettingsPage("device", "Device",
            [
                new SteamSettingsSection("What WSGM manages",
                    [Row("device.integration", config), Row("device.controller", config), Row("device.autoTdp", config)]),
                new SteamSettingsSection("Controller", [Choice("device.target", config), Choice("device.glyphs", config)]),
                new SteamSettingsSection("Profiles",
                [
                    Note("device.profilesNote", "Fan curves and colours",
                        "Created and edited in the desktop Settings window under Device. Pick the active one in Quick Access.")
                ])
            ], PageGlyphs.Device),
            new SteamSettingsPage("quick-access", "Quick access",
            [
                new SteamSettingsSection("Sheet",
                [
                    Number("quickAccess.blur", config), Row("steamInput.lease", config),
                    Choice("quickAccess.browserMemory", config)
                ]),
                new SteamSettingsSection("Open with",
                [
                    Note("quickAccess.shortcutsNote", "Keyboard and controller shortcuts",
                        "Recorded in WSGM Settings under Quick access, where the keys can be pressed.")
                ]),
                new SteamSettingsSection("Edge swipes",
                [
                    Row("gestures.top", config), Row("gestures.bottom", config), Row("gestures.left", config),
                    Row("gestures.right", config)
                ])
            ], PageGlyphs.QuickAccess),
            new SteamSettingsPage("performance", "Performance",
            [
                new SteamSettingsSection("Frame limit", [Row("performance.rtss", config)]),
                new SteamSettingsSection("Performance overlay widgets",
                [
                    Note("performance.widgetsNote", "Widget order and detail",
                        "Arranged in WSGM Settings under Performance.")
                ]),
                BuiltinGraphicsSection(config)
            ], PageGlyphs.Performance),
            new SteamSettingsPage("display", "Display",
            [
                new SteamSettingsSection(null,
                [
                    Note("display.layoutsNote", "Display layouts",
                        "How your screens are set up in Game Mode and on the desktop is arranged in WSGM Settings "
                        + "under Display. Custom resolutions are on the Display page of Steam's settings.")
                ])
            ], PageGlyphs.Display),
            new SteamSettingsPage("startup", "Startup",
            [
                new SteamSettingsSection("Startup apps",
                [
                    Note("startup.appsNote", StartupAppsSummary(config),
                        "Added, edited and ordered in WSGM Settings under Startup.")
                ]),
                new SteamSettingsSection("Timing",
                    [Number("startup.firstDelay", config), Number("startup.betweenDelay", config)]),
                new SteamSettingsSection("Boot splash", [Row("startup.bootSplash", config)])
            ], PageGlyphs.Startup),
            new SteamSettingsPage("appearance", "Appearance",
            [
                new SteamSettingsSection("Accent",
                [
                    new SteamSettingsRow(AccentKey, SteamSettingsRowKind.Color, "Accent colour",
                        "The colour WSGM uses for focus and selection.", Text: config.AccentColor, ColorAlpha: false)
                ]),
                new SteamSettingsSection("Splash",
                [
                    Note("appearance.splashNote", "Splash", "Designed and previewed in WSGM Settings under Appearance.")
                ])
            ], PageGlyphs.Appearance),
            new SteamSettingsPage("plugins", "Plugins", PluginSections(config), PageGlyphs.Plugins),
            new SteamSettingsPage("diagnostics", "Diagnostics",
            [
                new SteamSettingsSection("Log",
                [
                    Row("diagnostics.autoTdpTrace", config),
                    Note("diagnostics.logNote", "wsgm.log",
                        "Upload it, or turn on verbose logging, in WSGM Settings under Diagnostics.")
                ])
            ], PageGlyphs.Diagnostics),
            new SteamSettingsPage("about", "About",
            [
                new SteamSettingsSection(null,
                [
                    Note("about.version", "WSGM " + Credits.VersionText, Credits.Copyright + " · " + Credits.License),
                    Note("about.project", "Source and problems", Credits.ProjectUrl),
                    Note("about.thanks", "Thanks",
                        string.Join(" · ", Credits.People.Select(static person => person.Name)))
                ])
            ], PageGlyphs.About)
        ], revision);
    }

    /// <summary>The unchecked Steam client build notice, first on the page while it stands.</summary>
    private IEnumerable<SteamSettingsSection> BuildNoticeSection()
    {
        if (_buildNotice?.Text is not { } text)
        {
            yield break;
        }

        yield return new SteamSettingsSection("Steam update",
        [
            new SteamSettingsRow(BuildNoticeKey, SteamSettingsRowKind.Action, "Steam build not checked yet", text,
                ButtonLabel: "Dismiss")
        ]);
    }

    private static SteamSettingsRow Number(string key, AppConfig config)
    {
        var range = Numbers.First(candidate => candidate.Key == key);
        return new SteamSettingsRow(key, SteamSettingsRowKind.Range, range.Label, range.Description,
            Number: Convert.ToDouble(range.Field.Read(config), CultureInfo.InvariantCulture), Minimum: range.Minimum, Maximum: range.Maximum, Step: range.Step,
            Suffix: range.Suffix);
    }

    private static SteamSettingsRow Choice(string key, AppConfig config)
    {
        var choice = ChoiceRows.First(candidate => candidate.Key == key);
        return new SteamSettingsRow(key, SteamSettingsRowKind.Choice, choice.Label, choice.Description,
            Text: choice.Field.Read(config)?.ToString() ?? choice.Default, Choices: choice.Choices);
    }

    private static SteamSettingsRow Note(string key, string label, string text)
    {
        return new SteamSettingsRow(key, SteamSettingsRowKind.Note, label, Text: text);
    }

    private static string StartupAppsSummary(AppConfig config)
    {
        var apps = config.StartupApps.Count(static app => app.Enabled && !string.IsNullOrWhiteSpace(app.Path));
        return apps switch
        {
            0 => "No startup apps",
            1 => "1 startup app",
            _ => $"{apps} startup apps"
        };
    }

    private static bool IsHexColor(string? value)
    {
        return value is { Length: 7 } && value[0] == '#'
                                      && value.AsSpan(1).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0;
    }

    private static SteamSettingsRow Row(string key, AppConfig config)
    {
        var toggle = Toggles.First(candidate => candidate.Key == key);
        return new SteamSettingsRow(key, SteamSettingsRowKind.Boolean, toggle.Label, toggle.Description,
            toggle.Read(config), Confirm: toggle.Confirm);
    }

    private SteamSettingsSection BuiltinGraphicsSection(AppConfig config)
    {
        var drivers = _detectedGraphics();
        return new SteamSettingsSection("Built-in graphics drivers",
        [
            .. drivers.Select(driver => new SteamSettingsRow(
                PluginEnabledPrefix + driver.Id + "/" + CommonPluginEnablement.DefaultInstanceId,
                SteamSettingsRowKind.Boolean,
                driver.Name,
                "Let WSGM manage graphics settings for matching adapters. Changes apply without restarting WSGM.",
                BuiltinGpuDrivers.Enabled(config, driver.Vendor)))
        ]);
    }

    private IReadOnlyList<SteamSettingsSection> PluginSections(AppConfig config)
    {
        List<SteamSettingsSection> sections = [];
        var running = _pluginSettings();
        var instances = PluginInstances(config).ToArray();
        foreach (var (pluginId, instanceId, name, enabled) in instances)
        {
            List<SteamSettingsRow> rows =
            [
                new(PluginEnabledPrefix + pluginId + "/" + instanceId, SteamSettingsRowKind.Boolean, "Enabled",
                    "Whether WSGM runs this plugin.", enabled)
            ];
            if (running.FirstOrDefault(view => view.Identity.PluginId == pluginId
                                               && view.Identity.InstanceId == instanceId) is { } view)
            {
                rows.AddRange(view.Settings.Select(setting => ProjectPluginSetting(view.Id, setting)));
            }

            // Named by instance as well when one package has several, since they share a display name
            // and each switch and setting belongs to one of them.
            var title = instances.Count(other => other.PluginId == pluginId) > 1 || instanceId != "default"
                ? $"{name} ({instanceId})"
                : name;
            sections.Add(new SteamSettingsSection(title, rows));
        }

        if (sections.Count == 0)
        {
            sections.Add(new SteamSettingsSection(null,
            [
                new SteamSettingsRow("plugins.none", SteamSettingsRowKind.Note, "No plugins",
                    Text: "No plugin that declares settings is installed.")
            ]));
        }

        return sections;
    }

    /// <summary>The installed plugins' instances, as WSGM Settings lists them.</summary>
    private IEnumerable<(string PluginId, string InstanceId, string Name, bool Enabled)> PluginInstances(
        AppConfig config)
    {
        foreach (var package in _installedPlugins())
        {
            if (BuiltinGpuDrivers.Contains(package.PluginId))
            {
                continue;
            }

            var configured = config.PluginInstances.Where(entry => entry.PluginId == package.PluginId).ToArray();
            if (configured.Length == 0)
            {
                yield return (package.PluginId, CommonPluginEnablement.DefaultInstanceId, package.Name,
                    package.EnabledByDefault);
                continue;
            }

            foreach (var instance in configured)
            {
                yield return (instance.PluginId, instance.InstanceId, package.Name, instance.Enabled);
            }
        }
    }

    private static SteamSettingsRow ProjectPluginSetting(string ownerId, CommonPluginSettingValue entry)
    {
        var (setting, value) = (entry.Setting, entry.Value);
        var key = PluginSettingPrefix + ownerId + "/" + setting.Key;
        return setting.Kind switch
        {
            PluginSettingKind.Boolean => new SteamSettingsRow(key, SteamSettingsRowKind.Boolean, setting.Label,
                Checked: value.Boolean ?? false),
            // Text, bounds or not: the contract allows any finite number, and a slider only reaches
            // the values its step lands on. The bounds are said, and the plugin checks them.
            PluginSettingKind.Number => new SteamSettingsRow(key, SteamSettingsRowKind.Text, setting.Label,
                setting is { Minimum: { } minimum, Maximum: { } maximum }
                    ? string.Create(CultureInfo.InvariantCulture, $"From {minimum} to {maximum}.")
                    : null,
                Text: value.Number?.ToString(CultureInfo.InvariantCulture) ?? string.Empty),
            PluginSettingKind.Secret => new SteamSettingsRow(key, SteamSettingsRowKind.Secret, setting.Label,
                Text: value.Text is { Length: > 0 } ? "Set" : "Not set"),
            PluginSettingKind.OrderedChoices => new SteamSettingsRow(key, SteamSettingsRowKind.Order, setting.Label,
                Order: SplitOrder(value.Text),
                Choices: [.. (setting.Choices ?? []).Select(choice => new SteamSettingsChoice(choice, choice))]),
            _ when setting.Choices is { Count: > 0 } choices => new SteamSettingsRow(key, SteamSettingsRowKind.Choice,
                setting.Label, Text: value.Text ?? string.Empty,
                Choices: [.. choices.Select(choice => new SteamSettingsChoice(choice, choice))]),
            _ => new SteamSettingsRow(key, SteamSettingsRowKind.Text, setting.Label, Text: value.Text ?? string.Empty)
        };
    }

    private static IReadOnlyList<string> SplitOrder(string? text)
    {
        return
        [
            .. (text ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        ];
    }

    private Task<SteamUiCommandResult> SetPluginEnabledAsync(
        string identity, JsonElement value, CancellationToken cancellationToken)
    {
        var separator = identity.IndexOf('/', StringComparison.Ordinal);
        if (separator <= 0 || value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            return Invalid();
        }

        var (pluginId, instanceId) = (identity[..separator], identity[(separator + 1)..]);
        // Reconcile refuses the whole instance list over one malformed identity, so one stored here
        // would stop every plugin from starting until the file was fixed by hand.
        if (!PluginConfigurationRules.ValidKey(pluginId) || !PluginConfigurationRules.ValidKey(instanceId))
        {
            return Invalid();
        }

        if (!BuiltinGpuDrivers.Contains(pluginId)
            && _installedPlugins().All(package => package.PluginId != pluginId))
        {
            return Task.FromResult(new SteamUiCommandResult(false, "This plugin is no longer installed."));
        }

        var enabled = value.GetBoolean();
        if (BuiltinGpuDrivers.Contains(pluginId))
        {
            if (instanceId != CommonPluginEnablement.DefaultInstanceId)
            {
                return Invalid();
            }

            return CommitAsync(config => BuiltinGpuDrivers.SetEnabled(config, pluginId, enabled), false, false,
                cancellationToken);
        }

        return CommitAsync(config =>
        {
            var instance = config.PluginInstances.FirstOrDefault(entry =>
                entry.PluginId == pluginId && entry.InstanceId == instanceId);
            if (instance is null)
            {
                instance = new CommonPluginInstanceConfig { PluginId = pluginId, InstanceId = instanceId };
                config.PluginInstances.Add(instance);
            }

            instance.Enabled = enabled;
        }, false, false, cancellationToken);
    }

    private async Task<SteamUiCommandResult> SetPluginSettingAsync(
        string address, JsonElement value, CancellationToken cancellationToken)
    {
        var separator = address.IndexOf('/', StringComparison.Ordinal);
        if (separator <= 0 || _configurePlugin is null)
        {
            return new SteamUiCommandResult(false, "The plugin setting is no longer available.");
        }

        var (ownerId, settingKey) = (address[..separator], address[(separator + 1)..]);
        if (_pluginSettings().FirstOrDefault(view => view.Id == ownerId) is not { } view
            || view.Settings.FirstOrDefault(entry => entry.Setting.Key == settingKey) is not { } entry)
        {
            return new SteamUiCommandResult(false, "The plugin setting is no longer available.");
        }

        if (!TryPluginValue(entry.Setting, value, out var converted))
        {
            return new SteamUiCommandResult(false, "The plugin setting value is invalid.");
        }

        // The Quick Access tab's own path, against the revision in force now: the user is changing
        // what they can see, and the plugin answers whether it took it.
        var result = await _configurePlugin(ownerId, settingKey, converted, view.Revision, cancellationToken)
            .ConfigureAwait(false);
        Refresh();
        return result;
    }

    /// <summary>Puts the renderer's value into the shape the plugin setting path reads.</summary>
    /// <remarks>
    ///     An order arrives as a list and is stored comma-joined, as the Quick Access tab sends it; a
    ///     number without bounds arrives as text from a text field.
    /// </remarks>
    private static bool TryPluginValue(PluginSetting setting, JsonElement value, out JsonElement converted)
    {
        converted = default;
        switch (setting.Kind)
        {
            case PluginSettingKind.OrderedChoices when value.ValueKind == JsonValueKind.Array:
                if (value.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String))
                {
                    return false;
                }

                converted = JsonSerializer.SerializeToElement(
                    string.Join(",", value.EnumerateArray().Select(item => item.GetString())),
                    WsgmSteamSettingsJsonContext.Default.String);
                return true;
            case PluginSettingKind.Number when value.ValueKind == JsonValueKind.String:
                if (!double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture,
                        out var number) || !double.IsFinite(number))
                {
                    return false;
                }

                converted = JsonSerializer.SerializeToElement(number, WsgmSteamSettingsJsonContext.Default.Double);
                return true;
            default:
                converted = value.Clone();
                return true;
        }
    }

    /// <summary>Writes one change, then reports it to the page before the shell's reload does.</summary>
    private async Task<SteamUiCommandResult> CommitAsync(
        Action<AppConfig> change, bool boot, bool steamInput, CancellationToken cancellationToken)
    {
        AppConfig persisted;
        try
        {
            // Off the bridge's thread: the store takes a named lock and writes the file.
            persisted = await Task.Run(() => _commit(change, boot), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            Log.Warn($"WSGM settings in Steam: the change was not saved: {ex.Message}");
            return new SteamUiCommandResult(false, "The setting could not be saved.");
        }

        lock (_gate)
        {
            _written = persisted;
            _revision++;
        }

        Changed?.Invoke();
        if (steamInput)
        {
            // After the save and outside the state, like WSGM Settings: it may ask for elevation.
            lock (_gate)
            {
                _pendingSteamInput = persisted;
                _steamInputApply = Task.Run(ApplyLatestSteamInputAsync, CancellationToken.None);
            }
        }

        return SteamUiCommandResult.Applied;
    }

    /// <summary>Applies the latest saved Steam Input setting, if no earlier run already has.</summary>
    /// <remarks>
    ///     Every save queues one of these, and each takes whatever is pending when it gets the gate, so
    ///     the last one to run applies the last save and the others find nothing left to do.
    /// </remarks>
    private async Task ApplyLatestSteamInputAsync()
    {
        await _steamInputGate.WaitAsync().ConfigureAwait(false);
        try
        {
            AppConfig? latest;
            lock (_gate)
            {
                latest = _pendingSteamInput;
                _pendingSteamInput = null;
            }

            if (latest is null)
            {
                return;
            }

            try
            {
                _applySteamInput(latest);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Log.Warn($"WSGM settings in Steam: Steam Input management was not applied: {ex.Message}");
            }
        }
        finally
        {
            _steamInputGate.Release();
        }

        Refresh();
    }

    /// <summary>Tells the page something it shows changed without the configuration changing.</summary>
    /// <remarks>A plugin starting, stopping or taking a setting is one.</remarks>
    internal void Refresh()
    {
        lock (_gate)
        {
            _revision++;
        }

        Changed?.Invoke();
    }

    private static Task<SteamUiCommandResult> Invalid()
    {
        return Task.FromResult(new SteamUiCommandResult(false, "The setting value is invalid."));
    }

    /// <summary>One whole-number WSGM setting the page shows as a slider.</summary>
    private sealed record SettingNumber(
        string Key,
        string Label,
        string Description,
        WsgmSharedSetting Field,
        double Minimum,
        double Maximum,
        double Step,
        string Suffix);

    /// <summary>One WSGM setting the page offers as a list of named choices.</summary>
    private sealed record SettingChoice(
        string Key,
        string Label,
        string Description,
        WsgmSharedSetting Field,
        Type EnumType,
        string Default,
        IReadOnlyList<SteamSettingsChoice> Choices);

    /// <summary>One boolean WSGM setting the page can change.</summary>
    /// <param name="Key">The row's key.</param>
    /// <param name="Label">Its label, worded as in WSGM Settings.</param>
    /// <param name="Description">Its description.</param>
    /// <param name="Field">The shared configuration field backing this row.</param>
    /// <param name="Confirm">A confirmation to ask first, or null.</param>
    /// <param name="Boot">Whether boot.json follows this field.</param>
    /// <param name="SteamInput">Whether the Steam Input shim follows this field.</param>
    private sealed record SettingToggle(
        string Key,
        string Label,
        string Description,
        WsgmSharedSetting Field,
        SteamSettingsConfirmation? Confirm = null,
        bool Boot = false,
        bool SteamInput = false)
    {
        internal bool Read(AppConfig config)
        {
            return (bool)Field.Read(config);
        }

        internal void Write(AppConfig config, bool value)
        {
            Field.Write(config, value);
        }
    }

    /// <summary>The sidebar's icons, in the toolkit's glyph convention: one solid shape on 24x24.</summary>
    private static class PageGlyphs
    {
        /// <summary>The power symbol, for how WSGM starts and looks after the device.</summary>
        internal const string General =
            "M11 2h2v10h-2ZM6.3 5.3l1.4 1.4A7 7 0 1 0 16.3 6.7l1.4-1.4A9 9 0 1 1 6.3 5.3Z";

        /// <summary>A plug, for what WSGM plugs into Steam.</summary>
        internal const string Integration =
            "M8 2h2v5H8ZM14 2h2v5h-2ZM5 7h14v4a7 7 0 0 1-6 6.9V22h-2v-4.1A7 7 0 0 1 5 11Z";

        /// <summary>A framed picture, a mountain under a sun, for the artwork providers.</summary>
        internal const string Artwork =
            "M3 4h18v16H3ZM5 6v9.6l4-4.6 3.5 4 2.5-2.8 4 4.4V6ZM16 8a1.5 1.5 0 1 0 0 3a1.5 1.5 0 1 0 0-3Z";

        /// <summary>A controller, with its d-pad and a button cut out.</summary>
        internal const string Device =
            "M7 7h10a5 5 0 0 1 4.8 6.4l-1.3 4.4A2.5 2.5 0 0 1 16.3 19L14 16h-4l-2.3 3a2.5 2.5 0 0 1-4.2-1.2"
            + "l-1.3-4.4A5 5 0 0 1 7 7ZM7 10v1.5H5.5V13H7v1.5h1.5V13H10v-1.5H8.5V10ZM16 10.5a1 1 0 1 0 0 2a1 1 0 1 0 0-2Z";

        /// <summary>A screen with a sheet over its right side, for the Overlay.</summary>
        internal const string QuickAccess = "M3 4h18v16H3ZM5 6v12h8V6ZM15 8h4v2h-4ZM15 12h4v2h-4Z";

        /// <summary>A gauge, for frame limits and drivers.</summary>
        internal const string Performance = "M12 4a9 9 0 0 0-9 9h2a7 7 0 0 1 14 0h2a9 9 0 0 0-9-9ZM11 13l5-5 1.4 1.4-5 5Z";

        /// <summary>A monitor on its stand.</summary>
        internal const string Display = "M2 4h20v13H2ZM4 6v9h16V6ZM8 19h8v2H8Z";

        /// <summary>A list with a play mark, for apps that start in order.</summary>
        internal const string Startup = "M4 5h11v2H4ZM4 11h11v2H4ZM4 17h7v2H4ZM17 13l5 4-5 4Z";

        /// <summary>A painter's palette, for the accent and the splash.</summary>
        internal const string Appearance =
            "M12 3a9 9 0 1 0 0 18c1 0 1.5-.8 1.5-1.5S13 18 13 17s.8-1.5 1.8-1.5H17a4 4 0 0 0 4-4C21 6.6 17 3 12 3Z"
            + "M7 11a1.5 1.5 0 1 1 0 3a1.5 1.5 0 0 1 0-3ZM10 7a1.5 1.5 0 1 1 0 3a1.5 1.5 0 0 1 0-3Z"
            + "M15 7a1.5 1.5 0 1 1 0 3a1.5 1.5 0 0 1 0-3Z";

        /// <summary>Four blocks, for the plugins that extend WSGM.</summary>
        internal const string Plugins = "M4 4h7v7H4ZM13 4h7v7h-7ZM4 13h7v7H4ZM13 13h7v7h-7Z";

        /// <summary>A page of lines, for the log.</summary>
        internal const string Diagnostics = "M5 2h10l4 4v16H5ZM7 4v16h10V7h-3V4ZM9 10h6v2H9ZM9 14h6v2H9Z";

        /// <summary>An i in a circle.</summary>
        internal const string About =
            "M12 2a10 10 0 1 0 0 20a10 10 0 1 0 0-20ZM12 4a8 8 0 1 1 0 16a8 8 0 1 1 0-16ZM11 10h2v7h-2ZM11 7h2v2h-2Z";
    }
}
