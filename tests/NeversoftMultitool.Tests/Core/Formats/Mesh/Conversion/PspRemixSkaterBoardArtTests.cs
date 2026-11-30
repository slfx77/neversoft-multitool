// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture.Psp;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class PspRemixSkaterBoardArtTests(TestPaths paths)
{
    [CorpusFact]
    public void OriginalTonyRecipeBindsExactDeckAndGripDrawLists()
    {
        var (recipe, skin, read) = Tony();
        var token = TestContext.Current.CancellationToken;
        var stock = PspGeMeshFile.Parse(skin);
        var selected = PspRemixSkaterBoardArt.Read(skin, recipe, read, token);
        var originalMeshes = Assert.Single(stock.Scene.Sectors).Meshes;
        var meshes = Assert.Single(selected.Scene.Sectors).Meshes;
        Assert.Equal(122, meshes.Length);
        Assert.Equal(originalMeshes.Length, meshes.Length);
        var deck = Assert.Single(PspImgFile.Parse(read("textures/boards/bh_hawk01.img.psp")).Textures);
        var grip = Assert.Single(PspImgFile.Parse(read("textures/boards/tape_hawk_01.img.psp")).Textures);
        for (var index = 0; index < meshes.Length; index++)
        {
            var original = originalMeshes[index];
            var mesh = meshes[index];
            // These ordinals follow type-2 lists at GE PCs 1D0/23C and 524/584 in the original skin.
            var image = index switch { >= 22 and <= 34 => grip, >= 78 and <= 86 => deck, _ => null };
            var oldMaterial = stock.Scene.Materials.Single(m => m.Checksum == original.MaterialChecksum);
            var material = selected.Scene.Materials.Single(m => m.Checksum == mesh.MaterialChecksum);
            var oldTexture = stock.Textures.Single(t => t.Checksum == Assert.Single(oldMaterial.Passes).TextureChecksum);
            var texture = selected.Textures.Single(t => t.Checksum == Assert.Single(material.Passes).TextureChecksum);
            Assert.NotNull(oldMaterial.PspGe);
            if (image is not null)
            {
                Assert.Equal(oldMaterial.PspGe with { TextureMode = 1 }, material.PspGe);
                Assert.Equal((64, 128, 5, 1), (texture.Width, texture.Height, texture.PixelFormat, texture.MipCount));
                Assert.Equal(image.Pixels, texture.Rgba);
            }
            else
            {
                Assert.Equal(oldMaterial.PspGe, material.PspGe);
                Assert.Equal(oldTexture.MipCount, texture.MipCount);
                Assert.Equal(oldTexture.Rgba, texture.Rgba);
            }
            Assert.Equal(original.FaceIndices, mesh.FaceIndices);
            Assert.Equal(original.Vertices.Length, mesh.Vertices.Length);
            for (var vertex = 0; vertex < mesh.Vertices.Length; vertex++)
            {
                var expected = original.Vertices[vertex];
                if (image is not null) expected.TexCoord = new Vector2(expected.TexCoord.X, 1f - expected.TexCoord.Y);
                Assert.Equal(expected, mesh.Vertices[vertex]);
            }
        }
    }

    [CorpusFact]
    public void MissingDrawReturnCannotApplyGripToTheFollowingGroup()
    {
        var (recipe, skin, read) = Tony();
        var list = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(skin.AsSpan(0x2C));
        skin.AsSpan(list + 0x230, 4).Clear();
        var error = Assert.Throws<InvalidDataException>(() =>
            PspRemixSkaterBoardArt.Read(skin, recipe, read, TestContext.Current.CancellationToken));
        Assert.Contains("no complete draw list", error.Message, StringComparison.Ordinal);
    }

    private (Thug2XbxSkaterRecipe Recipe, byte[] Skin, Func<string, byte[]> Read) Tony()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Original PSP Remix install unavailable.");
        var root = Path.Combine(paths.SampleBuildsDir!, "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)",
            "PSP_GAME", "USRDIR", "datap");
        var token = TestContext.Current.CancellationToken;
        string PathFor(string relative) => FileSystemAssetSource.FindRelativeFile(root, relative)
            ?? throw new FileNotFoundException(relative);
        byte[] Read(string relative) => File.ReadAllBytes(PathFor(relative));
        var profiles = Thug2XbxSkaterRoster.Read(new FileSystemAssetSource(PathFor("scripts/game/skater/skater_profile.qb")),
            new FileSystemAssetSource(PathFor("scripts/game/menu/skateshop.qb")), token);
        var tony = Assert.Single(profiles, profile => profile.Id == "hawk");
        var recipe = Thug2XbxSkaterRecipe.Read(path => FileSystemAssetSource.FindRelativeFile(root, path) is { } file
            ? File.ReadAllBytes(file) : null, tony, token);
        return (recipe, Read("models/skater_male/board_default.skin.psp"), Read);
    }
}
