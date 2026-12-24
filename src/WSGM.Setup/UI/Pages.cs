using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using WSGM.Install;
using WSGM.Setup.Engine;

namespace WSGM.Setup.UI;

/// <summary>Property-change plumbing for the setup view models.</summary>
internal abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        Raise(name);
        return true;
    }

    protected void Raise([CallerMemberName] string? name = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

/// <summary>A command that runs an action.</summary>
/// <param name="execute">
///     Action invoked synchronously on the caller's thread; the command is always enabled and ignores
///     its parameter.
/// </param>
internal sealed class Command(Action execute) : ICommand
{
    public event EventHandler? CanExecuteChanged
    {
        add { }
        remove { }
    }

    public bool CanExecute(object? parameter)
    {
        return true;
    }

    public void Execute(object? parameter)
    {
        execute();
    }
}

/// <summary>What every page shows above its body and in the action row.</summary>
internal abstract class Page : Observable
{
    public abstract string Eyebrow { get; }
    public abstract string Title { get; }
    public virtual string Lead => "";
    public bool HasLead => Lead.Length > 0;

    /// <summary>The primary button's label, or empty to hide it.</summary>
    public virtual string Primary => "Continue";

    /// <summary>The back button's label, or empty to hide it.</summary>
    public virtual string Back => "Back";

    public virtual bool PrimaryIsDanger => false;

    /// <summary>What a request to close the window does on this page.</summary>
    public virtual CloseBehaviour OnClose => CloseBehaviour.Ask;

    /// <summary>The question asked before closing, when <see cref="OnClose" /> is Ask.</summary>
    public virtual string CloseQuestion => "Nothing has been installed yet.";
}

/// <summary>How a page answers the window's close box, Alt+F4 and the taskbar.</summary>
internal enum CloseBehaviour
{
    /// <summary>Close at once; nothing is in progress.</summary>
    Close,

    /// <summary>Show <see cref="ConfirmClosePage" /> first.</summary>
    Ask,

    /// <summary>Ignore the request; steps are running.</summary>
    Refuse
}

/// <summary>A page that only explains something: a refusal or a check in progress.</summary>
/// <param name="eyebrow">Context label above the heading.</param>
/// <param name="title">Page heading.</param>
/// <param name="lead">Explanatory text; empty hides the lead area.</param>
/// <param name="primary">Primary button label; empty hides the button. The page permits window close.</param>
internal sealed class MessagePage(string eyebrow, string title, string lead, string primary = "Close") : Page
{
    public override string Eyebrow { get; } = eyebrow;
    public override string Title { get; } = title;
    public override string Lead { get; } = lead;
    public override string Primary { get; } = primary;
    public override string Back => "";
    public override CloseBehaviour OnClose => CloseBehaviour.Close;
}

internal sealed class WelcomePage(
    Version version,
    bool steamFound,
    string prerequisites = "Selected RTSS needs an internet connection if it is missing.") : Page
{
    public override string Eyebrow => $"WSGM {SetupEngine.Display(version)}";
    public override string Title => "Set up WSGM";

    public override string Lead =>
        "Game Mode for Windows handhelds. Setup checks your hardware, asks how you want WSGM to start, and installs everything in one go.";

    public string InstallPath => InstallLayout.Root;
    public string SteamStatus => steamFound ? "Found" : "Not found. Install Steam first.";
    public string Prerequisites { get; } = prerequisites;
    public override string Primary => "Get started";
    public override string Back => "";
}

internal sealed class LegacyPage(string legacyVersion, Version version) : Page
{
    public override string Eyebrow => $"WSGM {legacyVersion} → {SetupEngine.Display(version)}";
    public override string Title => $"WSGM {legacyVersion} is removed first";

    public override string Lead =>
        $"WSGM {legacyVersion} was installed with the old installer. Setup uninstalls it before installing this version. Nothing is carried over: this version asks everything again.";

    public override string Primary => "Continue";
    public override string Back => "";
}

internal sealed class UpdatePage(
    IReadOnlyList<string> changes,
    IReadOnlyList<string> outdated,
    string from,
    string to,
    IReadOnlyList<CommonOption> graphics)
    : Page
{
    /// <summary>Graphics plugins for this PC's adapters that the update adds, checked by default.</summary>
    public IReadOnlyList<CommonOption> Graphics { get; } = graphics;

    public bool HasGraphics => Graphics.Count > 0;

    public override string Eyebrow => $"WSGM {from} → {to}";
    public override string Title => "Update WSGM";
    public override string Lead => "Everything is updated together: WSGM itself and the plugins it ships with.";
    public IReadOnlyList<string> Changes { get; } = changes;
    public IReadOnlyList<string> Outdated { get; } = outdated;
    public bool HasOutdated => Outdated.Count > 0;
    public override string Primary => HasOutdated ? "Update anyway" : "Update";
    public override string Back => HasOutdated ? $"Stay on {from}" : "";
}

internal sealed class MaintainPage(Version version, Action repair, Action uninstall, Action close) : Page
{
    public override string Eyebrow => $"WSGM {SetupEngine.Display(version)} is installed";
    public override string Title => "What do you want to do?";
    public ICommand Repair { get; } = new Command(repair);
    public ICommand Uninstall { get; } = new Command(uninstall);
    public ICommand Close { get; } = new Command(close);
    public override string Primary => "";
    public override string Back => "";
    public override CloseBehaviour OnClose => CloseBehaviour.Close;
}

/// <summary>The native backend for the exact detected handheld.</summary>
/// <param name="offer">Pure hardware support metadata.</param>
internal sealed class CandidateOption(HandheldOffer offer) : Observable
{
    private bool _selected;
    public HandheldOffer Offer { get; } = offer;
    public string Name => Offer.Definition.Name;

    public string Badges => Offer.Definition.HardwareVerified
        ? "Built-in support, exact model, hardware verified"
        : "Built-in support, exact model, hardware unverified";

    public bool Selected
    {
        get => _selected;
        set => Set(ref _selected, value);
    }
}

/// <summary>One common or graphics plugin setup can add.</summary>
/// <param name="plugin">Bundled plugin represented by this option.</param>
/// <param name="isChecked">Initial inclusion choice, editable through Checked.</param>
internal sealed class CommonOption(BundledPlugin plugin, bool isChecked) : Observable
{
    private bool _checked = isChecked;
    public BundledPlugin Plugin { get; } = plugin;
    public string Name => $"{Plugin.Name} {Plugin.Version}";

    public bool Checked
    {
        get => _checked;
        set => Set(ref _checked, value);
    }
}

internal sealed class HardwarePage : Page
{
    private bool _installPlugin = true;

    public HardwarePage(string device, string identity, PluginOffers offers, Action changed)
    {
        Device = device;
        Identity = identity;
        foreach (var offer in offers.Handheld is { } support ? new[] { support } : [])
        {
            CandidateOption option = new(offer)
                { Selected = true };
            option.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(CandidateOption.Selected) && option.Selected)
                {
                    foreach (var other in Candidates.Where(candidate => candidate != option))
                    {
                        other.Selected = false;
                    }

                    Refresh();
                    changed();
                }
            };
            Candidates.Add(option);
        }

        // Graphics plugins are only offered for adapters this machine has, so each starts checked.
        foreach (var gpu in offers.Gpu)
        {
            Graphics.Add(new CommonOption(gpu.Plugin, true));
        }

        foreach (var common in offers.Common)
        {
            Commons.Add(new CommonOption(common.Plugin, common.Installed));
        }
    }

    public string Device { get; }
    public string Identity { get; }
    public ObservableCollection<CandidateOption> Candidates { get; } = [];
    public ObservableCollection<CommonOption> Commons { get; } = [];
    public ObservableCollection<CommonOption> Graphics { get; } = [];
    public bool HasGraphics => Graphics.Count > 0;
    public bool HasMatch => Candidates.Count > 0;
    public bool NoMatch => !HasMatch;
    public bool HasCommons => Commons.Count > 0;
    public CandidateOption? Chosen => InstallPlugin ? Candidates.FirstOrDefault(candidate => candidate.Selected) : null;

    public bool InstallPlugin
    {
        get => _installPlugin;
        set
        {
            if (Set(ref _installPlugin, value))
            {
                Raise(nameof(SkipPlugin));
                Raise(nameof(ShowPlugin));
                Refresh();
            }
        }
    }

    /// <summary>
    ///     Declines native support, for someone who keeps Handheld Companion or another tool managing the device.
    ///     WSGM then leaves the hardware alone and the profile starts from Minimal.
    /// </summary>
    public bool SkipPlugin
    {
        get => !_installPlugin;
        set
        {
            if (value)
            {
                InstallPlugin = false;
            }
        }
    }

    /// <summary>Whether native support metadata and required components are shown.</summary>
    public bool ShowPlugin => HasMatch && _installPlugin;

    /// <summary>What accepting installs, in one line under the choice.</summary>
    public string AcceptDetail => Candidates.Count == 1
        ? Candidates[0].Offer.Definition.HasController
            ? $"Enables the controls implemented for {Candidates[0].Name}, including controller management."
            : $"Enables the controls implemented for {Candidates[0].Name}. Controller management is unavailable for this model."
        : "";

    public override string Eyebrow => "Hardware";

    public override string Title =>
        !HasMatch
            ? "No hardware support for this device yet"
            : "Good news! Your hardware is supported.";

    public override string Lead =>
        !HasMatch
            ? "WSGM installs and works without it. Power limits, fans and the virtual controller stay off."
            : "";

    /// <summary>Additional hardware warning, when applicable.</summary>
    public string Caution => Candidates.Count == 1 && !Candidates[0].Offer.Definition.HardwareVerified
        ? "This exact model matches, but its support has not been verified on hardware. Try its controls carefully and report problems."
        : "";

    public bool HasCaution => Caution.Length > 0;

    public IReadOnlyList<string> WillInstall =>
        Chosen is { } chosen
            ? [.. new[] { chosen.Name }.Concat(chosen.Offer.Components.Select(SetupComponents.DisplayName))]
            : [SetupComponents.DisplayName(SetupComponent.PawnIo)];

    private void Refresh()
    {
        Raise(nameof(Chosen));
        Raise(nameof(Caution));
        Raise(nameof(HasCaution));
        Raise(nameof(WillInstall));
    }
}

