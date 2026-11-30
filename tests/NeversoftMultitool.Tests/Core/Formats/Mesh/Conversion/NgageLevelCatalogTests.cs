// SPDX-License-Identifier: 0BSD
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class NgageLevelCatalogTests(TestPaths paths)
{
    [CorpusFact]
    public async Task FolderExposesAllRegisteredRegionsFromTheSameArchiveOccurrences()
    {
        var path = NgageStartupFixture.PathToArchive(paths);
        var token = TestContext.Current.CancellationToken;
        await using var session = new BrowserSession();
        await session.ReplaceAsync(new FolderAssetSource(Path.GetDirectoryName(path)!), token);
        await using var folder = new ExploreSourceLifetime(session.Current!);
        var rows = NgageLevelCatalog.ReadFolderArchive(path, folder, token).ToArray();
        using var reference =
            JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "NgageStartup.json")));
        var expected = reference.RootElement.GetProperty("roots").EnumerateArray()
            .Select(row => row.GetProperty("geometry").GetString()!).Order(StringComparer.OrdinalIgnoreCase);
        Assert.Equal(22, rows.Length);
        Assert.Equal(expected, rows.Select(row => row.EntryName).Order(StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);

        var occurrences = rows.Select(folder.GetReference).ToArray();
        folder.CompleteScan();
        await using var lease = folder.AcquireLease();
        await session.ReplaceAsync(new ExploreArchiveSource(path), token);
        await using var direct = new ExploreSourceLifetime(session.Current!);
        var archive = direct.BorrowArchive();
        Assert.NotNull(archive);
        Assert.Equal(occurrences, NgageLevelCatalog.ReadArchive(archive, token).Select(direct.GetReference).ToArray());
        Assert.NotEmpty(rows[0].ReadBytes());
    }
}
