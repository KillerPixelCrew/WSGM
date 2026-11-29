using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace WSGM.Core;

/// <summary>
///     Keeps Steam's last-resort guide button chord template equal to the chord layout the user
///     last saved, so the edits survive Steam's own reload.
/// </summary>
/// <remarks>
///     <para>
///         Steam's controller layout editor autosaves the guide button chord layout under
///         <c>Steam Controller Configs\&lt;account&gt;\config\443510\</c> (443510 is the chord
///         pseudo-app), as <c>controller_neptune.vdf</c> or as a file named after the pad's vendor,
///         product and serial, then restarts its edit session because the selection
///         changed. For a Steam Deck type controller that restart ignores the selection and parses
///         <c>controller_base\chord_neptune.vdf</c>, the "last resort" template, three to four seconds
///         after the save. Every edit therefore vanished from the editor and was written back as
///         defaults on leaving. Valve has had the report since 2022 for both Windows and SteamOS; WSGM
///         is only affected because its managed target is that controller type.
///     </para>
///     <para>
///         Steam reads the template from disk on every edit-session start, measured on the reference
///         Claw on 2026-09-26. So this watches the autosave and copies it over the template within
///         milliseconds of each write, well ahead of the reload. Valve's own file is kept beside it as
///         <c>chord_neptune.vdf.wsgm-original</c> and comes back for the editor's "reset to defaults",
///         which is reported by the Steam UI hook (<c>wsgm.chord-reset</c>), when the mirror stops,
///         and at uninstall. A reset leaves a marker so an older autosave is not mirrored over it at
///         the next start. A Steam client update that replaces the template is noticed by the template
///         no longer carrying an autosave's <c>progenitor</c> line; the backup is refreshed from it.
///     </para>
///     <para>
///         The template is part of Steam's client package, and Steam's bootstrapper checks every
///         package file's size on each start ("Verifying file sizes only" in bootstrap_log.txt; only
///         executables are hashed). A size mismatch makes it reinstall the whole package, about ten
///         seconds on every start (Claw, 2026-09-26). The mirror therefore writes the layout with its
///         indentation stripped and padded with whitespace to exactly Valve's byte count, which the
///         KeyValues parser does not care about. A layout that does not fit even without any
///         whitespace is not mirrored, and says so once in the log.
///     </para>
/// </remarks>
internal sealed class SteamGuideChordMirror : IDisposable
{
    /// <summary>Steam's pseudo-app that owns the guide button chord layout.</summary>
    public const int ChordAppId = 443510;

    /// <summary>Steam chord-template filename used by the owned mirror.</summary>
    internal const string TemplateFileName = "chord_neptune.vdf";

    /// <summary>Suffix identifying the preserved pre-mirror template.</summary>
    internal const string BackupSuffix = ".wsgm-original";

    /// <summary>Suffix marking the reset-to-Steam-defaults recovery intent.</summary>
    internal const string ResetMarkerSuffix = ".wsgm-reset";

    private const string AutosavePattern = "*.vdf";
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(150);

