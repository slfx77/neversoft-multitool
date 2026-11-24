// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Tests.Helpers;
using SharpGLTF.Schema2;
using SixLabors.ImageSharp.PixelFormats;
using Png = SixLabors.ImageSharp.Image;

namespace NeversoftMultitool.Tests.Core.Formats.Gba;

public sealed class GbaDhjRiderImportTests(TestPaths paths)
{
    [CorpusFact]
    public void CartridgeProUsesItsPairedPageAndDefaultPose()
    {
        var archive = ArchiveAssetBackend.TryOpen(RomPath());
        Assert.NotNull(archive);
        using var filesystem = archive.FileSystem;
        var entry = Assert.Single(archive.Entries, e => e.FullName == "models/00_rider.chr.gba");
        var source = new ArchiveAssetSource(archive, entry);
        var document = Parse(source);
        var native = Assert.IsType<GbaDhjRiderNativeSource>(document.NativeSource);

        Assert.Equal(("Pro rider 00", 0, 125, 102, 0x10F, 79),
            (document.Name, native.Rider.Index, native.Rider.Model.VertexCount, native.Rider.Model.FaceCount,
                native.Skin.ResourceIndex, native.PoseClip));
        Assert.Empty(document.Animations);
        AssertMaterials(document, native.Skin, 43, 0x7BB6, 3, 0x0E54);
    }

    [CorpusFact]
    public void RenamedLooseCustomRowExportsItsSelectedFinalClipAndOriginalSkin()
    {
        var romPath = RomPath();
        var archive = ArchiveAssetBackend.TryOpen(romPath);
        Assert.NotNull(archive);
        using var filesystem = archive.FileSystem;
        var entry = Assert.Single(archive.Entries, e => e.FullName == "models/19_rider.chr.gba");
        var record = new ArchiveAssetSource(archive, entry).ReadBytes();
        const string prefix = "nmt-dhj-rider-import-";
        var temp = Directory.CreateTempSubdirectory(prefix);
        try
        {
            File.Copy(romPath, Path.Combine(temp.FullName, GbaLevelCarver.RomEntryName));
            // A plausible different rider number in the filename must never override the resource identity.
            var path = Path.Combine(temp.FullName, "00_rider.chr.gba");
            File.WriteAllBytes(path, record);
            var source = new FileSystemAssetSource(path);
            var document = Parse(source, 93);
            var native = Assert.IsType<GbaDhjRiderNativeSource>(document.NativeSource);
            Assert.Equal(("Custom rider 19", 19, 138, 110, 0x135, 93),
                (document.Name, native.Rider.Index, native.Rider.Model.VertexCount, native.Rider.Model.FaceCount,
                    native.Skin.ResourceIndex, native.PoseClip));
            AssertMaterials(document, native.Skin, 42, 0x14B4, 7, 0x0C6E);

            var clip = Assert.Single(document.Animations);
            Assert.Equal("anim_93", clip.Name);
            var track = Assert.IsType<ModelMorphChannel>(clip.MorphChannel);
            Assert.Equal(25, track.KeyCount);
            Assert.True(track.TargetCount > 0);
            var exported = ModelExportService.Export(document, new MeshExportRequest
            {
                OutputDirectory = temp.FullName, OutputStem = "selected", Format = MeshOutputFormat.Glb
            });
            var saved = ModelRoot.Load(Assert.Single(exported.OutputPaths));
            Assert.Equal(clip.Name, Assert.Single(saved.LogicalAnimations).Name);
            Assert.All(saved.LogicalMeshes.SelectMany(m => m.Primitives),
                primitive => Assert.Equal(track.TargetCount, primitive.MorphTargetsCount));
            Assert.Single(saved.LogicalImages);

            Assert.Throws<InvalidDataException>(() => Parse(source, 94));
            record[8] ^= 1; // The record still looks like a raw resource, but no original rider owns it.
            File.WriteAllBytes(path, record);
            Assert.Throws<InvalidDataException>(() => Parse(source));
        }
        finally
        {
            TestDirectoryCleanup.Delete(temp.FullName, Path.GetTempPath(), prefix);
        }
    }

    private static void AssertMaterials(ModelDocument document, GbaDhjSkin.Skin skin, int firstIndex,
        ushort firstColour, int flatIndex, ushort flatColour)
    {
        // Independently read from the two original compressed 32×32 skin pages and their BGR555 palettes.
        Assert.Equal(firstIndex, (int)skin.Page[0]);
        Assert.Equal(firstColour, skin.Palette[firstIndex]);
        Assert.Equal(flatColour, skin.Palette[flatIndex]);
        var texture = Assert.Single(document.Textures);
        Assert.True(texture.NearestFilter);
        Assert.Contains(document.Materials, material => material.TextureIndex == 0 && material.AlphaMode == ModelAlphaMode.Mask);
        using var image = Png.Load<Rgba32>(Assert.IsType<byte[]>(texture.PngBytes));
        Assert.Equal((32, 32), (image.Width, image.Height));
        var decoded = new byte[32 * 32 * 4];
        image.CopyPixelDataTo(decoded);
        Assert.Equal(skin.ToRgba(), decoded);

        var flat = Assert.Single(document.Materials, m => m.Name.EndsWith($"_flat_{flatIndex:D2}", StringComparison.Ordinal));
        Assert.Null(flat.TextureIndex);
        var (r, g, b) = GbaDhjSkin.ToRgb(flatColour);
        var expected = new Vector4(ToLinear(r), ToLinear(g), ToLinear(b), 1);
        Assert.InRange(Vector4.Distance(flat.BaseColor, expected), 0f, 1e-5f);
    }

    private static float ToLinear(byte value)
    {
        var x = value / 255f;
        return x <= 0.04045f ? x / 12.92f : MathF.Pow((x + 0.055f) / 1.055f, 2.4f);
    }

    private static ModelDocument Parse(AssetSource source, int? clip = null) => new MeshModelParser().Parse(new MeshImportRequest
    {
        Source = source, SourceKind = ModelSourceKind.GbaModel, FileName = source.EntryName,
        OutputStem = "selected", GbaAnimationIndices = clip.HasValue ? [clip.Value] : null
    });

    private string RomPath()
    {
        var path = paths.FindSampleFile("Tony Hawk's Downhill Jam (2006-10-24, GBA - Final)",
            "Tony Hawk's Downhill Jam (USA).gba");
        Assert.SkipWhen(path is null, "Downhill Jam GBA cartridge unavailable.");
        return path;
    }
}
