using NeversoftMultitool.Core.Formats.Archives;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Exercises BON1's borrowed PVR extraction through published PNG pixels and per-entry outcomes.</summary>
public sealed class BonSharedPngTests : IDisposable
{
    private readonly string _outputRoot;
    private readonly string _directory;

    /// <summary>Creates only this test's bounded synthetic directory beneath the checkout's TestOutput folder.</summary>
    public BonSharedPngTests()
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
        _directory = Path.Combine(_outputRoot, "bon-shared-png-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    /// <summary>Duplicate names publish in source order while every callback can still use the borrowed input.</summary>
    [Fact]
    public void BorrowedBon1WritesIndependentPixelsAndKeepsSourceOpenThroughCallbacks()
    {
        var bytes = BonSharedPngFixture.VersionOne(
            ("author/first/shared.pvr", BonSharedPngFixture.Rgb565Rectangle(0xF800, 0x07E0, 0x001F, 0xFFFF)),
            ("author/second/shared.pvr", BonSharedPngFixture.Rgb565Rectangle(0x0000, 0x07FF, 0xF81F, 0x2204)));
        using var source = new SingleInputArchiveReadProbe(bytes);
        source.Position = source.Length;
        var namingPath = Path.Combine(_directory, "never-created", "fixture.bon");
        var destination = Output("shared");
        var progress = new List<(int Current, int Total)>();

        BonArchive.ExtractFiles(source, namingPath, _directory, (current, total) =>
        {
            progress.Add((current, total));
            Assert.True(source.CanRead);
            Assert.False(source.WasDisposed);
            Assert.Equal(bytes, source.ToArray());
            if (current == 1)
            {
                AssertPixels(destination,
                    new Rgba32(255, 0, 0, 255), new Rgba32(0, 255, 0, 255),
                    new Rgba32(0, 0, 255, 255), new Rgba32(255, 255, 255, 255));
            }
            else
            {
                AssertPixels(destination,
                    new Rgba32(0, 0, 0, 255), new Rgba32(0, 255, 255, 255),
                    new Rgba32(255, 0, 255, 255), new Rgba32(33, 65, 33, 255));
            }
        }, TestContext.Current.CancellationToken);

        Assert.Collection(progress,
            entry => Assert.Equal((1, 2), entry),
            entry => Assert.Equal((2, 2), entry));
        Assert.False(File.Exists(namingPath));
        Assert.False(source.WasDisposed);
        AssertOnlyFiles(destination);
    }

    /// <summary>An unsupported PVR is still processed, leaves its existing destination alone, and does not stop later textures.</summary>
    [Fact]
    public void UnsupportedBon1TextureIsCountedWithoutReplacingDestination()
    {
        byte[] sentinel = [91, 92, 93, 94];
        var destination = Output("unsupported");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.WriteAllBytes(destination, sentinel);
        var unsupported = BonSharedPngFixture.Rgb565Rectangle(0xF800, 0x07E0, 0x001F, 0xFFFF);
        unsupported[9] = 5; // A structurally complete PVRT with an unsupported texture layout.
        var bytes = BonSharedPngFixture.VersionOne(
            ("unsupported.pvr", unsupported),
            ("valid.pvr", BonSharedPngFixture.Rgb565Rectangle(0xF800, 0x07E0, 0x001F, 0xFFFF)));
        using var source = new SingleInputArchiveReadProbe(bytes);
        var progress = new List<(int Current, int Total)>();

        BonArchive.ExtractFiles(source, "fixture.bon", _directory,
            (current, total) => progress.Add((current, total)), TestContext.Current.CancellationToken);

        Assert.Collection(progress,
            entry => Assert.Equal((1, 2), entry),
            entry => Assert.Equal((2, 2), entry));
        Assert.Equal(sentinel, File.ReadAllBytes(destination));
        AssertPixels(Output("valid"),
            new Rgba32(255, 0, 0, 255), new Rgba32(0, 255, 0, 255),
            new Rgba32(0, 0, 255, 255), new Rgba32(255, 255, 255, 255));
        Assert.False(source.WasDisposed);
        Assert.Equal(bytes, source.ToArray());
        AssertOnlyFiles(destination, Output("valid"));
    }

    /// <summary>Cancellation in the first callback retains its complete PNG and never replaces the next entry.</summary>
    [Fact]
    public void CancellationAfterFirstBon1TexturePreservesNextDestination()
    {
        byte[] sentinel = [81, 82, 83, 84];
        var nextDestination = Output("second");
        Directory.CreateDirectory(Path.GetDirectoryName(nextDestination)!);
        File.WriteAllBytes(nextDestination, sentinel);
        var bytes = BonSharedPngFixture.VersionOne(
            ("first.pvr", BonSharedPngFixture.Rgb565Rectangle(0xF800, 0x07E0, 0x001F, 0xFFFF)),
            ("second.pvr", BonSharedPngFixture.Rgb565Rectangle(0x0000, 0x07FF, 0xF81F, 0x2204)));
        using var source = new SingleInputArchiveReadProbe(bytes);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var progress = new List<(int Current, int Total)>();

        var failure = Assert.ThrowsAny<OperationCanceledException>(() =>
            BonArchive.ExtractFiles(source, "fixture.bon", _directory, (current, total) =>
            {
                progress.Add((current, total));
                Assert.False(source.WasDisposed);
                Assert.True(source.CanRead);
                cancellation.Cancel();
            }, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal((1, 2), Assert.Single(progress));
        AssertPixels(Output("first"),
            new Rgba32(255, 0, 0, 255), new Rgba32(0, 255, 0, 255),
            new Rgba32(0, 0, 255, 255), new Rgba32(255, 255, 255, 255));
        Assert.Equal(sentinel, File.ReadAllBytes(nextDestination));
        Assert.False(source.WasDisposed);
        Assert.Equal(bytes, source.ToArray());
        AssertOnlyFiles(Output("first"), nextDestination);
    }

    /// <summary>A destination directory forces publication failure without relying on operating-system file-share behavior.</summary>
    [Fact]
    public void Bon1PublicationFailureKeepsEarlierOutputAndExistingDestinationWithoutTemporaryFiles()
    {
        // This checks preservation of a conflicting directory, not a locked existing regular file.
        var blockedDestination = Output("second");
        Directory.CreateDirectory(blockedDestination);
        var sentinelPath = Path.Combine(blockedDestination, "sentinel.bin");
        byte[] sentinel = [71, 72, 73, 74];
        File.WriteAllBytes(sentinelPath, sentinel);
        var bytes = BonSharedPngFixture.VersionOne(
            ("first.pvr", BonSharedPngFixture.Rgb565Rectangle(0xF800, 0x07E0, 0x001F, 0xFFFF)),
            ("second.pvr", BonSharedPngFixture.Rgb565Rectangle(0x0000, 0x07FF, 0xF81F, 0x2204)));
        using var source = new SingleInputArchiveReadProbe(bytes);
        var progress = new List<(int Current, int Total)>();

        var failure = Record.Exception(() => BonArchive.ExtractFiles(source, "fixture.bon", _directory,
            (current, total) => progress.Add((current, total)), TestContext.Current.CancellationToken));
        Assert.NotNull(failure);
        Assert.True(failure is IOException or UnauthorizedAccessException,
            "The existing destination directory must reject file publication.");

        Assert.Equal((1, 2), Assert.Single(progress));
        AssertPixels(Output("first"),
            new Rgba32(255, 0, 0, 255), new Rgba32(0, 255, 0, 255),
            new Rgba32(0, 0, 255, 255), new Rgba32(255, 255, 255, 255));
        Assert.True(Directory.Exists(blockedDestination));
        Assert.Equal(sentinel, File.ReadAllBytes(sentinelPath));
        Assert.False(source.WasDisposed);
        Assert.Equal(bytes, source.ToArray());
        AssertOnlyFiles(Output("first"), sentinelPath);
    }

    /// <summary>Returns BON's existing archive-stem folder and PVR-to-PNG naming convention.</summary>
    /// <param name="stem">The independently authored texture filename stem.</param>
    /// <returns>The expected final path.</returns>
    private string Output(string stem) => Path.Combine(_directory, "fixture", stem + ".png");

    /// <summary>Checks decoded output against independent pixel values rather than an encoded byte fingerprint.</summary>
    /// <param name="path">The PNG produced by actual BON extraction.</param>
    /// <param name="expected">Four row-major expected colors for the authored 2 by 2 texture.</param>
    private static void AssertPixels(string path, params Rgba32[] expected)
    {
        Assert.Equal(4, expected.Length);
        using var image = Image.Load<Rgba32>(path);
        Assert.Equal((2, 2), (image.Width, image.Height));
        for (var index = 0; index < expected.Length; index++)
        {
            Assert.Equal(expected[index], image[index % 2, index / 2]);
        }
    }

    /// <summary>Checks the entire bounded destination for exactly the outputs and sentinels the case permits.</summary>
    /// <param name="expected">All files permitted after success, cancellation or publication failure.</param>
    private void AssertOnlyFiles(params string[] expected) => Assert.Equal(
        expected.Order(StringComparer.Ordinal),
        Directory.GetFiles(_directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));

    /// <summary>Deletes only this test's bounded synthetic output after borrowed inputs have retired.</summary>
    public void Dispose() => TestDirectoryCleanup.Delete(_directory, _outputRoot, "bon-shared-png-");
}
