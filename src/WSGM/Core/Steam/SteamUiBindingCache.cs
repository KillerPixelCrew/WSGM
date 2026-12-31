using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using SteamUiToolkit;

namespace WSGM.Core;

/// <summary>Keeps the bindings WSGM found in the installed Steam's UI, so they are read once per Steam update.</summary>
/// <remarks>
///     One plan, for the client last used. The file is a cache: the bridge checks a plan against the chunks
///     Steam loaded, so a missing, damaged or outdated file only costs a second or two at the next start.
/// </remarks>
internal sealed class SteamUiBindingCache : ISteamUiEsmPlanStore
{
    private readonly Lock _gate = new();
    private readonly string _path;
    private Entry? _entry;
    private bool _read;

    /// <summary>Creates the cache over one file.</summary>
    /// <param name="path">The file; it is read on first use and written after a Steam update.</param>
    internal SteamUiBindingCache(string path)
    {
        _path = path;
    }

    /// <summary>The per-user cache file.</summary>
    /// <param name="context">The owner's explicit user data context.</param>
    /// <returns>The path; nothing is created.</returns>
    internal static string DefaultPath(UserDataContext context)
    {
        return Path.Combine(context.Root, "steam-ui-bindings.json");
    }

    /// <inheritdoc />
    public string? Load(string key)
    {
        lock (_gate)
        {
            if (!_read)
            {
                _read = true;
                _entry = Read();
            }

            return _entry is { } entry && string.Equals(entry.Key, key, StringComparison.Ordinal) ? entry.Plan : null;
        }
    }

    /// <inheritdoc />
    public void Save(string key, string plan)
    {
        lock (_gate)
        {
            _read = true;
            _entry = new Entry(key, plan);
            try
            {
                using MemoryStream content = new();
                using (Utf8JsonWriter writer = new(content))
                {
                    writer.WriteStartObject();
                    writer.WriteString("key", key);
                    writer.WriteString("plan", plan);
                    writer.WriteEndObject();
                }

                AtomicFile.WriteText(_path, System.Text.Encoding.UTF8.GetString(content.ToArray()), false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"The Steam UI bindings could not be saved and will be read again next time: {ex.Message}");
            }
        }
    }

    private Entry? Read()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return null;
            }

            using var document = JsonDocument.Parse(File.ReadAllText(_path));
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object
                   && root.TryGetProperty("key", out var key) && key.ValueKind == JsonValueKind.String
                   && root.TryGetProperty("plan", out var plan) && plan.ValueKind == JsonValueKind.String
                ? new Entry(key.GetString()!, plan.GetString()!)
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Info($"The saved Steam UI bindings could not be read and will be found again: {ex.Message}");
            return null;
        }
    }

    private sealed record Entry(string Key, string Plan);
}
