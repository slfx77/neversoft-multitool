using System.IO.Compression;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Checks the public compressed-browsing buffers, companion policy and owned file lifetime.</summary>
public sealed class PakCompressedBrowsingStreamingTests : IDisposable
{
    private readonly string _outputRoot;
    private readonly string _directory;

    /// <summary>Creates only a uniquely owned synthetic fixture subtree beneath ignored TestOutput.</summary>
    public PakCompressedBrowsingStreamingTests()
    {
        DirectoryInfo? repository = new(AppContext.BaseDirectory);
        while (repository != null && !File.Exists(Path.Combine(repository.FullName, "NeversoftMultitool.slnx")))
        {
            repository = repository.Parent;
        }
        if (repository == null)
        {
            throw new DirectoryNotFoundException("Cannot locate the NeversoftMultitool test checkout.");
        }
        _outputRoot = Path.Combine(repository.FullName, "TestOutput");
        _directory = Path.Combine(_outputRoot, "pak-browsing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    /// <summary>Resident and separate Deflate coordinates remain exact and owned after every original handle closes.</summary>
    /// <param name="separate">Whether decoded payloads reside in a separate PAB rather than the PAK.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeflateBrowsingReturnsIndependentCoordinatesAndClosesFiles(bool separate)
    {
        var token = TestContext.Current.CancellationToken;
        var payload = new byte[200_003];
        new Random(97).NextBytes(payload);
        byte[] second = [61, 62, 63, 64];
        byte[] raw;
        byte[]? companion;
        if (separate)
        {
            var pair = PakRetainedArchiveFixture.Pair(3, payload, second);
            raw = pair.Primary;
            companion = pair.Companion;
        }
        else
        {
            raw = PakRetainedArchiveFixture.Stored(true, true,
                ("assets/first.bin", PakRetainedArchiveFixture.QbType, 1, payload),
                ("assets/second.bin", PakRetainedArchiveFixture.QbType, 2, second));
            companion = null;
        }
        var path = Path.Combine(_directory, "fixture.pak.xen");
        var primaryEncoded = Deflate(raw);
        await File.WriteAllBytesAsync(path, primaryEncoded, token);
        var companionPath = PakArchive.GetPabPath(path);
        if (companion is not null)
        {
            await File.WriteAllBytesAsync(companionPath, Deflate(companion), token);
        }

        Assert.True(PakArchive.TryLoadCompressedForBrowsing(path, out var decoded, out var decodedCompanion));

        Assert.Equal(raw, decoded);
        Assert.Equal(companion, decodedCompanion);
        Assert.Equal(primaryEncoded, await File.ReadAllBytesAsync(path, token));
        using (var released = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            released.SetLength(0);
        }
        if (companion is not null)
        {
            using var releasedCompanion = File.Open(companionPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            releasedCompanion.SetLength(0);
        }
        Assert.Equal(raw, decoded);
        Assert.Equal(companion, decodedCompanion);
    }

    /// <summary>A raw table returns the disk-backed verdict without attempting to read a locked real companion.</summary>
    [Fact]
    public async Task RawTableReturnsFalseWithoutOpeningCompanion()
    {
        var token = TestContext.Current.CancellationToken;
        var payload = new byte[100_003];
        new Random(103).NextBytes(payload);
        var raw = PakRetainedArchiveFixture.Little(("assets/raw.bin", payload));
        var path = Path.Combine(_directory, "raw.pak.ps2");
        var companionPath = PakArchive.GetPabPath(path);
        await File.WriteAllBytesAsync(path, raw, token);
        await File.WriteAllBytesAsync(companionPath, new byte[64], token);
        using var lockedCompanion = File.Open(companionPath, FileMode.Open, FileAccess.Read, FileShare.None);

        Assert.False(PakArchive.TryLoadCompressedForBrowsing(path, out var decoded, out var companion));

        Assert.Empty(decoded);
        Assert.Null(companion);
        Assert.Equal(raw, await File.ReadAllBytesAsync(path, token));
        using var released = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(raw.Length, released.Length);
    }

    /// <summary>The public browsing route keeps the original headerless literal-LZSS fallback for both files.</summary>
    [Fact]
    public async Task LzssBrowsingReturnsExactOriginalCoordinates()
    {
        var token = TestContext.Current.CancellationToken;
        var pair = PakRetainedArchiveFixture.Pair(3, [11, 12, 13], [21, 22, 23, 24]);
        var path = Path.Combine(_directory, "lzss.pak.xen");
        var companionPath = PakArchive.GetPabPath(path);
        await File.WriteAllBytesAsync(path, LiteralLzss(pair.Primary), token);
        await File.WriteAllBytesAsync(companionPath, LiteralLzss(pair.Companion!), token);

        Assert.True(PakArchive.TryLoadCompressedForBrowsing(path, out var decoded, out var companion));

        Assert.Equal(pair.Primary, decoded);
        Assert.Equal(pair.Companion, companion);
        using var primaryReleased = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var companionReleased = File.Open(companionPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True(primaryReleased.Length > 0);
        Assert.True(companionReleased.Length > 32);
    }

    /// <summary>A malformed selected companion preserves its exact failure message and closes both owned files.</summary>
    [Fact]
    public async Task FailedCompanionKeepsMessageAndReleasesOwnedInputs()
    {
        var token = TestContext.Current.CancellationToken;
        var pair = PakRetainedArchiveFixture.Pair(3, [11, 12, 13], [21, 22, 23, 24]);
        var path = Path.Combine(_directory, "invalid.pak.xen");
        var companionPath = PakArchive.GetPabPath(path);
        var malformed = new byte[64];
        malformed[0] = 0x07;
        await File.WriteAllBytesAsync(path, Deflate(pair.Primary), token);
        await File.WriteAllBytesAsync(companionPath, malformed, token);
        byte[] decoded = [];

        var error = Assert.Throws<InvalidDataException>(() =>
            PakArchive.TryLoadCompressedForBrowsing(path, out decoded, out _));

        Assert.Equal("PAK companion .pab did not inflate with the archive's deflate wrapper.", error.Message);
        Assert.Equal(pair.Primary, decoded);
        Assert.Equal(malformed, await File.ReadAllBytesAsync(companionPath, token));
        using var primaryReleased = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var companionReleased = File.Open(companionPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True(primaryReleased.Length > 0);
        Assert.Equal(64, companionReleased.Length);
    }

    /// <summary>Permissive encoded tails remain accepted on the primary and companion without becoming decoded coordinates.</summary>
    [Fact]
    public async Task ToleratedDeflateTailsKeepExactBrowsingArrays()
    {
        var token = TestContext.Current.CancellationToken;
        var pair = PakRetainedArchiveFixture.Pair(3, [11, 12, 13], [21, 22, 23, 24]);
        var path = Path.Combine(_directory, "tails.pak.xen");
        var companionPath = PakArchive.GetPabPath(path);
        var primaryEncoded = WithTail(Deflate(pair.Primary));
        var companionEncoded = WithTail(Deflate(pair.Companion!));
        await File.WriteAllBytesAsync(path, primaryEncoded, token);
        await File.WriteAllBytesAsync(companionPath, companionEncoded, token);

        Assert.True(PakArchive.TryLoadCompressedForBrowsing(path, out var decoded, out var companion));

        Assert.Equal(pair.Primary, decoded);
        Assert.Equal(pair.Companion, companion);
        Assert.Equal(primaryEncoded, await File.ReadAllBytesAsync(path, token));
        Assert.Equal(companionEncoded, await File.ReadAllBytesAsync(companionPath, token));
        using var primaryReleased = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var companionReleased = File.Open(companionPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(primaryEncoded.Length, primaryReleased.Length);
        Assert.Equal(companionEncoded.Length, companionReleased.Length);
    }

    /// <summary>Writes an independent headerless Deflate wrapper using the platform codec.</summary>
    /// <param name="decoded">The exact raw coordinate bytes.</param>
    /// <returns>The complete encoded wrapper.</returns>
    private static byte[] Deflate(byte[] decoded)
    {
        using var output = new MemoryStream();
        using (var compressor = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            compressor.Write(decoded);
        }
        return output.ToArray();
    }

    /// <summary>Authors only literal groups in the existing headerless Okumura stream grammar.</summary>
    /// <param name="decoded">The exact bytes to present as literal groups.</param>
    /// <returns>A complete independently encoded LZSS stream.</returns>
    private static byte[] LiteralLzss(byte[] decoded)
    {
        using var output = new MemoryStream();
        for (var offset = 0; offset < decoded.Length; offset += 8)
        {
            var count = Math.Min(8, decoded.Length - offset);
            output.WriteByte((byte)((1 << count) - 1));
            output.Write(decoded, offset, count);
        }
        return output.ToArray();
    }

    /// <summary>Adds a bounded zero-filled unused encoded tail without modifying the wrapper bytes.</summary>
    /// <param name="encoded">The complete valid Deflate stream.</param>
    /// <returns>An independent encoded carrier with a 100 KB tail.</returns>
    private static byte[] WithTail(byte[] encoded)
    {
        var result = new byte[encoded.Length + 100_000];
        encoded.CopyTo(result, 0);
        return result;
    }

    /// <summary>Removes only this test's path-checked synthetic fixture directory.</summary>
    public void Dispose() => TestDirectoryCleanup.Delete(_directory, _outputRoot, "pak-browsing-");
}
