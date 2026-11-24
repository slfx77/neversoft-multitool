// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Thps2PsxDeckTests(TestPaths paths)
{
    [CorpusFact]
    public void EveryOriginalBoardUsesItsOwnFirstGraphicAndKeepsItsOtherMaterials()
    {
        var exe = paths.FindSampleFile("Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)",
            Thps2PsxRoster.ExecutableName);
        Assert.SkipWhen(exe is null, "The US THPS2 PlayStation install is unavailable.");
        var roster = Thps2PsxRoster.Read(File.ReadAllBytes(exe));
        uint[] undersides = [0x3FB86DC4, 0x8DACF8D4, 0xEF2DA1FA, 0xD1A1F317, 0xD181AFB3, 0xAB83C6C5,
            0x698CD50D, 0xD41352C2, 0x54D29958, 0xE954F144, 0x190F5BD4, 0x2822BF0C, 0xAA054A9A,
            0xFB7CFA8B, 0xD41352C2, 0x2996CD6C];
        Assert.Equal(undersides.Length, roster.Count);
        byte[] original = [1, 2, 3];
        for (var i = 0; i < roster.Count; i++)
        {
            var skater = roster[i];
            var disc = Path.Combine(Path.GetDirectoryName(exe)!, "CD");
            var modelPath = FileSystemAssetSource.FindRelativeFile(disc, skater.GameplayFile);
            Assert.NotNull(modelPath);
            var source = new FileSystemAssetSource(modelPath);
            var data = source.ReadBytes();
            var model = Assert.IsType<PsxMeshFile>(PsxMeshFile.Parse(data));
            var provider = Thps2PsxDeck.Bind(data, model, source, skater, _ => original);
            var names = model.Meshes.SelectMany(m => m.Faces).Where(f => f.IsTextured)
                .Select(f => f.TextureHash).Distinct().ToArray();
            Assert.Contains(undersides[i], names);
            foreach (var other in names.Where(n => n != undersides[i]))
                Assert.Same(original, provider(other));

            using var image = Image.Load<Rgba32>(provider(undersides[i])!);
            Assert.Equal((32, 64), (image.Width, image.Height));
            // Same target hash on Mullen and Carrera, different authored artwork.
            if (skater.Index is 0 or 7 or 18)
            {
                var expected = skater.Index switch
                {
                    0 => new Rgba32(115, 115, 106, 253),
                    7 => new Rgba32(16, 16, 16, 253),
                    _ => new Rgba32(65, 65, 65, 253),
                };
                Assert.Equal(expected, image[10, 14]);
            }
        }
    }

    [Fact]
    public void BitmapUploadPreservesTheTransparentKeyAndQuantizedBlackStp()
    {
        const int pixels = 54 + 3 * 4;
        var bitmap = new byte[pixels + 32 * 64];
        "BM"u8.CopyTo(bitmap);
        void Set(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bitmap.AsSpan(offset), value);
        Set(10, pixels);
        Set(14, 40);
        Set(18, 32);
        Set(22, 64);
        Set(26, 0x00080001);
        Set(46, 3);
        bitmap[54] = 248;
        bitmap[56] = 250;
        bitmap[58] = 3;
        bitmap[62] = 255;
        bitmap[pixels] = 2;
        bitmap[pixels + 63 * 32 + 1] = 1;
        var rgba = Thps2PsxDeck.ReadPaletteBitmap(bitmap, 32, 64);
        Assert.Equal(new byte[] { 0, 0, 0, 0, 0, 0, 0, 254 }, rgba[..8]);
        Assert.Equal(new byte[] { 0, 0, 255, 253 }, rgba[(63 * 32 * 4)..(63 * 32 * 4 + 4)]);
        bitmap[pixels] = 3;
        Assert.Throws<InvalidDataException>(() => Thps2PsxDeck.ReadPaletteBitmap(bitmap, 32, 64));
    }
}
