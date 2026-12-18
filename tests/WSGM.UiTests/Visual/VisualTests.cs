using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using WSGM.Core;
using WSGM.Overlay;
using WSGM.Settings;
using WSGM.UiTests.Fakes;
using WSGM.UiTests.Infrastructure;

namespace WSGM.UiTests.Visual;

public sealed class VisualTests
{
    [AvaloniaTheory]
    [InlineData("overlay-keyboard-720p", true, 1280, 720, 1.0)]
    [InlineData("overlay-keyboard-4k-scaled", true, 3840, 2160, 2.0)]
    [InlineData("overlay-power-menu-720p", false, 1280, 720, 1.0)]
    [InlineData("overlay-power-menu-4k-scaled", false, 3840, 2160, 2.0)]
    public void Surface(string name, bool keyboard, int width, int height, double uiScale)
    {
        using UiFixture fixture = new();
        var window = fixture.Overlay(width, height, uiScale);
        if (keyboard)
        {
            window.Surfaces.ShowKeyboard(new KeyboardPanel("Enter text", "Full keyboard", 256));
        }
        else
        {
            window.ShowPowerMenu();
        }

        Dispatcher.UIThread.RunJobs();
        VisualBaseline.Verify(window, name);
    }

    [AvaloniaTheory]
    [InlineData("overlay-quick-access-980", "quick-access", 980, 640)]
    [InlineData("overlay-quick-access-1280", "quick-access", 1280, 800)]
    [InlineData("overlay-quick-access-1920", "quick-access", 1920, 1080)]
    [InlineData("overlay-quick-access-game-mode-980", "game-mode", 980, 640)]
    [InlineData("overlay-quick-access-game-mode-1280", "game-mode", 1280, 800)]
    [InlineData("overlay-device-core-1280", "core", 1280, 800)]
    [InlineData("overlay-device-core-1920", "core", 1920, 1080)]
    [InlineData("overlay-device-plugin-1280", "plugin", 1280, 800)]
    [InlineData("overlay-device-plugin-1920", "plugin", 1920, 1080)]
    [InlineData("overlay-steam-1280", "steam", 1280, 800)]
    [InlineData("overlay-tools-1280", "tools", 1280, 800)]
    [InlineData("overlay-about-1280", "about", 1280, 800)]
    [InlineData("overlay-power-1280", "power", 1280, 800)]
    [InlineData("overlay-steam-980", "steam", 980, 640)]
    [InlineData("overlay-tools-980", "tools", 980, 640)]
    [InlineData("overlay-power-980", "power", 980, 640)]
    [InlineData("overlay-quick-access-720p", "quick-access", 1280, 720)]
    [InlineData("overlay-quick-access-720p-scaled", "quick-access", 1280, 720, 1.5)]
    [InlineData("overlay-quick-access-4k", "quick-access", 3840, 2160)]
    [InlineData("overlay-quick-access-4k-scaled", "quick-access", 3840, 2160, 2.0)]
    [InlineData("overlay-steam-720p", "steam", 1280, 720)]
    [InlineData("overlay-steam-4k-scaled", "steam", 3840, 2160, 2.0)]
    [InlineData("overlay-tools-720p", "tools", 1280, 720)]
    [InlineData("overlay-tools-4k-scaled", "tools", 3840, 2160, 2.0)]
    [InlineData("overlay-power-720p", "power", 1280, 720)]
    [InlineData("overlay-power-4k-scaled", "power", 3840, 2160, 2.0)]
    public async Task Overlay(string name, string page, int width, int height, double uiScale = 1.0)
    {
        using FakeDevice device = new();
        using UiFixture fixture = new();
        using var schemes = UiFixture.PowerProfiles(new FakePower());
        await schemes.RefreshAsync();
        var window = fixture.Overlay(width, height, uiScale);
        if (page == "game-mode")
        {
            // In Game Mode the taskbar owns the open windows and tray icons: the sheet's Open apps row collapses.
            ((OverlayViewModel)window.DataContext!).ExplorerRunning = false;
            Dispatcher.UIThread.RunJobs();
            Assert.False(UiFixture.Named<Border>(window, "AppsStrip").IsVisible);
        }

        // Every destination opens its selected section beside a persistent rail. With no device
        // source attached, Device is hidden and these are the remaining destination indexes.
        if (page is "steam" or "tools" or "about" or "power")
        {
            UiFixture.Click(window, UiFixture.Tab(window, page switch
            {
                "steam" => 1,
                "tools" or "about" => 2,
                _ => 3
            }));
            if (page == "about")
            {
                UiFixture.Click(window, UiFixture.Rail(window, OverlayPage.SystemAbout));
            }
        }
        else if (page is not ("quick-access" or "game-mode"))
        {
            window.AttachPowerSchemes(schemes);
            if (page == "plugin")
            {
                window.AttachDeviceBridge(device);
            }

            UiFixture.Click(window, UiFixture.Tab(window, 2));
            if (page == "plugin")
            {
                UiFixture.Click(window, UiFixture.Rail(window, "device.section.plugin.info"));
            }
        }

        Dispatcher.UIThread.RunJobs();
        Assert.Equal(width, window.ClientSize.Width);
        Assert.Equal(height, window.ClientSize.Height);
        VisualBaseline.Verify(window, name);
    }