    private static readonly Regex NeptuneType = new(
        "\"controller_type\"\\s+\"controller_neptune\"",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ChordProgenitor = new(
        "\"progenitor\"\\s+\"default://(?:[^\"\\r\\n]*[\\\\/])?controller_base[\\\\/]chord_neptune\\.vdf\"",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex Revision = new(
        "\"revision\"\\s+\"(\\d+)\"",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly string _configsRoot;
    private readonly Lock _gate = new();
    private readonly string _template;
    private Timer? _debounce;
    private bool _disposed;
    private bool _enabled = true;
    private int _retries;
    private bool _targetActive;
    private FileSystemWatcher? _templateWatcher;
    private FileSystemWatcher? _watcher;

    /// <summary>Creates a mirror over one Steam installation.</summary>
    /// <param name="steamDirectory">Steam's install directory.</param>
    public SteamGuideChordMirror(string steamDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(steamDirectory);
        _configsRoot = Path.Combine(steamDirectory, "steamapps", "common", "Steam Controller Configs");
        _template = Path.Combine(steamDirectory, "controller_base", TemplateFileName);
    }

    /// <summary>Whether the mirror is watching: the setting is on and a Steam Deck target is active.</summary>
    public bool Active
    {
        get
        {
            lock (_gate)
            {
                return _watcher is not null;
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        Update();
    }

    /// <summary>Raised when <see cref="Active" /> changed.</summary>
    public event Action? Changed;

    /// <summary>Creates a mirror for the installed Steam client, or null when Steam is not installed.</summary>
    /// <returns>The mirror, or null.</returns>
    public static SteamGuideChordMirror? ForInstalledSteam()
    {
        return Steam.InstallDirectory is { } directory ? new SteamGuideChordMirror(directory) : null;
    }

    /// <summary>Puts Valve's template back for one Steam installation and forgets the backup.</summary>
    /// <param name="steamDirectory">Steam's install directory.</param>
    /// <returns>Whether a backup existed and was restored.</returns>
    /// <remarks>The uninstall path; nothing here needs the watcher.</remarks>
    public static bool RestoreInstalledSteam(string steamDirectory)
    {
        using SteamGuideChordMirror mirror = new(steamDirectory);
        return mirror.RestoreDefault(true);
    }

    /// <summary>Applies the "keep guide button chord edits" setting.</summary>
    /// <param name="keepGuideChordEdits">The setting.</param>
    /// <remarks>
    ///     Turning off restores Valve's template: with the mirror gone, Steam would otherwise keep
    ///     loading a layout nothing maintains any more.
    /// </remarks>
    public void SetEnabled(bool keepGuideChordEdits)
    {
        lock (_gate)
        {
            _enabled = keepGuideChordEdits;
        }

        Update();
    }

    /// <summary>Applies the managed target's state.</summary>
    /// <param name="active">Whether the managed target is a Steam Deck type and active.</param>
    /// <remarks>Safe on any thread: the controller status event that drives it is raised on any thread.</remarks>
    public void SetSteamDeckTargetActive(bool active)
    {
        lock (_gate)
        {
            _targetActive = active;
        }

        Update();
    }

    /// <summary>Starts or stops the mirror from the stored setting and target state.</summary>
    private void Update()
    {
        bool changed;
        lock (_gate)
        {
            var wanted = !_disposed && _enabled && _targetActive;
            if (wanted == _watcher is not null)
            {
                if (!_enabled)
                {
                    RestoreUnderGate(forget: true);
                }

                return;
            }

            if (wanted)
            {
                changed = StartUnderGate();
            }
            else
            {
                StopUnderGate();
                RestoreUnderGate(forget: true);
                changed = true;
            }
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>Restores Valve's template ahead of the editor's own reload.</summary>
    /// <param name="forget">Whether the backup is deleted afterwards, as at uninstall.</param>
    /// <returns>Whether a backup existed and was restored.</returns>
    public bool RestoreDefault(bool forget = false)
    {
        lock (_gate)
        {
            try
            {
                var restored = RestoreUnderGate(forget);
                var marker = _template + ResetMarkerSuffix;
                if (forget)
                {
                    File.Delete(marker);
                }
                else if (_watcher is not null)
                {
                    AtomicFile.WriteText(marker, DateTimeOffset.UtcNow.ToString("O"), durable: false);
                }

                return restored;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"Guide chord reset state could not be saved: {ex.Message}");
                return false;
            }
        }
    }

    /// <summary>Mirrors the newest autosave when it is newer than the last reset and differs from the template.</summary>
    /// <remarks>Public for the watcher's debounce and the tests; idempotent.</remarks>
    public void Reconcile()
    {
        lock (_gate)
        {
            if (_watcher is null)
            {
                return;
            }

            ReconcileUnderGate();
        }
    }

    private bool StartUnderGate()
    {
        if (!Directory.Exists(_configsRoot))
        {
            // Steam creates the tree with the first layout it saves; a later target change or
            // setting change tries again.
            Log.Change("steam-chord-mirror", $"Guide chord mirror waiting: no layouts under '{_configsRoot}'.");
            return false;
        }

        try
        {
            _watcher = new FileSystemWatcher(_configsRoot, AutosavePattern)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size
            };
            _watcher.Changed += OnAutosaveChanged;
            _watcher.Created += OnAutosaveChanged;
            _watcher.Renamed += OnAutosaveChanged;
            _watcher.EnableRaisingEvents = true;
            // Steam's bootstrapper or a client update can put Valve's file back; mirror again then.
            _templateWatcher = new FileSystemWatcher(Path.GetDirectoryName(_template)!, TemplateFileName)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size
            };
            _templateWatcher.Changed += OnTemplateChanged;
            _templateWatcher.Created += OnTemplateChanged;
            _templateWatcher.Renamed += OnTemplateChanged;
            _templateWatcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Warn($"Guide chord mirror could not watch '{_configsRoot}': {ex.Message}");
            _templateWatcher?.Dispose();
            _templateWatcher = null;
            _watcher?.Dispose();
            _watcher = null;
            return false;
        }

        Log.Change("steam-chord-mirror", "Guide chord mirror active: Steam's chord template follows the autosave.");
        ReconcileUnderGate();
        return true;
    }

    private void StopUnderGate()
    {
        _debounce?.Dispose();
        _debounce = null;
        if (_watcher is null)
        {
            return;
        }

        _watcher.EnableRaisingEvents = false;
        _watcher.Dispose();
        _watcher = null;
        if (_templateWatcher is not null)
        {
            _templateWatcher.EnableRaisingEvents = false;
            _templateWatcher.Dispose();
            _templateWatcher = null;
        }
    }

    private void OnAutosaveChanged(object sender, FileSystemEventArgs e)
    {
        if (!e.FullPath.Contains($"{Path.DirectorySeparatorChar}{ChordAppId}{Path.DirectorySeparatorChar}",
                StringComparison.Ordinal))
        {
            return;
        }

        QueueReconcile();
    }

    private void OnTemplateChanged(object sender, FileSystemEventArgs e)
    {
        QueueReconcile();
    }

    private void QueueReconcile()
    {
        lock (_gate)
        {
            if (_watcher is null)
            {
                return;
            }

            _retries = 0;
            // Steam writes in more than one step; the copy waits for the last one.
            _debounce ??= new Timer(_ => Reconcile(), null, Timeout.Infinite, Timeout.Infinite);
            _debounce.Change(Debounce, Timeout.InfiniteTimeSpan);
        }
    }

    private void ReconcileUnderGate()
    {
        string? autosave = null;
        string? text = null;
        foreach (var candidate in AutosaveCandidates())
        {
            try
            {
                var read = File.ReadAllText(candidate, Encoding.UTF8);
                if (!IsChordLayout(read))
                {
                    continue;
                }

                autosave = candidate;
                text = read;
                break;
            }
            catch (IOException) when (_retries < 5 && _debounce is not null)
            {
                // Still being written. A few more looks, then the next write wins.
                _retries++;
                _debounce.Change(Debounce, Timeout.InfiniteTimeSpan);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"Guide chord autosave '{candidate}' could not be read: {ex.Message}");
            }
        }

        if (autosave is null || text is null)
        {
            RestoreIncompleteMirrorUnderGate();
            return;
        }

        var tokens = Tokenize(text);
        if (!IsNeptuneLayout(tokens))
        {
            Log.Change("steam-chord-mirror",
                "Guide chord autosave is incomplete. Keeping the last complete template.", LogLevel.Warn);
            RestoreIncompleteMirrorUnderGate();
            return;
        }

        // A reset after this autosave stands; the marker is cleared by the next newer autosave.
        var marker = _template + ResetMarkerSuffix;
        if (File.Exists(marker) && File.GetLastWriteTimeUtc(marker) >= File.GetLastWriteTimeUtc(autosave))
        {
            RestoreIncompleteMirrorUnderGate();
            return;
        }

        try
        {
            EnsureBackupUnderGate();
            var backup = _template + BackupSuffix;
            if (!File.Exists(backup))
            {
                return;
            }

            if (!IsValveTemplate(File.ReadAllText(backup, Encoding.UTF8)))
            {
                Log.Change("steam-chord-mirror",
                    "Valve's chord template backup is incomplete or mirrored. It was preserved for recovery.",
                    LogLevel.Warn);
                return;
            }

            // Steam's bootstrapper checks the package file's size on every start; see the remarks.
            var size = checked((int)new FileInfo(backup).Length);
            var mirror = FitToSize(tokens, size);
            var revision = Revision.Match(text) is { Success: true } match ? match.Groups[1].Value : "?";
            if (mirror is null)
            {
                // Shares the key of the mirrored line, so a mirror in between logs this again.
                Log.Change(
                    "steam-chord-mirror",
                    $"Guide chord layout (revision {revision}) does not fit Steam's {size}-byte template even " +
                    "without whitespace; not mirrored, or Steam would reinstall its package on every start.",
                    LogLevel.Warn);
                RestoreIncompleteMirrorUnderGate();
                return;
            }

            if (File.Exists(_template) && File.ReadAllText(_template, Encoding.UTF8) == mirror)
            {
                return;
            }

            AtomicFile.WriteText(_template, mirror, false);
            File.Delete(marker);
            Log.Change("steam-chord-mirror",
                $"Guide chord layout mirrored into Steam's template (revision {revision}).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Guide chord layout could not be mirrored: {ex.Message}");
        }
    }

    private void RestoreIncompleteMirrorUnderGate()
    {
        try
        {
            if (!File.Exists(_template)
                || !IsNeptuneLayout(Tokenize(File.ReadAllText(_template, Encoding.UTF8))))
            {
                RestoreUnderGate(forget: false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Guide chord template could not be checked: {ex.Message}");
        }
    }

    private void EnsureBackupUnderGate()
    {
        var backup = _template + BackupSuffix;
        if (!File.Exists(_template))
        {
            return;
        }

        var current = File.ReadAllText(_template, Encoding.UTF8);
        if (!IsValveTemplate(current))
        {
            // Keep the previous Valve backup if the current file is mirrored or incomplete.
            return;
        }

        if (File.Exists(backup)
            && string.Equals(File.ReadAllText(backup, Encoding.UTF8), current, StringComparison.Ordinal))
        {
            return;
        }

        CopyAtomically(_template, backup);
        Log.Change("steam-chord-mirror", $"Valve's chord template backed up as '{Path.GetFileName(backup)}'.");
    }

    private bool RestoreUnderGate(bool forget)
    {
        var backup = _template + BackupSuffix;
        if (!File.Exists(backup))
        {
            return false;
        }

        try
        {
            var current = File.Exists(_template) ? File.ReadAllText(_template, Encoding.UTF8) : null;
            if (current is not null && IsValveTemplate(current))
            {
                // Valve's file is already in place, from an update or an earlier restore.
            }
            else
            {
                var original = File.ReadAllText(backup, Encoding.UTF8);
                if (!IsValveTemplate(original))
                {
                    Log.Warn("Valve's chord template backup is incomplete or mirrored. It was preserved for recovery.");
                    return false;
                }

                CopyAtomically(backup, _template);
                Log.Change("steam-chord-mirror", "Valve's chord template restored.");
            }

            if (forget)
            {
                File.Delete(backup);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Valve's chord template could not be restored: {ex.Message}");
            return false;
        }
    }

    private static void CopyAtomically(string source, string destination)
    {
        AtomicFile.Write(destination, stream =>
        {
            using var input = File.OpenRead(source);
            input.CopyTo(stream);
            return true;
        }, durable: false);
    }

    /// <summary>
    ///     Rewrites a layout to exactly <paramref name="size" /> UTF-8 bytes: the indentation is
    ///     dropped first, then every separator between quoted tokens if that still does not fit, and
    ///     line breaks pad the rest. Comments are dropped either way.
    /// </summary>
    /// <param name="text">The VDF text.</param>
    /// <param name="size">The byte count Steam's package manifest records for the template.</param>
    /// <returns>The padded text, or null when the layout is incomplete or does not fit.</returns>
    internal static string? FitToSize(string text, int size)
    {
        var tokens = Tokenize(text);
        return IsCompleteLayout(tokens) ? FitToSize(tokens, size) : null;
    }

    private static string? FitToSize(List<(string Text, bool Quoted)> tokens, int size)
    {
        for (var level = 0; level < 2; level++)
        {
            var compact = Emit(tokens, level);
            var bytes = Encoding.UTF8.GetByteCount(compact);
            if (bytes > size)
            {
                continue;
            }

            StringBuilder padded = new(compact, size);
            padded.Append('\n', size - bytes);
            return padded.ToString();
        }

        return null;
    }

    private static bool IsCompleteLayout(List<(string Text, bool Quoted)> tokens)
    {
        if (tokens.Count < 3 || tokens[0].Text is "{" or "}" || tokens[1].Text != "{")
        {
            return false;
        }

        var depth = 1;
        var needsValue = false;
        for (var index = 2; index < tokens.Count; index++)
        {
            var (text, quoted) = tokens[index];
            switch (text)
            {
                case "{" when needsValue:
                    depth++;
                    needsValue = false;
                    break;
                case "}" when !needsValue:
                    if (--depth == 0)
                    {
                        return index == tokens.Count - 1;
                    }

                    break;
                case "{" or "}":
                    return false;
                default:
                    if (quoted && (text.Length < 2 || text[^1] != '"'))
                    {
                        return false;
                    }

                    needsValue = !needsValue;
                    break;
            }
        }

        return false;
    }

    private static bool IsNeptuneLayout(List<(string Text, bool Quoted)> tokens)
    {
        if (!IsCompleteLayout(tokens) || tokens[0].Text != "\"controller_mappings\"")
        {
            return false;
        }

        var neptune = false;
        var hasGroup = false;
        for (var index = 2; index + 2 < tokens.Count; index++)
        {
            neptune |= tokens[index].Text == "\"controller_type\""
                       && tokens[index + 1].Text == "\"controller_neptune\"";
            hasGroup |= tokens[index].Text == "\"group\"" && tokens[index + 1].Text == "{"
                         && tokens[index + 2].Text != "}";
        }

        return neptune && hasGroup;
    }

    private static bool IsValveTemplate(string text)
    {
        return !IsMirror(text) && IsNeptuneLayout(Tokenize(text));
    }

    private static List<(string Text, bool Quoted)> Tokenize(string text)
    {
        List<(string, bool)> tokens = [];
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                while (i < text.Length && text[i] != '\n')
                {
                    i++;
                }

                continue;
            }

            if (c is '{' or '}')
            {
                tokens.Add((c.ToString(), false));
                i++;
                continue;
            }

            if (c == '"')
            {
                var start = i;
                i++;
                while (i < text.Length && text[i] != '"')
                {
                    i += text[i] == '\\' ? 2 : 1;
                }

                i = Math.Min(i + 1, text.Length);
                tokens.Add((text[start..i], true));
                continue;
            }

            var wordStart = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] is not ('{' or '}' or '"'))
            {
                i++;
            }

            tokens.Add((text[wordStart..i], false));
        }

        return tokens;
    }

    private static string Emit(List<(string Text, bool Quoted)> tokens, int level)
    {
        StringBuilder builder = new();
        var previous = (Text: "", Quoted: false);
        var keyPending = false;
        foreach (var token in tokens)
        {
            if (builder.Length > 0)
            {
                builder.Append(Separator(previous, token, level, keyPending));
            }

            builder.Append(token.Text);
            var brace = token.Text is "{" or "}";
            keyPending = !brace && !keyPending;
            previous = token;
        }

        return builder.ToString();
    }

    private static string Separator((string Text, bool Quoted) previous, (string Text, bool Quoted) next, int level,
        bool keyPending)
    {
        // Level 0 keeps one pair per line with a tab between key and value; level 1 keeps a space
        // only where two unquoted tokens would otherwise merge.
        if (level == 1)
        {
            return !previous.Quoted && !next.Quoted && previous.Text is not ("{" or "}") &&
                   next.Text is not ("{" or "}")
                ? " "
                : "";
        }

        return keyPending && next.Text is not ("{" or "}") ? "\t" : "\n";
    }

    /// <summary>
    ///     Every layout Steam keeps for the chord pseudo-app, newest write first. Steam names the
    ///     autosave <c>controller_neptune.vdf</c> or, once it knows the pad, after the pad's vendor,
    ///     product and serial (<c>28de-1205-&lt;serial&gt;.vdf</c>), so the name cannot pick the file;
    ///     the content does.
    /// </summary>
    private List<string> AutosaveCandidates()
    {
        if (!Directory.Exists(_configsRoot))
        {
            return [];
        }

        try
        {
            return Directory.EnumerateDirectories(_configsRoot)
                .Select(account => Path.Combine(account, "config", ChordAppId.ToString()))
                .Where(Directory.Exists)
                .SelectMany(app => Directory.EnumerateFiles(app, AutosavePattern))
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Guide chord autosaves could not be listed: {ex.Message}");
            return [];
        }
    }

    /// <summary>Whether a file is a Steam Deck guide chord layout, as Steam writes it.</summary>
    /// <param name="text">The VDF text.</param>
    /// <returns>Whether the type and the chord progenitor are both present.</returns>
    internal static bool IsChordLayout(string text)
    {
        return NeptuneType.IsMatch(text) && ChordProgenitor.IsMatch(text);
    }

    /// <summary>Whether a template is one this mirror wrote: an autosave names its progenitor, Valve's file does not.</summary>
    /// <param name="text">The template text.</param>
    /// <returns>Whether the text came from an autosave.</returns>
    internal static bool IsMirror(string text)
    {
        return text.Contains("\"progenitor\"", StringComparison.Ordinal);
    }
}
