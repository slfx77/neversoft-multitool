using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Vid1;
using NeversoftMultitool.Tests.Core.Formats.Video;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Vid1;

/// <summary>Checks byte recognition and original filename context without external audio conversion.</summary>
public sealed class Vid1MediaDecoderProviderTests
{
    /// <summary>Preparation renaming must not change the established original-basename variant override.</summary>
    [Theory]
    [InlineData("atvi.vid", Vid1VideoVariant.ThawAtvi)]
    [InlineData("INTRO.VID", Vid1VideoVariant.ThawLongForm)]
    public async Task OriginalNameDeterminesVariantAfterPreparedFileRenaming(string originalName, Vid1VideoVariant expected)
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "prepared.bin");
        await File.WriteAllBytesAsync(path, Vid1DecodedMediaTestFixture.IntraVideo(), token);
        var provider = new Vid1MediaDecoderProvider(Vid1PosterOptionsFixture.Options());

        var opened = await provider.TryOpenAsync(new MediaDecoderInput(path, originalName), token);
        Assert.NotNull(opened);
        await using (opened)
        {
            var track = Assert.Single(opened.Description.Tracks);
            Assert.Equal(DecodedMediaKind.Video, track.Kind);
            Assert.Equal("vid1", track.Codec);
            Assert.Equal(expected.ToString(), track.Revision);
            Vid1PosterOptionsFixture.AssertColor(Assert.IsType<VideoFrame>(await opened.ReadVideoAsync(token)).Image,
                130, 130, 130);
        }

        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True(exclusive.Length > 0);
    }

    /// <summary>A recognized broken VID1 cannot be mistaken for an unrelated format eligible for provider fallback.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProviderSeparatesUnrecognizedBytesFromBrokenVid1(bool recognized)
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "candidate.vid");
        var bytes = new byte[16];
        if (recognized)
        {
            "VID1"u8.CopyTo(bytes);
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4), int.MaxValue);
        }

        await File.WriteAllBytesAsync(path, bytes, token);
        var provider = new Vid1MediaDecoderProvider(Vid1PosterOptionsFixture.Options());
        var input = new MediaDecoderInput(path, "candidate.vid");
        if (recognized)
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => provider.TryOpenAsync(input, token).AsTask());
        }
        else
        {
            Assert.Null(await provider.TryOpenAsync(input, token));
        }

        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(bytes.Length, exclusive.Length);
    }

    /// <summary>Precancellation preserves the caller token and wins over opening an unavailable prepared file.</summary>
    [Fact]
    public async Task PreCanceledOpenDoesNotTouchPreparedPath()
    {
        using var directory = new VideoConversionTestDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        var path = Path.Combine(directory.Path, "absent.vid");
        var provider = new Vid1MediaDecoderProvider(Vid1PosterOptionsFixture.Options());

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.TryOpenAsync(
            new MediaDecoderInput(path, "atvi.vid"), cancellation.Token).AsTask());

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.False(File.Exists(path));
    }
}
