using NeversoftMultitool.Core.Formats.Gbc;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Art = NeversoftMultitool.Core.Formats.Gbc.GbcThps2SpriteArtService;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed partial class GbcThps2SpriteArtServiceTests
{
    [Fact]
    public void ExplicitVramRenderingMatchesAll5275SourceRastersAnd33MixedArtTemplates()
    {
        var catalog = Catalog();
        using var golden = Golden("GbcThps2Sprites.json");
        var vram = Enumerable.Repeat((byte)0xA7, Art.VramBytes).ToArray();
        var count = 0;
        foreach (var context in catalog.Contexts)
        {
            var palette = catalog.ReadPalette(context.CharacterIndex);
            foreach (var frame in context.Frames)
            {
                catalog.ReadDecodedArt(context.Index, frame.Index).CopyTo(vram, 0);
                using var image = GbcRasterOracle.Image(catalog.RenderFrameFromVram(context.Index, frame.Index, vram, palette,
                    TestContext.Current.CancellationToken));
                Assert.Equal(golden.RootElement.GetProperty("bodyFrames")[context.Index]
                    .GetProperty("frames")[frame.Index].GetProperty("rgbaSha256").GetString(), RasterHash(image));
                count++;
            }
        }

        Assert.Equal(5275, count);
        using var mixed = Golden("GbcThps2SpriteVram.json");
        Assert.Equal(GbcThps2SpriteCatalog.SupportedSha256, mixed.RootElement.GetProperty("romSha256").GetString());
        Assert.Equal(mixed.RootElement.GetProperty("sourceFixtureSha256").GetString(),
            Hash(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps2Sprites.json"))));
        foreach (var row in mixed.RootElement.GetProperty("cases").EnumerateArray())
        {
            Bytes(row, "artHex").CopyTo(vram, 0);
            using var image = GbcRasterOracle.Image(catalog.RenderFrameFromVram(row.GetProperty("contextIndex").GetInt32(),
                row.GetProperty("templateIndex").GetInt32(), vram, Bytes(row, "paletteHex"),
                TestContext.Current.CancellationToken));
            Assert.Equal(row.GetProperty("rgbaSha256").GetString(), RasterHash(image));
        }

        Assert.Equal(33, mixed.RootElement.GetProperty("cases").GetArrayLength());
    }

    [Fact]
    public void RequestedQueuedAndPreparedFramesRetainOldPixelsUntilExplicitSubmission()
    {
        var catalog = Catalog();
        var service = Fresh(catalog);
        var palette = catalog.ReadPalette(0);
        var vram = Art.MaterializeVram(new byte[Art.VramBytes], []);
        service.RequestArt(0, 0);
        service.ServiceArt();
        service.PrepareTransfer();
        using (var blank = GbcRasterOracle.Image(catalog.RenderFrameFromVram(0, 0, vram.CopyBytes(), palette)))
        {
            Assert.Equal(Hash(new byte[32 * 32 * 4]), RasterHash(blank));
        }

        vram = Art.MaterializeVram(vram, service.SubmitTransfer().Transfers);
        var first = vram;
        using var golden = Golden("GbcThps2Sprites.json");
        var frames = golden.RootElement.GetProperty("bodyFrames")[0].GetProperty("frames");
        using (var applied = GbcRasterOracle.Image(catalog.RenderFrameFromVram(0, 0, vram.CopyBytes(), palette)))
        {
            Assert.Equal(frames[0].GetProperty("rgbaSha256").GetString(), RasterHash(applied));
        }

        service.RequestArt(1, 0);
        var accepted = service.ServiceArt();
        Assert.Equal(1, accepted.State.AppliedFrame);
        vram = Art.MaterializeVram(vram, accepted.Transfers);
        vram = Art.MaterializeVram(vram, service.PrepareTransfer().Transfers);
        Assert.Equal(first.Sha256, vram.Sha256);
        Assert.Equal(0, Assert.Single(Assert.Single(vram.CompleteUploads).SourceOwnership.Aliases).FrameIndex);
        using var mixed = Golden("GbcThps2SpriteVram.json");
        using (var pending = GbcRasterOracle.Image(catalog.RenderFrameFromVram(0, 1, vram.CopyBytes(), palette)))
        {
            Assert.Equal(mixed.RootElement.GetProperty("cases")[0].GetProperty("rgbaSha256").GetString(),
                RasterHash(pending));
            Assert.NotEqual(frames[1].GetProperty("rgbaSha256").GetString(), RasterHash(pending));
        }

        vram = Art.MaterializeVram(vram, service.SubmitTransfer().Transfers);
        using var updated = GbcRasterOracle.Image(catalog.RenderFrameFromVram(0, 1, vram.CopyBytes(), palette));
        Assert.Equal(frames[1].GetProperty("rgbaSha256").GetString(), RasterHash(updated));
        Assert.Equal(1, Assert.Single(Assert.Single(vram.CompleteUploads).SourceOwnership.Aliases).FrameIndex);
        Assert.Equal(catalog.Contexts[0].Frames[0].Art.DecodedSha256, Hash(first.CopyBytes()[..512]));
    }

    [Fact]
    public void MaterializedTransfersPreserveBanksUnwrittenBytesAndSourceIdentityBoundaries()
    {
        var catalog = Catalog();
        var seed = Enumerable.Range(0, Art.VramBytes).Select(i => (byte)(i * 37 + 11)).ToArray();
        var original = (byte[])seed.Clone();
        var bankZero = Transfer(0, 0, 0);
        var bankOne = Transfer(1, 1, 0);
        var vram = Art.MaterializeVram(seed, [bankZero, bankOne]);
        Assert.Equal(original, seed);
        var expected = (byte[])seed.Clone();
        bankZero.Bytes.ToArray().CopyTo(expected, 0);
        bankOne.Bytes.ToArray().CopyTo(expected, 8192);
        Assert.Equal(expected, vram.Data);
        Assert.Equal(2, vram.CompleteUploads.Count);
        Assert.Equal(new byte[] { 0, 1 }, vram.CompleteUploads.Select(item => item.VramBank));

        var replacement = Transfer(0, 0, 1);
        var updated = Art.MaterializeVram(vram, [replacement]);
        Assert.Equal(expected, vram.Data);
        Assert.Equal(2, updated.CompleteUploads.Count);
        Assert.Same(bankOne, updated.CompleteUploads[0]);
        Assert.Same(replacement, updated.CompleteUploads[1]);
        var copy = updated.CopyBytes();
        copy[0] ^= 0xFF;
        Assert.NotEqual(copy[0], updated.Data[0]);

        // Raw native restoration cannot identify this compressed buffer's former logical owner.
        var unknown = Transfer(0, 1, 0, true);
        var restored = Art.MaterializeVram(updated, [unknown]);
        Assert.Empty(restored.CompleteUploads.Single(item => item.VramBank == 0).SourceOwnership.Aliases);
        Assert.Equal(bankOne.Bytes, restored.CopyBytes().AsSpan(0, 512).ToArray());
        return;

        Art.Transfer Transfer(byte bank, byte mode, byte frame, bool nativeRestore = false)
        {
            var service = Fresh(catalog);
            var control = service.CaptureState().CopyNativeControl();
            control[115] = bank;
            service.RestoreNativeState(control, new byte[512], new byte[2048]);
            service.RequestArt(frame, mode);
            var completed = false;
            for (var call = 0; call < 16; call++)
            {
                var result = service.ServiceArt();
                if (result.State.NativeControl[40] == 0)
                {
                    completed = true;
                    break;
                }
            }

            Assert.True(completed);
            service.PrepareTransfer();
            if (nativeRestore)
            {
                var snapshot = service.CaptureState();
                service.RestoreNativeState(snapshot.CopyNativeControl(), snapshot.CopyOutput(), snapshot.CopyHistory());
            }

            var transfer = Assert.Single(service.SubmitTransfer().Transfers);
            Assert.Equal(bank, transfer.VramBank);
            return transfer;
        }
    }

    [Fact]
    public void VramAndRasterBoundsFailWithoutChangingInputs()
    {
        var catalog = Catalog();
        var service = Fresh(catalog);
        service.RequestArt(0, 0);
        service.ServiceArt();
        service.PrepareTransfer();
        var transfer = Assert.Single(service.SubmitTransfer().Transfers);
        var vram = Art.MaterializeVram(new byte[Art.VramBytes], [transfer]);
        var expected = vram.CopyBytes();
        Assert.Throws<ArgumentException>(() => Art.MaterializeVram(new byte[8192], []));
        Assert.Throws<InvalidDataException>(() => Art.MaterializeVram(vram, Enumerable.Repeat(transfer, 4097)));
        Assert.Throws<OperationCanceledException>(() => Art.MaterializeVram(vram, [transfer], new(true)));
        Assert.Throws<ArgumentNullException>(() => Art.MaterializeVram(vram, [null!]));
        Assert.Equal(expected, vram.Data);
        Assert.Throws<ArgumentException>(() => catalog.RenderFrameFromVram(0, 0, new byte[8192], new byte[64]));
        Assert.Throws<ArgumentException>(() => catalog.RenderFrameFromVram(0, 0, expected, new byte[63]));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.RenderFrameFromVram(0, 124, expected, new byte[64]));
        Assert.Throws<OperationCanceledException>(() => catalog.RenderFrameFromVram(0, 0, expected, new byte[64], new(true)));
        Assert.Equal(expected, vram.Data);
    }

    private static string RasterHash(Image<Rgba32> image)
    {
        var bytes = new byte[image.Width * image.Height * 4];
        image.CopyPixelDataTo(bytes);
        return Hash(bytes);
    }
}
