using WSGM.Shell;

namespace WSGM.Overlay;

/// <summary>The session services the quick access sheet attaches to each time it opens.</summary>
/// <param name="Device">The device integration projection, when device integration runs.</param>
/// <param name="Performance">The shared RTSS performance rows.</param>
/// <param name="CommonPlugins">Widgets and panels of the explicitly enabled common plugins.</param>
/// <param name="DevicePrerequisites">What device integration still needs before it can run.</param>
/// <param name="Brightness">The panel backlight service.</param>
/// <param name="ManualTdp">The coordinator that owns the manual power mode.</param>
/// <param name="GameLibrary">The Game Library, outside overlay-test.</param>
/// <param name="Themes">The Steam themes, outside overlay-test.</param>
/// <param name="Animations">The boot movie, outside overlay-test.</param>
/// <param name="Graphics">The graphics packages' controls, or their simulation in overlay-test.</param>
/// <param name="Sounds">Steam UI sound packs, outside overlay-test.</param>
/// <param name="Artwork">The shared artwork owner; each browser has its own transient context.</param>
/// <param name="DisplayModes">The composition's display-mode operations.</param>
/// <param name="PowerProfiles">The session's shared Windows power-profile selection workflow.</param>
/// <param name="Emulators">The independent emulator downloader/updater backend.</param>
/// <param name="Programs">The shared desktop application definitions and launch-or-focus owner.</param>
/// <param name="LaunchActions">Per-game launch configuration shared with the Steam page.</param>
/// <param name="LibraryManager">SD Card Manager and Library Tab Manager shared with Steam, outside overlay-test.</param>
/// <param name="Notes">Structured game notebooks shared with Steam.</param>
/// <param name="Browser">The session-owned browser, initialized only on explicit opening.</param>
/// <param name="Screensavers">Local screensaver sources shared with Steam.</param>
/// <param name="GameTools">Per-game Game Tools shared with the Steam page, outside overlay-test.</param>
/// <param name="HybridCores">The session's shared processor core-preference workflow, which Steam's row also uses.</param>
/// <param name="Hotkeys">The key combinations the Overlay sends to the game in front.</param>
/// <param name="ScaledResolutions">
///     The GPU driver's custom resolution lists, shared with the WSGM section of Steam's Display settings; null
///     outside a resident session with a graphics owner, and in overlay-test, which must not write drivers.
/// </param>
/// <param name="DriverUpdates">The shared GPU updater, or null in the isolated overlay test.</param>
/// <param name="FirmwareUpdates">The shared handheld firmware updater, or null in the isolated overlay test.</param>
internal sealed record OverlaySources(
    IDeviceOverlaySource? Device = null,
    PerformanceOverlayBridge? Performance = null,
    CommonPluginOverlaySource? CommonPlugins = null,
    DevicePrerequisiteSource? DevicePrerequisites = null,
    NativeQamBrightnessService? Brightness = null,
    DeviceCoordinator? ManualTdp = null,
    GameLibraryService? GameLibrary = null,
    ThemeService? Themes = null,
    AnimationService? Animations = null,
    IGraphicsOverlaySource? Graphics = null,
    SoundPackService? Sounds = null,
    ArtworkBrowser? Artwork = null,
    DisplayModeAccess? DisplayModes = null,
    NativeQamPowerProfileService? PowerProfiles = null,
    IEmulatorBackend? Emulators = null,
    IProgramsSource? Programs = null,
    LaunchActionService? LaunchActions = null,
    LibraryManagerService? LibraryManager = null,
    NotesService? Notes = null,
    BrowserSession? Browser = null,
    ScreensaverService? Screensavers = null,
    IGameToolsSource? GameTools = null,
    NativeQamHybridCoreService? HybridCores = null,
    IHotkeysSource? Hotkeys = null,
    ScaledResolutionService? ScaledResolutions = null,
    IGpuDriverUpdateSource? DriverUpdates = null,
    IHandheldFirmwareSource? FirmwareUpdates = null);