    [AvaloniaTheory]
    [InlineData("overlay-power-button-980", 980, 640)]
    [InlineData("overlay-power-button-1280", 1280, 800)]
    public void PowerButton(string name, int width, int height)
    {
        using UiFixture fixture = new();
        var window = fixture.Overlay(width, height);
        UiFixture.Click(window, UiFixture.Tab(window, 3));
        UiFixture.Click(window, UiFixture.Rail(window, OverlayPage.PowerActions));
        var model = Assert.IsType<OverlayViewModel>(window.DataContext);
        model.PowerButtonAvailable = true;
        // A desktop choice: Game Mode always uses Steam suspend, so it is not offered here.
        model.PowerButtonShortPress = PowerButtonShortPress.Hibernate;
        Dispatcher.UIThread.RunJobs();
        var section = window.PanelPowerActions.PowerButtonSection;
        Assert.True(section.IsVisible);
        section.BringIntoView();
        Dispatcher.UIThread.RunJobs();
        VisualBaseline.Verify(window, name);
    }

    [AvaloniaTheory]
    [InlineData("settings-general-1024", 0, 1024, 700)]
    [InlineData("settings-general-1280", 0, 1280, 800)]
    [InlineData("settings-steam-1024", 1, 1024, 700)]
    [InlineData("settings-device-1024", 2, 1024, 700)]
    [InlineData("settings-quick-access-1024", 3, 1024, 700)]
    [InlineData("settings-performance-1024", 4, 1024, 700)]
    [InlineData("settings-startup-1024", 6, 1024, 700)]
    [InlineData("settings-diagnostics-1024", 9, 1024, 700)]
    [InlineData("settings-quick-access-1280", 3, 1280, 800)]
    [InlineData("settings-appearance-1024", 7, 1024, 700)]
    [InlineData("settings-appearance-1280", 7, 1280, 800)]
    [InlineData("settings-about-1024", 10, 1024, 700)]
    [InlineData("settings-about-1280", 10, 1280, 800)]
    public void Settings(string name, int page, int width, int height)
    {
        using UiFixture fixture = new();
        Window window = fixture.Settings(width, height);
        UiFixture.Click(window, UiFixture.Tab(window, page));
        if (page == 0)
        {
            FreezeUpdateStatus(window);
        }

        Assert.Equal(width, window.ClientSize.Width);
        Assert.Equal(height, window.ClientSize.Height);
        VisualBaseline.Verify(window, name);
    }