/// <summary>One line of the Customize panel.</summary>
/// <param name="key">Stable feature key written to setup answers.</param>
/// <param name="label">Switch label shown to the user.</param>
/// <param name="description">Explanatory text; empty omits it.</param>
/// <param name="on">Initial requested switch state.</param>
/// <param name="parent">Parent feature key for dependency and indentation, or null for a top-level option.</param>
internal sealed class FeatureOption(string key, string label, string description, bool on, string? parent) : Observable
{
    private bool _enabled = true;
    private bool _on = on;
    public string Key { get; } = key;
    public string Label { get; } = label;
    public string Description { get; } = description;
    public string? Parent { get; } = parent;
    public string Group { get; init; } = "";

    /// <summary>Whether WSGM 1.0 lacked this, for the NEW badge.</summary>
    public bool IsNew { get; init; }

    /// <summary>A sub-feature, indented under the switch it depends on.</summary>
    public bool IsChild => Parent is not null;

    public bool HasDescription => Description.Length > 0;

    public bool On
    {
        get => _on;
        set => Set(ref _on, value);
    }

    public bool Enabled
    {
        get => _enabled;
        set => Set(ref _enabled, value);
    }
}

internal sealed class DriversPage : Page
{
    public override string Eyebrow => "Drivers";
    public override string Title => "Your controls will drop out for a moment";

