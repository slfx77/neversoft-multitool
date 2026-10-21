using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Playback;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Distinguishes byte-based STR admission from recognized corruption and preserves prepared-file ownership.</summary>
public sealed class StrMediaDecoderProviderTests
{
    /// <summary>A borrowed native sample keeps its decoder, staged bytes and original prerequisites alive until drained.</summary>
    [Fact]
    public async Task SharedSessionDrainsSamplesBeforeRetiringArchiveStage()
    {
        var token = TestContext.Current.CancellationToken;
        var stage = ArchiveVideoTempFile.Write("StrPlaybackTest", "intro.str",
            StrDecodedMediaTestFixture.Video(audio: false));
        var path = stage.Path;
        var providers = new DecodedMediaProviderChain([new StrMediaDecoderProvider()]);
        var decoder = await providers.OpenAsync(new MediaDecoderInput(path, "intro.str"),
            new MediaInputOwner(stage), token);
        await using var session = new DecodedMediaSession(decoder);
        await using var sample = await session.ReadVideoAsync(token);
        Assert.NotNull(sample);
        var retirement = session.DisposeAsync().AsTask();
        Assert.False(retirement.IsCompleted);
        Assert.True(File.Exists(path));
        await sample.DisposeAsync();
        await retirement.WaitAsync(token);
        Assert.False(File.Exists(path));
        Assert.False(Directory.Exists(Path.GetDirectoryName(path)));
    }

