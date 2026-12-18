using System;
using System.Collections.Generic;

namespace WSGM.Shell;

/// <summary>The firmware workflow both surfaces borrow; views own no network, installer or hardware lifetime.</summary>
internal interface IHandheldFirmwareSource : IChangeSource
{
    /// <summary>Raised when only a progress percentage changed.</summary>
    event Action? ProgressChanged;

    /// <summary>Why the updater is unavailable, or null when the model has a firmware feed.</summary>
    string? Unavailable { get; }

    /// <summary>The current state of every component.</summary>
    IReadOnlyList<HandheldFirmwareState> Snapshot();

    /// <summary>Why an install would be refused now (power, games, elevation), or null.</summary>
    string? InstallRefusal();

    /// <summary>Starts a check unless another operation runs.</summary>
    bool Check();

    /// <summary>Checks once when nothing was checked this session; surfaces call it when they open.</summary>
    void CheckIfStale();

    /// <summary>The explicit confirmed action from either surface.</summary>
    /// <param name="componentId">The component's <see cref="HandheldFirmwareState.Id" />.</param>
    /// <param name="confirmedVersion">The version the user confirmed.</param>
    bool Install(string componentId, string confirmedVersion);

    /// <summary>Cancels a check or a download before anything is written.</summary>
    void Cancel();
}
