// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Tests.Helpers;
using SharpGLTF.Schema2;
using SixLabors.ImageSharp.PixelFormats;
using Image = SixLabors.ImageSharp.Image;

namespace NeversoftMultitool.Tests.Core.Formats.Gba;

public sealed class GbaThps3ProImportTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData("03_rune_glifberg", "Rune Glifberg", 0xCD, 220, 0xA10B, 0xDCC4)]
    [InlineData("16_mindy", "Mindy", 0xD5, 217, 0x8C96, 0x2A34)]
    public void CartridgeSelectionKeepsOutfitPoseAndAnimationInGlb(
        string entryStem, string name, byte faceMask, int triangles, int bodyColour, int deckColour)
    {
        var rom = paths.FindSampleFile("Tony Hawk's Pro Skater 3 (2002-1-12, GBA - Final)",
            "Tony Hawk's Pro Skater 3 (USA, Europe).gba");
        Assert.SkipWhen(rom == null, "Retail THPS3 GBA cartridge unavailable.");
        var archive = ArchiveAssetBackend.TryOpen(rom);
        Assert.NotNull(archive);
        using var owner = archive.FileSystem;
        var entry = Assert.Single(archive.Entries, e => e.FullName == $"models/{entryStem}.chr.gba");
        var source = new ArchiveAssetSource(archive, entry);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, SourceKind = ModelSourceKind.GbaModel, FileName = source.EntryName,
            OutputStem = "selected", GbaAnimationIndices = [0]
        });
        var pro = Assert.IsType<GbaThps3RiderNativeSource>(document.NativeSource).Pro;
        Assert.NotNull(pro);
        Assert.Equal((name, faceMask, triangles), (document.Name, pro.MaterialGroupMask, document.TriangleCount));

        // Face 0 uses body vertex 20. The first selected tick, 615, resolves to
        // physical frame 1 (2,-2,73), and tick 617 to frame 196 (0,-2,73).
        // The document scales by 2 and maps source (x,y,z) to (x,z,-y).
        var mesh = Assert.Single(document.Meshes);
        Assert.Equal(name, Assert.Single(document.Nodes, node => node.MeshIndex == 0).Name);
        var primitive = Assert.Single(mesh.Primitives, p => p.Name == "m00");
        var corner = primitive.Vertices[0].Position;
        Assert.Equal(new Vector3(4, 146, 4), corner);
        var channel = Assert.IsType<ModelMorphChannel>(Assert.Single(document.Animations).MorphChannel);
        Assert.Equal(12, channel.KeyCount);
        Assert.Equal(new Vector3(4, 146, 4), PosedCorner(0));
        Assert.Equal(new Vector3(4, 146, 4), PosedCorner(1));
        Assert.Equal(new Vector3(0, 146, 4), PosedCorner(2));

        const string prefix = "nmt-thps3-gba-pro-import-";
        var scratch = Directory.CreateTempSubdirectory(prefix);
        try
        {
            var exported = ModelExportService.Export(document, new MeshExportRequest
            {
                OutputDirectory = scratch.FullName, OutputStem = "selected", Format = MeshOutputFormat.Glb
            });
            var saved = ModelRoot.Load(Assert.Single(exported.OutputPaths));
            var actor = Assert.Single(saved.LogicalNodes, node => node.Mesh?.Name == name);
            Assert.Equal(triangles, actor.Mesh.Primitives.Sum(p => p.GetTriangleIndices().Count()));
            var animation = Assert.Single(saved.LogicalAnimations);
            Assert.Equal("anim_0", animation.Name);
            var action = Assert.Single(animation.Channels);
            Assert.Same(actor, action.TargetNode);
            var keys = action.GetMorphSampler().GetLinearKeys().ToArray();
            Assert.Equal(Enumerable.Range(0, 12).Select(tick => tick / 60f), keys.Select(k => k.Key));
            for (var tick = 0; tick < keys.Length; tick++)
                Assert.Equal(channel.Weights.AsSpan(tick * channel.TargetCount, channel.TargetCount).ToArray(),
                    keys[tick].Value);

            // Read the actual embedded page. These palette words come directly from the
            // body part and board selected by each of the two original profiles.
            using var page = Image.Load<Rgba32>(Assert.Single(saved.LogicalImages).Content.Content.ToArray());
            Assert.Equal((64, 64), (page.Width, page.Height));
            Assert.Equal(FromBgr555(bodyColour), page[0, 0]);
            Assert.Equal(FromBgr555(deckColour), page[43, 0]);
        }
        finally
        {
            TestDirectoryCleanup.Delete(scratch.FullName, Path.GetTempPath(), prefix);
        }

        Vector3 PosedCorner(int tick)
        {
            var weights = channel.Weights.AsSpan(tick * channel.TargetCount, channel.TargetCount);
            var target = weights.IndexOf(1f);
            if (target < 0)
            {
                Assert.True(weights.IndexOfAnyExcept(0f) < 0);
                return corner;
            }
            Assert.InRange(target, 0, channel.TargetCount - 1);
            return corner + primitive.MorphTargets![target].PositionDeltas[0];
        }
    }

    private static Rgba32 FromBgr555(int word)
    {
        static byte Expand(int value) => (byte)((value << 3) | (value >> 2));
        return new Rgba32(Expand(word & 31), Expand((word >> 5) & 31), Expand((word >> 10) & 31));
    }
}
