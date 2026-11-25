// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.XbxScene;

public sealed class Thug2XbxParkArtworkTests
{
    private static readonly byte[] OriginalPixels =
    [
        255, 0, 0, 0, 0, 255, 0, 255, 0, 0, 255, 255, 255, 255, 255, 255,
        0, 0, 0, 255, 255, 255, 0, 255, 0, 255, 255, 255, 255, 0, 255, 255
    ];
    private static readonly byte[] ReducedPixels = [85, 170, 0, 191, 127, 127, 255, 255];
    private static readonly byte[] UprightPixels =
    [
        0, 0, 0, 255, 255, 255, 0, 255, 0, 255, 255, 255, 255, 0, 255, 255,
        255, 0, 0, 0, 0, 255, 0, 255, 0, 0, 255, 255, 255, 255, 255, 255
    ];
    private static readonly byte[] MortonIndices = [0, 1, 4, 5, 2, 3, 6, 7];

    [Theory]
    [InlineData(false, 4)]
    [InlineData(true, 4)]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    public void RawAndPalettedImagesReverseStoredRowsAndKeepChannelsAlphaAndAspect(bool paletted, int pixels)
    {
        var bytes = ImageBytes(paletted);
        var original = bytes.ToArray();
        var source = new MemorySource(bytes);
        var result = Thug2XbxParkArtwork.Read(source, pixels, TestContext.Current.CancellationToken);
        Assert.Equal((pixels, pixels / 2), (result.Width, result.Height));
        // Four-pixel reduction ignores the hidden red texel and truncates the independent box averages.
        Assert.Equal(pixels == 4 ? UprightPixels : ReducedPixels, result.Pixels.ToArray());
        Assert.Equal(original, bytes);
        Assert.Equal(1, source.OpenCount);
        Assert.Equal(1, source.DisposeCount);
    }

    [Fact]
    public void MalformedArtworkRetiresItsReadCursor()
    {
        var source = new MemorySource(ImageBytes(false)[..32]);
        Assert.Throws<InvalidDataException>(() =>
            Thug2XbxParkArtwork.Read(source, 96, TestContext.Current.CancellationToken));
        Assert.Equal(1, source.DisposeCount);
    }

    [Fact]
    public void OversizedArtworkIsRefusedBeforePayloadReading()
    {
        var source = new MemorySource(ImageBytes(false), oversized: true);
        Assert.Throws<NotSupportedException>(() =>
            Thug2XbxParkArtwork.Read(source, 96, TestContext.Current.CancellationToken));
        Assert.Equal(0, source.ReadCount);
        Assert.Equal(1, source.DisposeCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancellationNeverPublishesAndRetiresAnyOpenedCursor(bool afterOpening)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var source = new MemorySource(ImageBytes(false)) { Opened = afterOpening ? cancellation.Cancel : null };
        if (!afterOpening) cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => Thug2XbxParkArtwork.Read(source, 96, cancellation.Token));
        Assert.Equal(afterOpening ? 1 : 0, source.OpenCount);
        Assert.Equal(afterOpening ? 1 : 0, source.DisposeCount);
    }

    private static byte[] ImageBytes(bool paletted)
    {
        var bytes = new byte[32 + OriginalPixels.Length + (paletted ? 8 : 0)];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, 2);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(24), 4);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(26), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(28), paletted ? 32u : 0u);
        for (var pixel = 0; pixel < 8; pixel++)
        {
            var offset = pixel * 4;
            bytes[32 + offset] = OriginalPixels[offset + 2];
            bytes[33 + offset] = OriginalPixels[offset + 1];
            bytes[34 + offset] = OriginalPixels[offset];
            bytes[35 + offset] = OriginalPixels[offset + 3];
        }
        if (paletted) MortonIndices.CopyTo(bytes, 64);
        return bytes;
    }

    private sealed class MemorySource(byte[] bytes, bool oversized = false) : AssetSource
    {
        internal int OpenCount { get; private set; }
        internal int DisposeCount { get; private set; }
        internal int ReadCount { get; private set; }
        internal Action? Opened { get; init; }
        public override string DisplayName => EntryName;
        public override string EntryName => "loadscrn_selected.img.xbx";
        public override byte[] ReadBytes() => throw new InvalidOperationException("Artwork must use its bounded cursor.");
        public override Stream OpenRead(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            OpenCount++;
            Opened?.Invoke();
            return new CursorStream(bytes, oversized, () => DisposeCount++, () => ReadCount++);
        }
        public override bool CompanionExists(string nameWithExtension) => false;
        public override byte[]? TryReadCompanion(string nameWithExtension) => null;
        public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
            IReadOnlyList<string>? subdirs = null) => null;
    }

    private sealed class CursorStream(byte[] bytes, bool oversized, Action disposed, Action read)
        : MemoryStream(bytes, writable: false)
    {
        public override long Length => oversized ? 4 * 1024 * 1024 + 1 : base.Length;
        public override int Read(Span<byte> buffer)
        {
            read();
            return base.Read(buffer);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) disposed();
            base.Dispose(disposing);
        }
    }
}
