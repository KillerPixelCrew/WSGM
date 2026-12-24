using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LibHandheld.Contracts;
using WSGM.Install;
using WSGM.Setup;
using WSGM.Setup.UI;
using WSGM.Testing;
using WSGM.UiTests.Infrastructure;

namespace WSGM.UiTests.Overlay;

public sealed class SetupHardwareCaptureTests
{
    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void PawnIoIsListedOnEveryPc(bool supported, bool declined)
    {
        using var fixture = new UiFixture();
        var identity = supported
            ? new DeviceIdentitySnapshot
            {
                BaseboardManufacturer = "ASUSTeK COMPUTER INC.", BaseboardProduct = "RC72LA"
            }
            : new DeviceIdentitySnapshot { BaseboardManufacturer = "Contoso", BaseboardProduct = "Desktop" };
        var offers = PluginOffers.Compute(new BundleManifest { SchemaVersion = 1, WsgmVersion = "2.1.0" },
            identity, [], []);
        var page = new HardwarePage(supported ? "ROG Ally X" : "Contoso Desktop", identity.BaseboardProduct!, offers,
            () => { }) { InstallPlugin = !declined };
        var model = new SetupViewModel(new SetupOptions(), null, page,
            ["welcome", "hardware", "profile", "progress", "summary"], 1);
        var window = new SetupWindow { Width = 1280, Height = 800, DataContext = model };
        window.Styles.Add(new StyleInclude(new Uri("avares://WSGM.Setup/"))
        {
            Source = new Uri("avares://WSGM.Setup/UI/SetupTheme.axaml")
        });
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var pawnIo = SetupComponents.DisplayName(SetupComponent.PawnIo);
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(),
            text => text.Text == pawnIo && text.IsEffectivelyVisible);
        var directory = Path.Combine(RepositoryFiles.Root, "TestResults", "ui",
            $"setup-hardware-{(supported ? declined ? "declined" : "supported" : "none")}");
        Directory.CreateDirectory(directory);
        DevicePageCaptureTests.Capture(window, Path.Combine(directory, "viewport.png"));
        window.Close();
    }
}