    // Diagnostics with the log upload asking for confirmation, and after both files went up, both
    // scrolled into view at the Settings floor and at a larger window.
    [AvaloniaTheory]
    [InlineData("settings-diagnostics-log-confirm-1024", false, 1024, 700)]
    [InlineData("settings-diagnostics-log-confirm-1280", false, 1280, 800)]
    [InlineData("settings-diagnostics-log-uploaded-1024", true, 1024, 700)]
    [InlineData("settings-diagnostics-log-uploaded-1280", true, 1280, 800)]
    public async Task SettingsLogUpload(string name, bool uploaded, int width, int height)
    {
        using UiFixture fixture = new();
        fixture.LogFiles =
        [
            new LogUploadFile("wsgm.log", @"X:\wsgm.log", 1_258_291, false),
            new LogUploadFile("wsgm.old.log", @"X:\wsgm.old.log", 5_242_880, true)
        ];
        fixture.UploadLogs = (_, _) => Task.FromResult("https://filebin.net/wsgm-0123456789abcdef0123456789abcdef");
        var window = fixture.Settings(width, height);
        FreezeUpdateStatus(window);
        UiFixture.Click(window, UiFixture.Tab(window, 9));
        var model = Assert.IsType<SettingsViewModel>(window.DataContext);
        model.Clipboard = _ => Task.CompletedTask;
        await model.PrepareLogUploadAsync();
        if (uploaded)
        {
            await model.UploadLogAsync();
        }

        Dispatcher.UIThread.RunJobs();
        window.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "LogRow").BringIntoView();
        Dispatcher.UIThread.RunJobs();
        VisualBaseline.Verify(window, name);
    }

    // The Plugins tab with one common-plugin card for every badge tone: an installed tested plugin, an
    // installed local build, a blind community plugin to install, an unavailable first-party plugin and a
    // community plugin this release could not build.
    [AvaloniaTheory]
    [InlineData("settings-plugins-1024", 1024, 700)]
    [InlineData("settings-plugins-1280", 1280, 800)]
    public void SettingsPlugins(string name, int width, int height)
    {
        using UiFixture fixture = new();
        var window = fixture.Settings(width, height);
        var model = Assert.IsType<SettingsViewModel>(window.DataContext);
        foreach (var state in PluginRows())
        {
            PluginPackageRow row = new(state, _ => Task.FromResult(""));
            (state.Section switch
            {
                PluginPackageSection.Installed => model.InstalledPackages,
                PluginPackageSection.Available => model.AvailablePackages,
                _ => model.UnavailablePackages
            }).Add(row);
        }

        UiFixture.Click(window, UiFixture.Tab(window, 8));
        VisualBaseline.Verify(window, name);
    }

    // Freeze only sample version data; the production caption and layout still render normally.
    private static void FreezeUpdateStatus(Window window)
    {
        var model = Assert.IsType<SettingsViewModel>(window.DataContext);
        var updateStatus = Assert.Single(window.GetVisualDescendants().OfType<TextBlock>(),
            text => text.IsEffectivelyVisible && text.Text == model.UpdateStatusText);
        updateStatus.Bind(TextBlock.TextProperty,
            new Binding { Source = "WSGM 2.1.0 is current. Not checked yet.", Mode = BindingMode.OneWay });
        Dispatcher.UIThread.RunJobs();
    }

    private static PluginPackageRowState[] PluginRows()
    {
        PluginBadge Badge(string text, PluginBadgeTone tone)
        {
            return new PluginBadge(text, tone);
        }

        return
        [
            new PluginPackageRowState("example.shortcuts", "Game shortcuts",
                PluginPackageSection.Installed,
                [
                    Badge("Installed", PluginBadgeTone.Good), Badge("v1.2.0", PluginBadgeTone.Neutral),
                    Badge("Integration", PluginBadgeTone.Neutral), Badge("First-party", PluginBadgeTone.Accent),
                    Badge("Hardware-tested", PluginBadgeTone.Good)
                ], "", PluginPackageAction.Remove, "shortcuts.wsgmpkg"),
            new PluginPackageRowState("wsgm.ir", "IR Blaster", PluginPackageSection.Installed,
            [
                Badge("Removing", PluginBadgeTone.Warn), Badge("v0.2.0", PluginBadgeTone.Neutral),
                Badge("Integration", PluginBadgeTone.Neutral), Badge("Local build", PluginBadgeTone.Neutral)
            ], "Removed at the next start.", PluginPackageAction.None, "ir.wsgmpkg"),
            new PluginPackageRowState("example.rgb", "RGB Sync", PluginPackageSection.Available,
            [
                Badge("Available", PluginBadgeTone.Info), Badge("v0.4.1", PluginBadgeTone.Neutral),
                Badge("Integration", PluginBadgeTone.Neutral), Badge("Community", PluginBadgeTone.Community),
                Badge("Blind", PluginBadgeTone.Warn)
            ], "Developer: rgb-dev@example.com", PluginPackageAction.Install, "rgb.wsgmpkg"),
            new PluginPackageRowState("example.capture", "Capture controls",
                PluginPackageSection.Unavailable,
                [
                    Badge("Unavailable", PluginBadgeTone.Neutral), Badge("v0.2.0", PluginBadgeTone.Neutral),
                    Badge("Integration", PluginBadgeTone.Neutral), Badge("First-party", PluginBadgeTone.Accent),
                    Badge("Blind", PluginBadgeTone.Warn)
                ], "", PluginPackageAction.None, ""),
            new PluginPackageRowState("example.fans", "example.fans", PluginPackageSection.Unavailable,
                [Badge("Outdated", PluginBadgeTone.Bad), Badge("Community", PluginBadgeTone.Community)],
                "No build for WSGM 2.0.0. Developer: fans-dev@example.com", PluginPackageAction.None, "")
        ];
    }
}