    public override string Lead =>
        "The virtual controller needs two drivers. Installing one of them restarts every USB hub.";

    public override string Primary => "Install";
}

/// <summary>One line of the progress and summary pages.</summary>
/// <param name="step">Borrowed engine step; the row reads its current state when Update raises notifications.</param>
internal sealed class StepRow(SetupStep step) : Observable
{
    public SetupStep Step { get; } = step;
    public string Label => Step.State is StepState.Done or StepState.Skipped ? Step.DoneLabel : Step.Label;
    public string Note => Step.Note;
    public bool HasNote => Note.Length > 0;

    public string Glyph => Step.State switch
    {
        StepState.Done => "✓",
        StepState.Failed => "!",
        StepState.Skipped => "–",
        StepState.Running => "…",
        _ => ""
    };

    public void Update()
    {
        Raise(nameof(Label));
        Raise(nameof(Note));
        Raise(nameof(HasNote));
        Raise(nameof(Glyph));
    }
}

internal sealed class ProgressPage(string eyebrow, string title) : Page
{
    private string _running = "";
    public ObservableCollection<StepRow> Steps { get; } = [];
    public override string Eyebrow => eyebrow;

    public override string Title => _running.Length > 0 ? _running + "…" : title;

    public override string Lead =>
        Steps.FirstOrDefault(row => row.Step.State is StepState.Running)?.Step.Hint ??
        "Keep the device on and plugged in.";

