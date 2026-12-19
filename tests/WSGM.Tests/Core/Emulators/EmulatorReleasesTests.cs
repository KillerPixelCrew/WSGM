using System.Net;
using System.Text;
using WSGM.Core;
using WSGM.Tests.Fakes;

namespace WSGM.Tests.Core;

public sealed class EmulatorReleasesTests
{
    private const string StaleHash = "39ad9286104d05bc82097fef4b9742190f90c2b3eef184657347f99afda09273";
    private const string ServedHash = "359e0eb8110210e2d9da3d52b571bc29032a1a9105af665ff467205107159b54";

    [Fact]
    public async Task AScoopPackageOnARollingGitHubTagUsesTheDigestGitHubPublishesForTheServedFile()
    {
        var release = await Find("https://github.com/stenzek/duckstation/releases/download/preview/ds-x64.zip");

        // Scoop still lists the previous build's hash after the tag was rebuilt (2026-12-19).
        Assert.Equal(ServedHash, release.Asset.Sha256);
        Assert.Equal("20261218-gbb256f2:" + ServedHash, release.Id);
    }

    [Fact]
    public async Task AScoopPackageOnAVersionedTagKeepsTheManifestHash()
    {
        var release = await Find("https://github.com/stenzek/duckstation/releases/download/v0.1/ds-x64.zip");

        Assert.Equal(StaleHash, release.Asset.Sha256);
    }

    private static async Task<EmulatorRelease> Find(string packageUrl)
    {
        var manifest = """{"version":"20261218-gbb256f2","architecture":{"64bit":{"url":"PACKAGE","hash":"STALE"}}}"""
            .Replace("PACKAGE", packageUrl, StringComparison.Ordinal).Replace("STALE", StaleHash, StringComparison.Ordinal);
        var tag = """{"tag_name":"preview","assets":[{"name":"ds-x64.zip","digest":"sha256:SERVED"},{"name":"ds-arm64.zip","digest":"sha256:STALE"}]}"""
            .Replace("SERVED", ServedHash, StringComparison.Ordinal).Replace("STALE", StaleHash, StringComparison.Ordinal);
        using var client = new DownloadClient(new StubHttpMessageHandler(request =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            var body = url.EndsWith("/duckstation-preview.json", StringComparison.Ordinal) ? manifest
                : url == "https://api.github.com/repos/stenzek/duckstation/releases/tags/preview" ? tag
                : null;
            return body is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json")
                };
        }));
        var definition = new EmulatorPackageDefinition
        {
            Id = "duckstation", Name = "DuckStation", Architectures = ["x64"],
            Sources = new Dictionary<string, EmulatorSource>
            {
                ["preview"] = new()
                {
                    Provider = "Scoop", BaseUrl = "https://raw.githubusercontent.com/ScoopInstaller/Games/master/bucket/",
                    Manifest = "duckstation-preview.json"
                }
            }
        };

        return await new EmulatorReleases(client).FindAsync(definition, "preview", "x64", CancellationToken.None);
    }
}
