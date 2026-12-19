using System.IO.Compression;
using System.Security.Cryptography;
using SharpCompress.Common;
using SharpCompress.Writers;
using SharpCompress.Writers.SevenZip;
using WSGM.Core;
using WSGM.Testing;
using WSGM.Tests.Fakes;

namespace WSGM.Tests.Core;

public sealed class EmulatorPackagesTests
{
    [Fact]
    public void Extract_AllowsRetroArchLzma2Dictionary()
    {
        // A single-file 7z archive with the same 256 MiB dictionary property as RetroArch's all-cores build.
        const string archive = "N3q8ryccAAQYu6Z0HgAAAAAAAABiAAAAAAAAAKoR8YMBABlyZXRyb2FyY2ggZGljdGlvbmFyeSBjaGVjawABBAYAAQkeAAcLAQABISEBIAwaAAgKAbETnJEAAAUBGQwAAAAAAAAAAAAAAAARFwBzAGEAbQBwAGwAZQAuAHQAeAB0AAAAGQQAAAAAFAoBANXzDPMwht0BFQYBACAAAAAAAA==";
        using var temporary = new TemporaryDirectory();
        using var stream = new MemoryStream(Convert.FromBase64String(archive));
        var destination = temporary.GetPath("program");
        PackageArchive.Extract(stream, destination, CancellationToken.None);
        Assert.Equal("retroarch dictionary check", File.ReadAllText(Path.Combine(destination, "sample.txt")));
    }

    [Fact]
    public void Extract_SevenZipCopiesEverySequentialEntry()
    {
        using var temporary = new TemporaryDirectory();
        var archivePath = temporary.GetPath("package.7z");
        using (var output = File.Create(archivePath))
        using (var writer = WriterFactory.OpenWriter(output, ArchiveType.SevenZip,
                   new SevenZipWriterOptions(CompressionType.LZMA2)))
        {
            using var first = new MemoryStream("first entry"u8.ToArray());
            using var second = new MemoryStream("second entry"u8.ToArray());
            writer.Write("nested/first.txt", first, DateTime.UtcNow);
            writer.Write("nested/second.txt", second, DateTime.UtcNow);
        }

        var destination = temporary.GetPath("program");
        PackageArchive.Extract(archivePath, destination, CancellationToken.None);

        Assert.Equal("first entry", File.ReadAllText(Path.Combine(destination, "nested", "first.txt")));
        Assert.Equal("second entry", File.ReadAllText(Path.Combine(destination, "nested", "second.txt")));
    }

    [Fact]
    public void Extract_AllowsNormalizedPathsAndDuplicateEntriesButRejectsEscape()
    {
        using var temporary = new TemporaryDirectory();
        var archivePath = temporary.GetPath("package.zip");
        using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        {
            using (var first = new StreamWriter(archive.CreateEntry("./emulator.txt").Open()))
            {
                first.Write("first");
            }

            using (var second = new StreamWriter(archive.CreateEntry("emulator.txt").Open()))
            {
                second.Write("second");
            }
        }

        var output = temporary.GetPath("program");
        PackageArchive.Extract(archivePath, output, CancellationToken.None);
        Assert.Equal("second", File.ReadAllText(Path.Combine(output, "emulator.txt")));

        var escaping = temporary.GetPath("escaping.zip");
        using (var archive = ZipFile.Open(escaping, ZipArchiveMode.Create))
        {
            using var entry = new StreamWriter(archive.CreateEntry("../outside.txt").Open());
            entry.Write("outside");
        }

        Assert.Throws<InvalidDataException>(() => PackageArchive.Extract(escaping, output, CancellationToken.None));
        Assert.False(File.Exists(temporary.GetPath("outside.txt")));
    }

    [Fact]
    public async Task RestoreArchive_UsesRetainedAssetNameWithoutFetchingMovingNightlyUrl()
    {
        using var temporary = new TemporaryDirectory();
        var cache = temporary.GetPath("packages");
        Directory.CreateDirectory(cache);
        var name = "RetroArch.7z";
        var bytes = "original installed package"u8.ToArray();
        File.WriteAllBytes(Path.Combine(cache, name), bytes);
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var installation = new EmulatorInstallation
        {
            PackageName = name, PackageCachePath = cache,
            PackageHashes = new Dictionary<string, string> { [name] = hash }
        };
        using var network = new DownloadClient(null);
        var packages = new EmulatorPackages(network);
        var destination = temporary.GetPath("repaired.7z");

        Assert.Equal(hash, await packages.RestoreArchiveAsync(installation, installation.PackageName, destination,
            "https://invalid.example/pruned-nightly-RetroArch.7z", "", CancellationToken.None));
        Assert.Equal(bytes, File.ReadAllBytes(destination));
    }

    [Fact]
    public async Task ACoreRebuiltBeforeItsChecksumIsPublishedKeepsTheVerifiedPreviousBuild()
    {
        using var temporary = new TemporaryDirectory();
        var previousDll = Write(temporary.GetPath("previous/cores/a_libretro.dll"), "previous build");
        var previous = new EmulatorCore
        {
            Id = "a_libretro", Name = "A", Path = previousDll,
            Sha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(previousDll)))
        };
        using var client = new DownloadClient(new StubHttpMessageHandler(request => Buildbot(request.RequestUri!)));
        var packages = new EmulatorPackages(client);
        var program = temporary.GetPath("program");
        Directory.CreateDirectory(temporary.GetPath("downloads"));
        Directory.CreateDirectory(temporary.GetPath("downloads-fresh"));

        // The buildbot lists yesterday's CRC32 for a core it rebuilt today.
        var cores = await packages.InstallCoresAsync("https://bot.example/cores/", "https://bot.example/assets/",
            program, temporary.GetPath("downloads"), temporary.GetPath("data"), _ => { }, CancellationToken.None,
            [previous]);

        var kept = Assert.Single(cores);
        Assert.Equal(Path.Combine(program, "cores", "a_libretro.dll"), kept.Path);
        Assert.Equal("previous build", File.ReadAllText(kept.Path));
        Assert.Equal(previous.Sha256, kept.Sha256);

        var first = await Assert.ThrowsAsync<InvalidDataException>(() => packages.InstallCoresAsync(
            "https://bot.example/cores/", "https://bot.example/assets/", temporary.GetPath("fresh"),
            temporary.GetPath("downloads-fresh"), temporary.GetPath("data"), _ => { }, CancellationToken.None));
        Assert.Contains("has not published its checksum yet", first.Message);
    }

    private static HttpResponseMessage Buildbot(Uri uri)
    {
        var path = uri.AbsolutePath;
        var body = path switch
        {
            "/cores/.index" => "a_libretro.dll.zip"u8.ToArray(),
            "/cores/.index-extended" => "2026-12-18 deadbeef a_libretro.dll.zip"u8.ToArray(),
            "/cores/a_libretro.dll.zip" => Zip("a_libretro.dll", "rebuilt today"),
            _ when path.StartsWith("/assets/", StringComparison.Ordinal) => Zip("a_libretro.info",
                "display_name = \"A\""),
            _ => null
        };
        return body is null
            ? new HttpResponseMessage(System.Net.HttpStatusCode.NotFound)
            : new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
    }

    private static byte[] Zip(string name, string contents)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        {
            using var entry = new StreamWriter(archive.CreateEntry(name).Open());
            entry.Write(contents);
        }

        return buffer.ToArray();
    }

    private static string Write(string path, string contents)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
        return path;
    }
}
