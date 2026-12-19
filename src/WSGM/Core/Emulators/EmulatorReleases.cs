using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace WSGM.Core;

/// <summary>Release discovery has no installer scripts, shims or emulator-specific launch policy.</summary>
internal sealed class EmulatorReleases(DownloadClient client)
{
    private readonly HostedReleases _hosted = new(client);

    public async Task<EmulatorRelease> FindAsync(EmulatorPackageDefinition definition, string channel,
        string architecture, CancellationToken cancellationToken)
    {
        if (!definition.Architectures.Contains(architecture, StringComparer.Ordinal))
        {
            throw new InvalidOperationException(definition.Name + " has no supported " + architecture + " package.");
        }

        if (!definition.Sources.TryGetValue(channel, out var source))
        {
            throw new InvalidOperationException("Choose a supported release channel for " + definition.Name + ".");
        }

        if (HostedReleases.Providers.Contains(source.Provider))
        {
            var hosted = await _hosted.FindAsync(Hosted(source, channel), architecture, cancellationToken)
                .ConfigureAwait(false);
            return new EmulatorRelease(hosted.Version, hosted.Id, hosted.NotesUrl, hosted.Provider, hosted.Asset);
        }

        return source.Provider switch
        {
            "Scoop" => await ScoopAsync(source, architecture, cancellationToken).ConfigureAwait(false),
            "Buildbot" => await BuildbotAsync(source, architecture, cancellationToken).ConfigureAwait(false),
            "Dolphin" => await DolphinAsync(source, architecture, cancellationToken).ConfigureAwait(false),
            "WebPage" => await EmulatorWebReleases.FindAsync(client, source, architecture, cancellationToken)
                .ConfigureAwait(false),
            "EsDe" => await EsDeAsync(source, cancellationToken).ConfigureAwait(false),
            _ => throw new InvalidDataException("Unsupported emulator release provider: " + source.Provider)
        };
    }

    /// <summary>
    ///     Reads ES-DE's published release feed: the stable release's package named by the source, its URL on ES-DE's
    ///     own package host and the MD5 the feed publishes, which is the only digest ES-DE supplies.
    /// </summary>
    private async Task<EmulatorRelease> EsDeAsync(EmulatorSource source, CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(await client.TextAsync(DownloadClient.Https(source.BaseUrl).AbsoluteUri,
            cancellationToken).ConfigureAwait(false));
        return EsDeRelease(document.RootElement, source.PackageName);
    }