    /// <summary>Original and prepared extensions do not replace recognition of raw or RIFF STR bytes.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RenamedValidInputOpensAndRetainsPreparedFileUntilDecoderDisposal(bool riff)
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "prepared.bin");
        await File.WriteAllBytesAsync(path, StrDecodedMediaTestFixture.Video(audio: false, riff: riff), token);
        var provider = new StrMediaDecoderProvider();
        Assert.Equal("neversoft-str", provider.Id);
        var decoder = await provider.TryOpenAsync(new MediaDecoderInput(path, "renamed.dat"), token);
        Assert.NotNull(decoder);
        await using (decoder)
        {
            var frame = Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token));
            StrDecodedMediaTestFixture.AssertColor(frame.Image, 128);
            Assert.True(File.Exists(path));
        }

        Assert.True(File.Exists(path));
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True(exclusive.Length > 0);
    }

    /// <summary>Recognized damaged input fails rather than falling through; unrelated bytes alone may decline.</summary>
    [Theory]
    [InlineData("unrelated")]
    [InlineData("no-complete-frame")]
    [InlineData("unaligned-layout")]
    [InlineData("invalid-xa")]
    public async Task AdmissionSeparatesUnrecognizedBytesFromRecognizedCorruption(string scenario)
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "candidate.str");
        var data = AdmissionBytes(scenario);
        await File.WriteAllBytesAsync(path, data, token);
        var provider = new StrMediaDecoderProvider();
        var input = new MediaDecoderInput(path, "candidate.str");
        if (scenario == "unrelated")
        {
            Assert.Null(await provider.TryOpenAsync(input, token));
        }
        else
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => provider.TryOpenAsync(input, token).AsTask());
        }

        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(data.Length, exclusive.Length);
    }

    /// <summary>Precancellation preserves the caller token before opening even an unavailable prepared path.</summary>
    [Fact]
    public async Task PreCanceledProviderDoesNotAttemptPreparedFileOpen()
    {
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "not-created.str");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        var provider = new StrMediaDecoderProvider();

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.TryOpenAsync(
            new MediaDecoderInput(path, "not-created.str"), cancellation.Token).AsTask());

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.False(File.Exists(path));
    }

    /// <summary>Failed admission preserves the original error and retains the cursor ahead of its prepared-file owner.</summary>
    /// <param name="phase">The actual read, recognized layout or synchronous cancellation failure boundary.</param>
    [Theory]
    [InlineData("read")]
    [InlineData("parse")]
    [InlineData("cancel")]
    public async Task FailedAdmissionRetainsOriginalAndRetriesBeforePreparedInput(string phase)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var readFailure = new IOException("Original STR read failed.");
        var canceledFailure = new OperationCanceledException("Original STR read canceled.", cancellation.Token);
        List<string> order = [];
        var cursor = new ArchiveVideoAdmissionStream(AdmissionBytes("unaligned-layout"))
        {
            ReadFailure = phase == "read" ? readFailure : null,
            AfterFirstRead = phase == "cancel" ? () =>
            {
                // The cancellation and original throw must occur inside this synchronous read boundary.
                cancellation.Cancel();
                throw canceledFailure;
            } : null,
            FailedDisposeAttempts = 2,
            OnDispose = _ => order.Add("cursor")
        };
        var preparedInput = new ArchiveVideoAdmissionStream([])
        {
            OnDispose = _ => order.Add("prepared")
        };
        var opens = 0;
        var provider = new StrMediaDecoderProvider(_ =>
        {
            opens++;
            return cursor;
        });
        var chain = new DecodedMediaProviderChain([provider]);

        var failure = await Assert.ThrowsAnyAsync<Exception>(() => chain.OpenAsync(
            new MediaDecoderInput(Path.GetFullPath("unused-prepared.str"), "original.str"), preparedInput,
            cancellation.Token).AsTask());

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
            var malformed = Assert.IsType<InvalidDataException>(failure);
            Assert.Equal("Recognized STR input has an incomplete or invalid sector layout.", malformed.Message);
        }
        Assert.Equal(1, opens);
        Assert.Equal(2, cursor.DisposeAttempts);
        Assert.False(cursor.IsDisposed);
        Assert.Equal(0, preparedInput.DisposeAttempts);
        Assert.Same(cursor.DisposeFailure, failure.Data["StrMediaDecoderProvider.CleanupFailure"]);
        Assert.Same(cursor.DisposeFailure, failure.Data[DecodedMediaProviderChain.CleanupFailureDataKey]);
        Assert.IsType<MediaInputOwner>(failure.Data[IMediaDecoderProvider.PartialDecoderDataKey]);
        var retirement = Assert.IsAssignableFrom<IAsyncDisposable>(
            failure.Data[DecodedMediaProviderChain.RetirementDataKey]);

        await retirement.DisposeAsync();
        await retirement.DisposeAsync();

        string[] expectedOrder = ["cursor", "cursor", "cursor", "prepared"];
        Assert.Equal(expectedOrder, order);
        Assert.Equal(3, cursor.DisposeAttempts);
        Assert.True(cursor.IsDisposed);
        Assert.Equal(1, preparedInput.DisposeAttempts);
        Assert.True(preparedInput.IsDisposed);
    }

    /// <summary>Unrecognized bytes do not authorize a successful decline until the provider's own cursor retires.</summary>
    [Fact]
    public async Task DeclinedInputCloseFailureRetainsCursorForExplicitRetry()
    {
        var cursor = new ArchiveVideoAdmissionStream(new byte[16]) { FailedDisposeAttempts = 1 };
        var provider = new StrMediaDecoderProvider(_ => cursor);

        var failure = await Assert.ThrowsAsync<IOException>(() => provider.TryOpenAsync(
            new MediaDecoderInput(Path.GetFullPath("unused-prepared.str"), "unrelated.dat"),
            TestContext.Current.CancellationToken).AsTask());

        Assert.Same(cursor.DisposeFailure, failure);
        Assert.Equal(1, cursor.DisposeAttempts);
        Assert.False(cursor.IsDisposed);
        var retirement = Assert.IsType<MediaInputOwner>(failure.Data[IMediaDecoderProvider.PartialDecoderDataKey]);
        await retirement.DisposeAsync();
        await retirement.DisposeAsync();
        Assert.Equal(2, cursor.DisposeAttempts);
        Assert.True(cursor.IsDisposed);
    }

    /// <summary>Successful construction transfers the original cursor without changing first-frame decoding.</summary>
    [Fact]
    public async Task SuccessfulAdmissionTransfersCursorThroughFirstFrameAndRetirement()
    {
        var cursor = new ArchiveVideoAdmissionStream(StrDecodedMediaTestFixture.Video(audio: false));
        var provider = new StrMediaDecoderProvider(_ => cursor);
        var decoder = await provider.TryOpenAsync(new MediaDecoderInput(Path.GetFullPath("unused-prepared.str"), "intro.str"),
            TestContext.Current.CancellationToken);
        Assert.NotNull(decoder);
        Assert.Equal(0, cursor.DisposeAttempts);
        var frame = Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(TestContext.Current.CancellationToken));
        StrDecodedMediaTestFixture.AssertColor(frame.Image, 128);
        await decoder.DisposeAsync();
        await decoder.DisposeAsync();
        Assert.Equal(1, cursor.DisposeAttempts);
        Assert.True(cursor.IsDisposed);
    }

    /// <summary>Builds one bounded recognizable corruption or unrelated payload for provider admission.</summary>
    private static byte[] AdmissionBytes(string scenario)
    {
        if (scenario == "unrelated")
        {
            return new byte[2336];
        }

        if (scenario == "no-complete-frame")
        {
            return StrStreamTestFixture.Video(0, count: 2);
        }

        var bytes = StrDecodedMediaTestFixture.Video();
        if (scenario == "unaligned-layout")
        {
            return [.. bytes, 0x99];
        }

        Assert.Equal("invalid-xa", scenario);
        bytes[2336 + 7] ^= 0x04; // Break only the repeated coding field in the first audio subheader.
        return bytes;
    }
}
