using System.IO.Compression;
using NeversoftMultitool.Core.Formats;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Tests.Core;

/// <summary>Verifies native-container identities and shared session ownership without corpus dependencies.</summary>
public sealed class ExploreArchiveSourceTests
{
    /// <summary>Checks that the catalog is embedded in the main assembly rather than an unintended satellite.</summary>
    [Fact]
    public void ExploreCatalogIsAvailableToPortableAndGuiHosts()
    {
        Assert.Equal("Explore", NeversoftMultitool.Core.Settings.ExploreStrings.Create().GetString("Explore.Title"));
    }

    /// <summary>Preserves directory-qualified entry identities for duplicate archive basenames.</summary>
    [Fact]
    public async Task JarEntriesKeepQualifiedPathsAndPayloads()
    {
        var directory = Path.Combine(Path.GetTempPath(), "nmt-explore-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "fixture.jar");
        try
        {
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                await using (var manifest = zip.CreateEntry("META-INF/MANIFEST.MF").Open())
                {
                    await manifest.WriteAsync("Manifest-Version: 1.0\r\n"u8.ToArray(), TestContext.Current.CancellationToken);
                }

                await using (var first = zip.CreateEntry("first/shared.bin").Open())
                {
                    await first.WriteAsync(new byte[] { 1, 2, 3 }, TestContext.Current.CancellationToken);
                }

                await using (var second = zip.CreateEntry("second/shared.bin").Open())
                {
                    await second.WriteAsync(new byte[] { 4, 5 }, TestContext.Current.CancellationToken);
                }
            }

            await using var source = new ExploreArchiveSource(path);
            var entries = new List<AssetEntry>();
            await foreach (var entry in source.EnumerateAsync(cancellationToken: TestContext.Current.CancellationToken))
            {
                entries.Add(entry);
            }

            Assert.Equal(3, entries.Count);
            Assert.Contains(entries, entry => entry.Reference.Path == "first/shared.bin");
            Assert.Contains(entries, entry => entry.Reference.Path == "second/shared.bin");
            await using var payload = await source.OpenReadAsync(new AssetReference(source.Id, "second/shared.bin"),
                TestContext.Current.CancellationToken);
            Assert.Equal(4, payload.ReadByte());
            await Assert.ThrowsAsync<ArgumentException>(async () =>
                await source.OpenReadAsync(new AssetReference("another-source", "first/shared.bin"),
                    TestContext.Current.CancellationToken));
        }
        finally
        {
            RemoveOwnedDirectory(directory);
        }
    }

    /// <summary>Keeps an archive readable through an existing lease after another source is published.</summary>
    [Fact]
    public async Task SourceReplacementRetainsLeasedRomAndRejectsNewReadsAfterRelease()
    {
        var directory = Path.Combine(Path.GetTempPath(), "nmt-explore-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "fixture.rom");
        try
        {
            await File.WriteAllBytesAsync(path, [7, 8], TestContext.Current.CancellationToken);
            var source = new ExploreArchiveSource(path);
            await using var session = new BrowserSession();
            await session.ReplaceAsync(source, TestContext.Current.CancellationToken);
            var lease = session.AcquireCurrent()!;
            await session.ReplaceAsync(new FolderAssetSource(directory), TestContext.Current.CancellationToken);
            await using (var stream = await source.OpenReadAsync(new AssetReference(source.Id, "fixture.rom"),
                             TestContext.Current.CancellationToken))
            {
                Assert.Equal(7, stream.ReadByte());
            }

            await lease.DisposeAsync();
            await Assert.ThrowsAsync<ObjectDisposedException>(async () =>
                await source.OpenReadAsync(new AssetReference(source.Id, "fixture.rom"), TestContext.Current.CancellationToken));
        }
        finally
        {
            RemoveOwnedDirectory(directory);
        }
    }

    /// <summary>Deletes only the verified fixture directory beneath the task-owned temporary root.</summary>
    private static void RemoveOwnedDirectory(string directory)
    {
        var prefix = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "nmt-explore-tests")) + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(directory).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Fixture directory escaped its owned root.");
        }

        Directory.Delete(directory, recursive: true);
    }
}
