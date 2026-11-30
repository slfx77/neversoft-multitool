// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using System.Numerics;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture.NextGen;
using Slfx77.Multitool.Core.Models;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.CLI;

public sealed class ThawXenSkaterCommandTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's American Wasteland (2005-10-29, X360 - Final)";
    private static readonly string[] TonySkinFiles = ["pro_hawk.skin.xen", "pro_hawk_head.skin.xen", "board_default.skin.xen"];
    private static readonly string[] TonyBoardArt = ["tape_generic_01.img.xen", "bh_falcon03.img.xen"];

    [CorpusFact]
    public async Task RetailInstallListsTheFixedProAppearancesInOriginalOrder()
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var parsed = Program.BuildRootCommand().Parse(["mesh", "skater", Install()]);
        Assert.Empty(parsed.Errors);
        var code = await parsed.InvokeAsync(new InvocationConfiguration
        {
            Output = output,
            Error = error,
            EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken);
        Assert.True(code == 0, error.ToString());
        string[] expected =
        [
            "Tony Hawk", "Tony Alva", "Bob Burnquist", "Bam Margera", "Rodney Mullen", "Andrew Reynolds", "Paul Rodriguez",
            "Ryan Sheckler", "Daewon Song", "Rick Thorne", "Tony Trujillo", "Mike Vallely", "Stevie Williams"
        ];
        var rows = output.ToString().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(expected, rows.Select(row => row.Split('\t')[1]));
        Assert.Equal("hawk\tTony Hawk", rows[0], ignoreCase: true);
    }

    [CorpusFact]
    public void OriginalTonySelectsThePlayablePartsAndBoardArtworkOnOneStandingRig()
    {
        var token = TestContext.Current.CancellationToken;
        var input = Install();
        var profile = FileSystemAssetSource.FindRelativeFile(input, ThawXenSkaterSources.ProfilePackage);
        Assert.NotNull(profile);
        var shop = ThawXenSkaterCatalog.Find(profile, token);
        Assert.NotNull(shop);
        var tony = shop.FindEntry("Tony Hawk");
        Assert.NotNull(tony);
        Assert.Same(tony, shop.FindEntry("HAWK"));
        Assert.Equal(TonySkinFiles, tony.Parts.Select(part => Path.GetFileName(part.SkinPath).ToLowerInvariant()));
        Assert.Equal(TonyBoardArt, tony.Parts[2].Artwork.Select(art => Path.GetFileName(art.ImagePath).ToLowerInvariant()));
        Assert.Contains("global.pak.xen::", tony.Skeleton.DisplayName, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("z_mainmenu.pak.xen::", tony.Idle.DisplayName, StringComparison.OrdinalIgnoreCase);
        var thorne = shop.FindEntry("Thorne");
        Assert.NotNull(thorne);
        Assert.Single(thorne.Parts[2].Artwork);
        var alva = shop.FindEntry("Alva");
        Assert.NotNull(alva);
        Assert.Equal(new Vector3(.98f), alva.Scale);
        var song = shop.FindEntry("Song");
        Assert.NotNull(song);
        Assert.Equal("pro_daewon.skin.xen", Path.GetFileName(song.Parts[0].SkinPath), ignoreCase: true);

        var source = new FileSystemAssetSource(profile);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = tony.Id,
            SourceKind = ModelSourceKind.XbxScene,
            ThawXenSkater = tony,
            CancellationToken = token
        });
        var skeleton = Assert.Single(document.Skeletons);
        Assert.Equal(52, skeleton.Bones.Count);
        Assert.Equal(Key.HashLower("bone_head"), skeleton.Bones[30].NativeChecksum);
        Assert.Equal(894, Triangles("body__"));
        Assert.Equal(877, Triangles("head__"));
        Assert.True(Triangles("board__") > 0);
        Assert.All(document.Meshes.SelectMany(mesh => mesh.Primitives), primitive => Assert.Equal(0, primitive.Skin?.SkeletonIndex));
        foreach (var swap in tony.Parts[2].Artwork)
        {
            var image = Assert.Single(XenImgFile.Parse(swap.ImagePath).Textures);
            Assert.NotNull(image.Pixels);
            var retained = Assert.Single(document.Textures, texture => texture.NativeChecksum == Key.HashLower(swap.Replace));
            Assert.Equal(ImageWriter.WritePngToMemory(image.Width, image.Height, image.Pixels), retained.PngBytes);
        }
        Assert.True(XbxShopSkaterSceneAdapter.TryAdapt(document, source.DisplayName, out var scene, out var reason, token), reason);
        Assert.Equal("Pro_Idle01", Assert.Single(scene.Animations).Name);
        var manifest = BlendPackageManifest.FromDocument(document, "hawk.blend");
        // The face and two overlay draws share the same original head atlas.
        CheckHeadMaterial(0xA6E85E64, 0, 759, ModelAlphaMode.Opaque, SceneAlphaMode.Opaque);
        CheckHeadMaterial(0x9254A688, 5, 12, ModelAlphaMode.Blend, SceneAlphaMode.Blend);
        CheckHeadMaterial(0xA0857C27, 5, 48, ModelAlphaMode.Blend, SceneAlphaMode.Blend);
        var evaluator = ScenePoseEvaluator.CreateRetainingSourceMaterials(scene, token);
        var pose = evaluator.CreateWorkspace(0, token);
        evaluator.EvaluateClip(pose, 0, 0, token);
        var bounds = ScenePoseBounds.Measure(pose, token);
        Assert.NotNull(bounds);
        Assert.True(XbxShopSkaterPortrait.TryFrame(pose, bounds, 1f, out var frame, token));
        Assert.True(frame.Lens.VerticalExtent < bounds.Maximum.Y - bounds.Minimum.Y);

        void CheckHeadMaterial(uint checksum, uint blendWord, int triangles, ModelAlphaMode portable, SceneAlphaMode native)
        {
            var material = Assert.Single(document.Materials, item =>
                item.NativeMetadata.OfType<ThawXenV3MaterialRenderMetadata>().Any(state => state.Checksum == checksum));
            var index = document.Materials.IndexOf(material);
            var state = Assert.IsType<ThawXenV3MaterialRenderMetadata>(Assert.Single(material.NativeMetadata));
            Assert.Equal(blendWord, state.Passes[0].RawBlendWord);
            Assert.Equal(8, state.RawCutoffByte);
            Assert.Equal(0xEA4593D0u, document.Textures[material.TextureIndex!.Value].NativeChecksum);
            Assert.Equal(triangles, document.Meshes.SelectMany(mesh => mesh.Primitives)
                .Where(primitive => primitive.MaterialIndex == index).Sum(primitive => primitive.TriangleCount));
            Assert.Equal(portable, material.AlphaMode);
            Assert.Equal(native, scene.Materials[index].AlphaMode);
            Assert.Equal(portable.ToString(), manifest.Materials[index].AlphaMode);
            Assert.True(manifest.Materials[index].Unlit);
        }

        int Triangles(string prefix) => document.Meshes.Where(mesh => mesh.Name.StartsWith(prefix, StringComparison.Ordinal))
            .SelectMany(mesh => mesh.Primitives).Sum(primitive => primitive.TriangleCount);
    }

    [Fact]
    public void AShopAssetRequiresBothItsOriginalPackageNameAndUniqueRuntimeId()
    {
        const string name = "thps7_human.ske.xen";
        const uint human = 0x39937D56;
        var type = Key.HashLower(".ske");
        var token = TestContext.Current.CancellationToken;
        byte[] payload = [0x42];
        var correct = Entry(name, human);
        using var original = Package([correct]);
        Assert.Equal(payload, ThawXenSkaterSources.Read(original, name, type, human, token)?.ReadBytes());
        using var wrongKey = Package([Entry(name, 0x12345678)]);
        Assert.Null(ThawXenSkaterSources.Read(wrongKey, name, type, human, token));
        using var ambiguous = Package([correct, Entry("other.ske.xen", human)]);
        Assert.Null(ThawXenSkaterSources.Read(ambiguous, name, type, human, token));

        ArchiveEntry Entry(string path, uint key) => new() { Name = path, Size = 1, PakTypeHash = type, PakAssetChecksum = key };
        BufferArchiveFileSystem Package(ArchiveEntry[] entries) => new(payload, "global.pak.xen", "global.pak.xen",
            ArchiveAssetType.Pak, 0, entries, null, () => payload, null, null);
    }

    [Fact]
    public void ForeignPackagesAndUnownedAssetPathsDoNotSupplyAnAppearance()
    {
        const string prefix = "nmt-thaw-xen-owner-";
        var token = TestContext.Current.CancellationToken;
        var temp = Directory.CreateTempSubdirectory(prefix);
        try
        {
            var root = temp.FullName;
            Write("default.xex");
            var expected = Write(ThawXenSkaterSources.ProfilePackage);
            Write(ThawXenSkaterSources.CasPackage);
            var foreign = Write("other/Pak/qb.pak.xen");
            Write("outside/pro_hawk.skin.xen");
            Assert.Equal(expected, ThawXenSkaterCatalog.FindProfilePath(root, token));
            if (OperatingSystem.IsWindows())
            {
                var caseVariant = Path.Combine(root, "Compressed", "Pak", "QB.PAK.XEN");
                Assert.Equal(expected, ThawXenSkaterCatalog.FindProfilePath(caseVariant, token));
            }
            Assert.Null(ThawXenSkaterCatalog.FindProfilePath(foreign, token));
            Assert.Null(ThawXenSkaterSources.DataAsset(root, "models/pro_hawk.skin", ".skin", ".skin.xen"));
            Assert.Null(ThawXenSkaterSources.DataAsset(root, "../outside/pro_hawk.skin", ".skin", ".skin.xen"));
            using var canceled = CancellationTokenSource.CreateLinkedTokenSource(token);
            canceled.Cancel();
            Assert.Throws<OperationCanceledException>(() => ThawXenSkaterCatalog.Find(root, canceled.Token));

            string Write(string relative)
            {
                var file = Path.GetFullPath(Path.Combine(root, relative));
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllBytes(file, [0]);
                return file;
            }
        }
        finally
        {
            TestDirectoryCleanup.Delete(temp.FullName, Path.GetTempPath(), prefix);
        }
    }

    private string Install()
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Original THAW Xbox 360 install unavailable.");
        var root = Path.Combine(paths.SampleBuildsDir, paths.ResolveBuildName(Build));
        Assert.SkipUnless(Directory.Exists(root), "Original THAW Xbox 360 install unavailable.");
        return root;
    }
}
