using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Rle;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Tests.Core.Formats.Rle;

/// <summary>Exercises exact bitmap discovery and retained conversion against tiny independently authored archives.</summary>
public sealed class BitmapSourceScannerTests
{
    /// <summary>Original duplicate parents and members retain separate browser identities and pixels after replacement.</summary>
    [Fact]
    public async Task DuplicateNestedBitmapsConvertFromTheirOriginalOwnersAfterReplacement()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ExploreArchiveOwnershipFixture();
        var path = await fixture.WriteWadAsync(token,
            ("ignored.txt", [1]), ("direct.tga", Tga(10)),
            ("packs/same.pre", Pre(("images/same.tga", Tga(21)), ("images/same.tga", Tga(22)))),
            ("packs/same.pre", Pre(("images/same.tga", Tga(31)), ("images/same.tga", Tga(32)))));
        await using var session = new BrowserSession();
        var original = new ExploreArchiveSource(path);
        await session.ReplaceAsync(original, token);
        await using var lifetime = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current));
        var borrowed = original.BorrowLegacyBackend();
        Assert.NotNull(borrowed);
        var assets = BitmapSourceScanner.ScanArchive(path, lifetime, token);
        Assert.Equal(5, assets.Count);
        Assert.Equal(5, assets.Select(static asset => asset.Reference).Distinct().Count());
        Assert.All(assets, asset => Assert.Equal(original.Id, asset.Reference.SourceId));
        Assert.All(assets, static asset => Assert.Equal(1, asset.DetectedWidth));
        var direct = Assert.Single(assets, static asset => asset.FileName == "direct.tga");
        var directSource = Assert.IsType<ArchiveAssetSource>(direct.Source);
        Assert.Same(borrowed, directSource.Backend);
        Assert.Same(borrowed.Entries[1], directSource.Entry);
        Assert.Equal(original.GetReference(directSource), direct.Reference);
        var nested = assets.Where(static asset => asset.FileName == "same.tga").ToArray();
        Assert.Equal(4, nested.Length);
        Assert.All(nested, static asset =>
            Assert.Equal("TEST.WAD::packs/same.pre::images/same.tga", asset.RelativePath));
        var firstNested = Assert.IsType<ArchiveAssetSource>(nested[0].Source);
        var secondNested = Assert.IsType<ArchiveAssetSource>(nested[2].Source);
        Assert.NotSame(firstNested.Backend.FileSystem, secondNested.Backend.FileSystem);
        Assert.Same(borrowed.FileSystem, firstNested.Backend.FileSystem.Parent);
        var plans = BitmapOutputPathPlanner.Plan(assets.Select(static asset => asset.Source.DisplayName).ToArray(),
            fixture.DirectoryPath);
        Assert.Equal(5, plans.Select(static plan => plan.RelativePngPath).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        lifetime.CompleteScan();
        await using var exportLease = lifetime.AcquireLease();
        await session.ReplaceAsync(new FolderAssetSource(fixture.DirectoryPath), token);
        Assert.Throws<OperationCanceledException>(() => lifetime.AcquireLease());
        await lifetime.DisposeAsync();
        var output = Path.Combine(fixture.DirectoryPath, "converted");
        try
        {
            List<byte> reds = [];
            for (var index = 0; index < assets.Count; index++)
            {
                var outputPath = Path.Combine(output, plans[index].RelativePngPath);
                var conversion = BitmapConversion.Execute(assets[index].Source, null, outputPath, token);
                Assert.True(conversion.Decoded.Success, conversion.Decoded.ErrorMessage);
                Assert.Equal(1, conversion.LevelsWritten);
                using var image = await Image.LoadAsync<Rgba32>(outputPath, token);
                reds.Add(image[0, 0].R);
                Assert.Equal((byte)41, image[0, 0].A);
            }
            Assert.Equal(new byte[] { 10, 21, 22, 31, 32 }, reds.Order().ToArray());
        }
        finally
        {
            if (Directory.Exists(output))
            {
                Directory.Delete(output, recursive: true);
            }
        }
        await exportLease.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => original.BorrowLegacyBackend());
        Assert.Throws<ObjectDisposedException>(() => direct.Source.ReadBytes());
    }

    /// <summary>Folder rows preserve relative paths, filter only supported suffixes and retain malformed candidates.</summary>
    [Fact]
    public async Task FolderScanKeepsRelativeNamesAndUninspectableCandidates()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ExploreArchiveOwnershipFixture();
        var nested = Path.Combine(fixture.DirectoryPath, "images");
        Directory.CreateDirectory(nested);
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(nested, "first.tga"), Tga(11), token);
            await File.WriteAllBytesAsync(Path.Combine(fixture.DirectoryPath, "broken.zlb"),
                "not a valid gzip payload"u8.ToArray(), token);
            await File.WriteAllBytesAsync(Path.Combine(fixture.DirectoryPath, "ignored.dat"), Tga(12), token);
            await using var session = new BrowserSession();
            await session.ReplaceAsync(new FolderAssetSource(fixture.DirectoryPath), token);
            await using var lifetime = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current));
            var assets = BitmapSourceScanner.ScanDirectory(fixture.DirectoryPath, lifetime, token);
            Assert.Equal(2, assets.Count);
            var malformed = Assert.Single(assets, static asset => asset.FileName == "broken.zlb");
            Assert.Equal(0, malformed.DetectedWidth);
            var image = Assert.Single(assets, static asset => asset.FileName == "first.tga");
            Assert.Equal(Path.Combine("images", "first.tga"), image.RelativePath);
            Assert.Equal("images/first.tga", image.Reference.Path);
            Assert.Null(image.Reference.OccurrenceId);
            Assert.Equal(1, image.DetectedWidth);
            Assert.Equal(Path.Combine(nested, "first.tga"), image.Source.FileSystemPath);
            Assert.Equal(Tga(11), image.Source.ReadBytes());
            lifetime.CompleteScan();
        }
        finally
        {
            Directory.Delete(nested, recursive: true);
        }
    }

    /// <summary>No bitmap scan may silently use a foreign path or publish after its source generation is canceled.</summary>
    [Fact]
    public async Task ScanRejectsForeignAndCanceledSources()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ExploreArchiveOwnershipFixture();
        await using var session = new BrowserSession();
        await session.ReplaceAsync(new FolderAssetSource(fixture.DirectoryPath), token);
        await using var lifetime = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current));
        Assert.Throws<ArgumentException>(() =>
            BitmapSourceScanner.ScanDirectory(Path.Combine(fixture.DirectoryPath, "foreign"), lifetime, token));
        Assert.Throws<ArgumentException>(() => BitmapSourceScanner.ScanArchive(fixture.DirectoryPath, lifetime, token));
        Assert.ThrowsAny<OperationCanceledException>(() =>
            BitmapSourceScanner.ScanDirectory(fixture.DirectoryPath, lifetime, new CancellationToken(true)));
        await session.DisposeAsync();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            BitmapSourceScanner.ScanDirectory(fixture.DirectoryPath, lifetime, token));
    }

    /// <summary>A child opened at the cancellation boundary is still retired with the failed bitmap scan.</summary>
    [Fact]
    public async Task CancellationAfterOpeningChildKeepsCleanupOwnership()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ExploreArchiveOwnershipFixture();
        var path = await fixture.WriteWadAsync(token, ("child.pre", Pre(("image.tga", Tga(51)))));
        await using var session = new BrowserSession();
        var original = new ExploreArchiveSource(path);
        await session.ReplaceAsync(original, token);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        ArchiveAssetBackend? child = null;
        await using var lifetime = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current),
            (parent, entry) =>
            {
                child = parent.TryOpenNested(entry);
                cancellation.Cancel();
                return child;
            });
        Assert.ThrowsAny<OperationCanceledException>(() => BitmapSourceScanner.ScanArchive(path, lifetime, cancellation.Token));
        Assert.NotNull(child);
        Assert.Equal(Tga(51), child.ReadEntryBytes(Assert.Single(child.Entries)));
        await session.DisposeAsync();
        await lifetime.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => original.BorrowLegacyBackend());
    }

    /// <summary>Authors a one-pixel, top-origin TGA whose exact red and alpha values distinguish occurrences.</summary>
    /// <param name="red">The distinguishing source red component.</param>
    /// <returns>An uncompressed 32-bit TGA input.</returns>
    private static byte[] Tga(byte red)
    {
        byte[] bytes = new byte[22];
        bytes[2] = 2;
        bytes[12] = 1;
        bytes[14] = 1;
        bytes[16] = 32;
        bytes[17] = 0x28;
        bytes[18] = 3;
        bytes[19] = 2;
        bytes[20] = red;
        bytes[21] = 41;
        return bytes;
    }

    /// <summary>Authors stored PRE-v3 members in their supplied original table order.</summary>
    /// <param name="entries">Original paths and bytes, including duplicate member names.</param>
    /// <returns>A complete small PRE archive.</returns>
    private static byte[] Pre(params (string Name, byte[] Bytes)[] entries)
    {
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        writer.Write(0);
        writer.Write(0xABCD0003u);
        writer.Write(entries.Length);
        foreach (var (name, bytes) in entries)
        {
            var nameBytes = Encoding.ASCII.GetBytes(name + "\0");
            writer.Write(bytes.Length);
            writer.Write(0);
            writer.Write(checked((short)nameBytes.Length));
            writer.Write((short)0);
            writer.Write(0u);
            writer.Write(nameBytes);
            writer.Write(bytes);
            writer.Write(new byte[(4 - bytes.Length % 4) % 4]);
        }
        var result = output.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(result, result.Length);
        return result;
    }
}
