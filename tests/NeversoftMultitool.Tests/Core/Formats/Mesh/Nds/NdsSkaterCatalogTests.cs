using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Nds;

public sealed class NdsSkaterCatalogTests(TestPaths paths)
{
    [CorpusFact]
    public async Task UsaCartridgeResolvesStandardProsAndTheirSeparateBoardFromPlayerSelectionTables()
    {
        var path = paths.FindSampleFile("Tony Hawk's American Sk8land (2005-10-1, DS - Final)",
            "Tony Hawk's American Sk8land (USA).nds");
        Assert.SkipWhen(path is null, "American Sk8land USA cartridge unavailable");
        var token = TestContext.Current.CancellationToken;
        await using var session = new BrowserSession();
        await session.ReplaceAsync(new ExploreArchiveSource(path), token);
        await using var owner = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current));
        var entries = NdsSkaterCatalog.ReadCartridge(Assert.IsType<ArchiveAssetBackend>(owner.BorrowArchive()),
            owner, token);

        Assert.Equal(["Tony Hawk", "Bam Margera", "Bob Burnquist", "Ryan Sheckler", "Andrew Reynolds",
            "Tony Trujillo", "Daewon Song", "Paul Rodriguez", "Mike Vallely", "Rodney Mullen", "Stevie Williams",
            "Tony Alva"], entries.Select(entry => entry.DisplayName));
        var tony = Assert.Single(entries, entry => entry.Matches("HAWK"));
        Assert.True(tony.Matches("Tony Hawk"));
        Assert.True(tony.Matches("proTony"));
        Assert.DoesNotContain(entries, entry => entry.Matches("proCRATE"));
        Assert.Equal("a4754788.f9cfd85a.geometry.bin", tony.Source.EntryName);
        Assert.Equal("a4754788.f0f188a8.geometry.bin", tony.BoardSource.EntryName);
        Assert.Equal("deck_textures._prodeckHAWK1_bmp", tony.DeckTextureName);
        var rodney = Assert.Single(entries, entry => entry.Matches("mullen"));
        Assert.Same(tony.BoardSource, rodney.BoardSource);
        Assert.Equal("a4754788.8568a2d5.geometry.bin", rodney.Source.EntryName);
        Assert.Equal("deck_textures._prodeckMULLEN1_bmp", rodney.DeckTextureName);

        Assert.Equal(entries.Count, entries.Select(entry => entry.Source.EntryName).Distinct().Count());
        Assert.All(entries, entry => Assert.Equal(66, entry.PoseClipIndex));
        Assert.NotNull(NdsModelCompanions.TryResolveTextures(tony.Source, 0xa4754788));
        Assert.Single(NdsModelCompanions.ReadClips(tony.Source, 1));
        Assert.True(tony.Source.CompanionExists("a4754788.f9cfd85a.224.animation.bin"));
        Assert.True(tony.BoardSource.CompanionExists("a4754788.f0f188a8.224.animation.bin"));

        var portrait = NdsSkaterModel.BuildSelectionPose(tony, token);
        Assert.Empty(portrait.Skeletons);
        var source = Assert.IsType<NdsSkaterNativeSource>(portrait.NativeSource);
        Assert.NotNull(source.Portrait);
        Assert.All(source.Surfaces.Values, surface => Assert.False(surface.UsesUnresolvedVertexState));
        Assert.Contains(portrait.Meshes, mesh => mesh.Name.StartsWith("body_", StringComparison.Ordinal));
        Assert.Contains(portrait.Meshes, mesh => mesh.Name.StartsWith("board_", StringComparison.Ordinal));
        Assert.Contains(portrait.Textures, texture => texture.NativeChecksum == 0xb78a910e);
        var document = NdsSkaterModel.Build(tony, token);
        Assert.Equal(["body_skeleton", "board_skeleton"], document.Skeletons.Select(skeleton => skeleton.Name));
        // Nine original body corners retain an earlier NORMAL across a matrix restore.
        // The board issues its normals under the same joint as its positions.
        var differentOwners = new int[document.Skeletons.Count];
        foreach (var primitive in document.Meshes.SelectMany(mesh => mesh.Primitives))
        {
            var skin = Assert.IsType<ModelSkinBinding>(primitive.Skin);
            var owners = Assert.IsType<int[]>(primitive.NdsNormalJoints);
            Assert.Equal(primitive.Vertices.Length, owners.Length);
            for (var i = 0; i < owners.Length; i++)
            {
                Assert.InRange(owners[i], 0, document.Skeletons[skin.SkeletonIndex].Bones.Count - 1);
                if (owners[i] != skin.Influences[i].Joint0) differentOwners[skin.SkeletonIndex]++;
            }
        }
        Assert.Equal([9, 0], differentOwners);
        var action = Assert.Single(document.Animations);
        Assert.Equal("Skater selection", action.Name);
        Assert.Equal([0, 1], action.Channels.Select(channel => channel.SkeletonIndex).Distinct().Order());
        Assert.All(action.Channels, channel =>
        {
            Assert.Equal(88, channel.Times.Length);
            Assert.Equal(87f / NdsAnimatedModelWriter.FramesPerSecond, channel.Times[^1]);
        });
    }

    [CorpusTheory]
    [InlineData("Tony Hawk's Downhill Jam (2006-10-24, DS - Final)", "Tony Hawk's Downhill Jam (USA).nds")]
    [InlineData("Tony Hawk's Proving Ground (2007-10-15, DS - Final)", "Tony Hawk's Proving Ground (USA).nds")]
    public async Task OtherCartridgesResolveTheirOwnPlayersAndNoneOfSk8lands(string build, string rom)
    {
        var path = paths.FindSampleFile(build, rom);
        Assert.SkipWhen(path is null, $"{build} cartridge unavailable");
        var token = TestContext.Current.CancellationToken;
        await using var session = new BrowserSession();
        await session.ReplaceAsync(new ExploreArchiveSource(path), token);
        await using var owner = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current));
        var entries = NdsSkaterCatalog.ReadCartridge(Assert.IsType<ArchiveAssetBackend>(owner.BorrowArchive()),
            owner, token);
        Assert.NotEmpty(entries);
        Assert.All(entries, entry => Assert.DoesNotContain("a4754788", entry.Source.EntryName, StringComparison.OrdinalIgnoreCase));
    }
}
