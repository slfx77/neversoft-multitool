using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Vid1;
using NeversoftMultitool.Tests.Core.Formats.Video;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Playback;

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

    /// <summary>Original marker-read, malformed-header and cancellation failures retain the real file before its prepared owner.</summary>
    /// <param name="phase">The actual source boundary failing before a complete decoder exists.</param>
    [Theory]
    [InlineData("read")]
    [InlineData("parse")]
    [InlineData("cancel")]
    public async Task FailedAdmissionRetainsRealFileBeforePreparedInput(string phase)
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "broken.vid");
        var bytes = new byte[16];
        "VID1"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4), int.MaxValue);
        await File.WriteAllBytesAsync(path, bytes, token);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var readFailure = new IOException("Original VID1 marker read failed.");
        var canceledFailure = new OperationCanceledException("Original VID1 marker read canceled.", cancellation.Token);
        List<string> order = [];
        using var cursor = new Vid1ProviderTestFileStream(path)
        {
            ReadFailure = phase == "read" ? readFailure : null,
            AfterRead = phase == "cancel" ? _ =>
            {
                // Cancellation and this exact original exception belong to the synchronous read-completion boundary.
                cancellation.Cancel();
                throw canceledFailure;
            } : null,
            FailedDisposeAttempts = 2,
            OnDispose = _ => order.Add("file")
        };
        var preparedInput = new ArchiveVideoAdmissionStream([])
        {
            OnDispose = _ => order.Add("prepared")
        };
        var opens = 0;
        var provider = new Vid1MediaDecoderProvider(Vid1PosterOptionsFixture.Options(), _ =>
        {
            opens++;
            return cursor;
        });
        var chain = new DecodedMediaProviderChain([provider]);

        var failure = await Assert.ThrowsAnyAsync<Exception>(() => chain.OpenAsync(
            new MediaDecoderInput(path, "broken.vid"), preparedInput, cancellation.Token).AsTask());

        if (phase == "read")
        {
            Assert.Same(readFailure, failure);
        }
        else if (phase == "cancel")
        {
            Assert.Same(canceledFailure, failure);
            Assert.Equal(cancellation.Token, canceledFailure.CancellationToken);
        }
        else
        {
            Assert.IsType<InvalidDataException>(failure);
        }
        Assert.Equal(1, opens);
        Assert.Equal(2, cursor.DisposeAttempts);
        Assert.False(cursor.IsDisposed);
        Assert.Equal(0, preparedInput.DisposeAttempts);
        Assert.Same(cursor.DisposeFailure, failure.Data["Vid1MediaDecoderProvider.CleanupFailure"]);
        Assert.Same(cursor.DisposeFailure, failure.Data[DecodedMediaProviderChain.CleanupFailureDataKey]);
        var partial = Assert.IsAssignableFrom<IAsyncDisposable>(failure.Data[IMediaDecoderProvider.PartialDecoderDataKey]);
        if (phase == "parse")
        {
            Assert.IsType<MediaInputOwner>(partial);
        }
        else
        {
            Assert.Same(cursor, partial);
        }
        var retirement = Assert.IsAssignableFrom<IAsyncDisposable>(
            failure.Data[DecodedMediaProviderChain.RetirementDataKey]);

        await retirement.DisposeAsync();
        await retirement.DisposeAsync();

        string[] expectedOrder = ["file", "file", "file", "prepared"];
        Assert.Equal(expectedOrder, order);
        Assert.Equal(3, cursor.DisposeAttempts);
        Assert.True(cursor.IsDisposed);
        Assert.Equal(1, preparedInput.DisposeAttempts);
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(bytes.Length, exclusive.Length);
    }

    /// <summary>A failed early decline preserves the same real file for explicit retry instead of losing it before a decoder exists.</summary>
    /// <param name="length">An incomplete marker or a complete unrelated marker.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(16)]
    public async Task DeclineCloseFailureRetainsExactFileForRetry(int length)
    {
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "unrelated.bin");
        await File.WriteAllBytesAsync(path, new byte[length], TestContext.Current.CancellationToken);
        using var cursor = new Vid1ProviderTestFileStream(path) { FailedDisposeAttempts = 2 };
        var provider = new Vid1MediaDecoderProvider(Vid1PosterOptionsFixture.Options(), _ => cursor);

        var failure = await Assert.ThrowsAsync<IOException>(() => provider.TryOpenAsync(
            new MediaDecoderInput(path, "unrelated.bin"), TestContext.Current.CancellationToken).AsTask());

        Assert.Same(cursor.DisposeFailure, failure);
        Assert.Same(cursor.DisposeFailure, failure.Data["Vid1MediaDecoderProvider.CleanupFailure"]);
        Assert.Same(cursor, failure.Data[IMediaDecoderProvider.PartialDecoderDataKey]);
        Assert.Equal(2, cursor.DisposeAttempts);
        Assert.False(cursor.IsDisposed);
        var retirement = Assert.IsAssignableFrom<IAsyncDisposable>(failure.Data[IMediaDecoderProvider.PartialDecoderDataKey]);
        await retirement.DisposeAsync();
        await retirement.DisposeAsync();
        Assert.Equal(3, cursor.DisposeAttempts);
        Assert.True(cursor.IsDisposed);
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(length, exclusive.Length);
    }

    /// <summary>Both incomplete and unrelated inputs decline only after their original file closes successfully.</summary>
    /// <param name="length">The original generated input extent.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(16)]
    public async Task CleanDeclineClosesOriginalFileOnce(int length)
    {
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "unrelated.bin");
        await File.WriteAllBytesAsync(path, new byte[length], TestContext.Current.CancellationToken);
        using var cursor = new Vid1ProviderTestFileStream(path);
        var provider = new Vid1MediaDecoderProvider(Vid1PosterOptionsFixture.Options(), _ => cursor);

        Assert.Null(await provider.TryOpenAsync(new MediaDecoderInput(path, "unrelated.bin"),
            TestContext.Current.CancellationToken));

        Assert.Equal(1, cursor.DisposeAttempts);
        Assert.True(cursor.IsDisposed);
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(length, exclusive.Length);
    }

    /// <summary>Successful admission retains the real SafeFileHandle through first-frame readiness until normal retirement.</summary>
    [Fact]
    public async Task SuccessTransfersRealHandleThroughFirstFrameAndRetirement()
    {
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "prepared.bin");
        await File.WriteAllBytesAsync(path, Vid1DecodedMediaTestFixture.IntraVideo(), TestContext.Current.CancellationToken);
        using var cursor = new Vid1ProviderTestFileStream(path);
        var provider = new Vid1MediaDecoderProvider(Vid1PosterOptionsFixture.Options(), _ => cursor);
        var decoder = await provider.TryOpenAsync(new MediaDecoderInput(path, "atvi.vid"),
            TestContext.Current.CancellationToken);
        Assert.NotNull(decoder);
        Assert.Equal(0, cursor.DisposeAttempts);
        Vid1PosterOptionsFixture.AssertColor(Assert.IsType<VideoFrame>(
            await decoder.ReadVideoAsync(TestContext.Current.CancellationToken)).Image, 130, 130, 130);
        await decoder.DisposeAsync();
        await decoder.DisposeAsync();
        Assert.Equal(1, cursor.DisposeAttempts);
        Assert.True(cursor.IsDisposed);
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True(exclusive.Length > 0);
    }

}