    public override string Primary => "";
    public override string Back => "";

    /// <summary>An install interrupted mid-swap is not a WSGM that starts.</summary>
    public override CloseBehaviour OnClose => CloseBehaviour.Refuse;

    public double Percent => Steps.Count == 0
        ? 0
        : 100.0 * Steps.Count(row => row.Step.State is not (StepState.Waiting or StepState.Running)) / Steps.Count;

    public void Update()
    {
        foreach (var row in Steps)
        {
            row.Update();
        }

        _running = Steps.FirstOrDefault(row => row.Step.State is StepState.Running)?.Step.Label ?? "";
        Raise(nameof(Title));
        Raise(nameof(Lead));
        Raise(nameof(Percent));
    }
}

internal sealed class SummaryPage(
    string eyebrow,
    string title,
    string lead,
    IReadOnlyList<StepRow> steps,
    string problem,
    string primary,
    string back,
    bool startWsgm = false,
    bool offerRestart = false) : Page
{
    public override string Eyebrow { get; } = eyebrow;
    public override string Title { get; } = title;
    public override string Lead { get; } = lead;
    public IReadOnlyList<StepRow> Steps { get; } = steps;
    public string Problem { get; } = problem;
    public bool HasProblem => Problem.Length > 0;
    public override string Primary { get; } = primary;
    public override string Back { get; } = back;
    public override CloseBehaviour OnClose => CloseBehaviour.Close;

    /// <summary>Whether the primary action restarts Windows; the secondary one then finishes without it.</summary>
    internal bool OffersRestart { get; } = offerRestart;

    internal void Complete(Action start, Action close)
    {
        if (startWsgm)
        {
            start();
        }

        close();
    }
}

/// <summary>Shown when the window is asked to close mid-flow; holds the page to go back to.</summary>
/// <param name="resume">Existing page instance restored by Keep going, preserving its choices.</param>
internal sealed class ConfirmClosePage(Page resume) : Page
{
    public Page Resume { get; } = resume;
    public override string Eyebrow => "Quit";
    public override string Title => "Quit setup?";
    public override string Lead => Resume.CloseQuestion;
    public override string Primary => "Keep going";
    public override string Back => "Quit setup";
    public override CloseBehaviour OnClose => CloseBehaviour.Close;
}

/// <summary>
///     The end of a run that turned WSGM's autostart off so the USB/IP driver can be replaced on the next
///     boot. The only way forward is the restart; setup comes back on its own afterwards.
/// </summary>
/// <param name="steps">Completed run's rows displayed in the restart summary.</param>
/// <param name="resumes">
///     Whether setup is scheduled to reopen automatically after restart; false asks the user to run it
///     again.
/// </param>
internal sealed class RestartPage(IReadOnlyList<StepRow> steps, bool resumes) : Page
{
    public override string Eyebrow => "Restart";
    public override string Title => "Restart to finish the controller driver";