    /// <summary>Selects the named package of the stable release in ES-DE's feed.</summary>
    /// <param name="root">The feed's root object.</param>
    /// <param name="packageName">The package's name in the feed, such as <c>WindowsPortable</c>.</param>
    /// <returns>The release, verified against the feed's MD5 when downloaded.</returns>
    internal static EmulatorRelease EsDeRelease(JsonElement root, string packageName)
    {
        if (!root.TryGetProperty("stable", out var stable) || stable.ValueKind != JsonValueKind.Object
            || !stable.TryGetProperty("packages", out var packages) || packages.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("ES-DE's release feed has no stable release.");
        }

        var version = JsonRead.StringOrNumber(stable, "version");
        var matches = packages.EnumerateArray()
            .Where(package => JsonRead.StringOrNumber(package, "name") == packageName).ToArray();
        if (version.Length == 0 || matches.Length != 1)
        {
            throw new InvalidDataException("ES-DE's release feed does not list one " + packageName + " package.");
        }

        var url = JsonRead.StringOrNumber(matches[0], "url");
        var name = JsonRead.StringOrNumber(matches[0], "filename");
        var md5 = JsonRead.StringOrNumber(matches[0], "md5");
        var uri = DownloadClient.Https(url);
        if (!uri.Host.Equals("packages.es-de.org", StringComparison.OrdinalIgnoreCase)
            || name != Uri.UnescapeDataString(Path.GetFileName(uri.AbsolutePath)))
        {
            throw new InvalidDataException("ES-DE's release feed names a package outside ES-DE's package host.");
        }

        if (!Regex.IsMatch(md5, "^[a-fA-F0-9]{32}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
        {
            throw new InvalidDataException("ES-DE's release feed publishes no MD5 for " + name + ".");
        }

        return new EmulatorRelease(version, version + ":" + md5.ToLowerInvariant(),
            "https://gitlab.com/es-de/emulationstation-de/-/blob/master/CHANGELOG.md", "EsDe",
            new ReleaseAsset(name, uri.AbsoluteUri, Md5: md5.ToLowerInvariant()));
    }

    private static HostedReleaseSource Hosted(EmulatorSource source, string channel)
    {
        return new HostedReleaseSource
        {
            Provider = source.Provider,
            BaseUrl = source.BaseUrl,
            Repository = source.Repository,
            Repositories = source.Repositories,
            AssetPattern = source.AssetPattern,
            AssetArchitectureNames = source.AssetArchitectureNames,
            AssetVariants = source.AssetVariants,
            Channel = channel,
            BodyAssets = source.BodyAssets,
            ChecksumFile = source.ChecksumFile
        };
    }

    private async Task<EmulatorRelease> ScoopAsync(EmulatorSource source, string architecture,
        CancellationToken cancellationToken)
    {
        var manifestUrl = new Uri(DownloadClient.DirectoryUri(source.BaseUrl), source.Manifest).AbsoluteUri;
        using var document = JsonDocument.Parse(await client.TextAsync(manifestUrl, cancellationToken)
            .ConfigureAwait(false));
        var root = document.RootElement;
        var version = JsonRead.StringOrNumber(root, "version");
        var package = root;
        if (root.TryGetProperty("architecture", out var architectures))
        {
            if (!architectures.TryGetProperty(architecture == "x64" ? "64bit" : "arm64", out package))
            {
                throw new InvalidDataException("The Scoop manifest has no matching architecture.");
            }
        }

        var url = JsonRead.StringOrNumber(package, "url");
        var hash = JsonRead.StringOrNumber(package, "hash");
        if (url.Length == 0)
        {
            url = JsonRead.StringOrNumber(root, "url");
        }

        if (hash.Length == 0)
        {
            hash = JsonRead.StringOrNumber(root, "hash");
        }

        if (!Regex.IsMatch(hash, "^[a-fA-F0-9]{64}$"))
        {
            throw new InvalidDataException("A matching SHA-256 is required for the Scoop package.");
        }

        var uri = DownloadClient.Https(url);
        var name = Uri.UnescapeDataString(Path.GetFileName(uri.AbsolutePath));
        hash = await RollingGitHubDigestAsync(uri, name, cancellationToken).ConfigureAwait(false) ?? hash;
        var notes = JsonRead.StringOrNumber(root, "homepage");
        var extract = JsonRead.StringOrNumber(package, "extract_dir");
        if (extract.Length == 0)
        {
            extract = JsonRead.StringOrNumber(root, "extract_dir");
        }

        return new EmulatorRelease(version, version + ":" + hash.ToLowerInvariant(), notes, "Scoop",
            new ReleaseAsset(name, url, hash), extract);
    }

    /// <summary>
    ///     The SHA-256 GitHub publishes for a Scoop package served from a rolling GitHub release tag, or null when
    ///     the package is not one.
    /// </summary>
    /// <param name="uri">The package URL from the Scoop manifest.</param>
    /// <param name="name">The package file name.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>GitHub's digest for that exact asset, or null.</returns>
    /// <remarks>
    ///     DuckStation re-uploads its files under the fixed <c>latest</c> and <c>preview</c> tags. Scoop
    ///     refreshes its manifest hours later, so between the two every update failed its SHA-256 check
    ///     (2026-12-19: preview rebuilt at 10:47, manifest still on the previous hash). GitHub's own
    ///     digest describes the file it serves at that URL, the same trust the GitHub provider uses. A
    ///     versioned tag keeps the manifest's hash.
    /// </remarks>
    private async Task<string?> RollingGitHubDigestAsync(Uri uri, string name, CancellationToken cancellationToken)
    {
        var match = Regex.Match(uri.AbsoluteUri,
            "^https://github[.]com/([^/]+)/([^/]+)/releases/download/(latest|preview|nightly|continuous)/[^/]+$",
            RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        if (!match.Success)
        {
            return null;
        }

        var endpoint = "https://api.github.com/repos/" + match.Groups[1].Value + "/" + match.Groups[2].Value
                       + "/releases/tags/" + match.Groups[3].Value;
        using var document = JsonDocument.Parse(await client.TextAsync(endpoint, cancellationToken)
            .ConfigureAwait(false));
        if (!document.RootElement.TryGetProperty("assets", out var assets) ||
            assets.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var asset in assets.EnumerateArray())
        {
            var digest = JsonRead.StringOrNumber(asset, "digest");
            if (JsonRead.StringOrNumber(asset, "name") == name &&
                digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) &&
                Regex.IsMatch(digest[7..], "^[a-fA-F0-9]{64}$"))
            {
                return digest[7..].ToLowerInvariant();
            }
        }

        return null;
    }

    private async Task<EmulatorRelease> BuildbotAsync(EmulatorSource source, string architecture,
        CancellationToken cancellationToken)
    {
        var root = DownloadClient.DirectoryUri(source.BaseUrl);
        if (!source.PlatformNames.TryGetValue(architecture, out var platform))
        {
            throw new InvalidOperationException("The supported Windows Buildbot catalogue is x64.");
        }

        string version;
        string packageUrl;
        if (source.Repository == "stable")
        {
            var text = await client.TextAsync(new Uri(root, "stable/").AbsoluteUri, cancellationToken)
                .ConfigureAwait(false);
            var versions = Regex.Matches(text, "href=\"(?:[^\"]*/)?([0-9]+[.][0-9]+[.][0-9]+)/\"",
                    RegexOptions.CultureInvariant,
                    TimeSpan.FromSeconds(1)).Select(match => match.Groups[1].Value)
                .Distinct().Select(value => (Value: value, Version: Version.Parse(value)))
                .OrderByDescending(item => item.Version).ToArray();
            if (versions.Length == 0)
            {
                throw new InvalidDataException("Libretro did not publish a discoverable stable version.");
            }

            version = versions[0].Value;
            packageUrl = new Uri(root, $"stable/{version}/windows/{platform}/{source.PackageName}").AbsoluteUri;
        }
        else
        {
            var text = await client.TextAsync(new Uri(root, $"nightly/windows/{platform}/").AbsoluteUri,
                cancellationToken).ConfigureAwait(false);
            var names = Regex.Matches(text, "href=\"([^\"]+)\"", RegexOptions.CultureInvariant,
                    TimeSpan.FromSeconds(1)).Select(match => match.Groups[1].Value)
                .Select(name => Path.GetFileName(name))
                .Where(name => Regex.IsMatch(name, source.PackagePattern, RegexOptions.CultureInvariant))
                .OrderByDescending(name => name, StringComparer.Ordinal).ToArray();
            if (names.Length == 0)
            {
                throw new InvalidDataException("Libretro did not publish an immutable date-named nightly frontend.");
            }

            version = names[0];
            packageUrl = new Uri(root, $"nightly/windows/{platform}/{names[0]}").AbsoluteUri;
        }

        var coreRoot = new Uri(root, source.CorePath.Replace("{platform}", platform, StringComparison.Ordinal))
            .AbsoluteUri;
        return new EmulatorRelease(version, source.Repository + ":" + version, root.AbsoluteUri, "Buildbot",
            new ReleaseAsset(source.PackageName, packageUrl), CoreIndexUrl: coreRoot,
            CoreAssetsUrl: new Uri(root, source.AssetPath).AbsoluteUri);
    }

    private async Task<EmulatorRelease> DolphinAsync(EmulatorSource source, string architecture,
        CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(await client.TextAsync(new Uri(
            DownloadClient.DirectoryUri(source.BaseUrl),
            "update/latest/" + source.Repository).AbsoluteUri, cancellationToken).ConfigureAwait(false));
        var root = document.RootElement;
        var system = architecture == "x64" ? "Windows x64" : "Windows arm64";
        var artifacts = root.GetProperty("artifacts").EnumerateArray()
            .Where(asset => JsonRead.StringOrNumber(asset, "system") == system).ToArray();
        if (artifacts.Length != 1)
        {
            throw new InvalidDataException("Dolphin did not publish one matching Windows package.");
        }

        var url = JsonRead.StringOrNumber(artifacts[0], "url");
        var version = JsonRead.StringOrNumber(root, "shortrev");
        if (version.Length == 0)
        {
            version = JsonRead.StringOrNumber(root, "version");
        }

        return new EmulatorRelease(version, source.Repository + ":" + JsonRead.StringOrNumber(root, "hash"),
            new Uri(DownloadClient.Https(source.BaseUrl), "download/").AbsoluteUri, "Dolphin",
            new ReleaseAsset(Path.GetFileName(DownloadClient.Https(url).AbsolutePath), url));
    }
}
