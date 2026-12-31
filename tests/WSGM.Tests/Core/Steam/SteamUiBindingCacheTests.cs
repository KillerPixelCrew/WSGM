using WSGM.Core;

namespace WSGM.Tests.Core;

public sealed class SteamUiBindingCacheTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("wsgm-steam-bindings-").FullName;

    private string File => Path.Combine(_root, "steam-ui-bindings.json");

    public void Dispose()
    {
        Directory.Delete(_root, true);
    }

    [Fact]
    public void APlanSurvivesARestartAndAnswersOnlyItsOwnSteamBuild()
    {
        new SteamUiBindingCache(File).Save("deriver|/library.js?contenthash=a", """{"chunks":[]}""");

        var next = new SteamUiBindingCache(File);

        Assert.Equal("""{"chunks":[]}""", next.Load("deriver|/library.js?contenthash=a"));
        Assert.Null(next.Load("deriver|/library.js?contenthash=b"));
        next.Save("deriver|/library.js?contenthash=b", "{}");
        Assert.Equal("{}", new SteamUiBindingCache(File).Load("deriver|/library.js?contenthash=b"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"key":1,"plan":"{}"}""")]
    public void ADamagedFileIsAnEmptyCache(string content)
    {
        System.IO.File.WriteAllText(File, content);

        Assert.Null(new SteamUiBindingCache(File).Load("key"));
    }

    [Fact]
    public void AnUnwritableFileStillAnswersForThisSession()
    {
        Directory.CreateDirectory(File);
        var cache = new SteamUiBindingCache(File);

        cache.Save("key", "{}");

        Assert.Equal("{}", cache.Load("key"));
    }
}