    public override string Lead =>
        "The USB/IP driver can only be replaced before anything attaches to it, and WSGM attaches its "
        + "controller seconds after sign-in. WSGM's autostart is off now. "
        + (resumes
            ? "After the restart, setup opens on its own, installs the driver and turns WSGM back on."
            : "After the restart, run this setup again: it installs the driver and turns WSGM back on.");

    public IReadOnlyList<StepRow> Steps { get; } = steps;
    public override string Primary => "Restart now";
    public override string Back => "";

    public override string CloseQuestion =>
        "WSGM does not start again until Windows restarts and setup installs the driver. "
        + (resumes
            ? "Setup opens on its own after that restart, whenever you do it."
            : "Run this setup again after that restart.");
}

internal sealed class UninstallPage(
    string version,
    bool usbipOwned,
    bool hidHideOwned,
    bool pawnIoOwned = false,
    bool inpOutOwned = false) : Page
{
    private bool _confirming;
    private bool _custom;
    private bool _keepData = true;
    private bool _removeHidHide = hidHideOwned;
    private bool _removeInpOut;
    private bool _removePawnIo;
    private bool _removeUsbip = usbipOwned;

    public override string Eyebrow => $"WSGM {version}";
    public override string Title => _confirming ? "Uninstall WSGM now?" : "Uninstall WSGM";

    public override string Lead => _confirming
        ? "WSGM and Steam close. The program files are deleted."
        : "WSGM, its plugins and its sign-in service are removed. Windows settings WSGM changed are put back.";

    public bool CanRemoveUsbip { get; } = usbipOwned;
    public bool CanRemoveHidHide { get; } = hidHideOwned;
    public bool CanRemovePawnIo { get; } = pawnIoOwned;
    public bool CanRemoveInpOut { get; } = inpOutOwned;
    public bool HasOwnedComponents => CanRemoveUsbip || CanRemoveHidHide || CanRemovePawnIo || CanRemoveInpOut;

    public bool RemovePawnIo
    {
        get => _removePawnIo;
        set => Set(ref _removePawnIo, value);
    }

    public bool RemoveInpOut
    {
        get => _removeInpOut;
        set => Set(ref _removeInpOut, value);
    }

    public bool KeepData
    {
        get => _keepData;
        set => Set(ref _keepData, value);
    }

    public bool RemoveUsbip
    {
        get => _removeUsbip;
        set => Set(ref _removeUsbip, value);
    }

    public bool RemoveHidHide
    {
        get => _removeHidHide;
        set => Set(ref _removeHidHide, value);
    }

    public bool Custom
    {
        get => _custom;
        set => Set(ref _custom, value);
    }

    public bool Confirming
    {
        get => _confirming;
        set
        {
            if (Set(ref _confirming, value))
            {
                Raise(nameof(Title));
                Raise(nameof(Lead));
                Raise(nameof(Primary));
                Raise(nameof(PrimaryIsDanger));
                Raise(nameof(Back));
                Raise(nameof(Editing));
                Raise(nameof(Consequences));
            }
        }
    }

    public bool Editing => !_confirming;

    public IReadOnlyList<string> Consequences =>
    [
        "WSGM and its plugins are removed",
        KeepData ? "Your settings and data are kept" : "Your settings and data are deleted",
        CanRemoveUsbip ? RemoveUsbip ? "The USB/IP driver is removed" : "The USB/IP driver stays" : "",
        CanRemoveHidHide ? RemoveHidHide ? "HidHide is removed" : "HidHide stays" : "",
        CanRemovePawnIo ? RemovePawnIo ? "PawnIO is removed" : "PawnIO stays" : "",
        CanRemoveInpOut ? RemoveInpOut ? "InpOut is removed" : "InpOut stays" : ""
    ];

    public override string Primary => _confirming ? "Uninstall" : "Continue";
    public override string Back => _confirming ? "Back" : "Cancel";
    public override bool PrimaryIsDanger => _confirming;
}
