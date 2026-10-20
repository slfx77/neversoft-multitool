using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Audio;
using Slfx77.Multitool.Media.Playback;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Verifies the real DSP provider delegates timing and ownership to Shared without filename-based admission.</summary>
public sealed class DspMediaDecoderProviderTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ExtensionlessContentUsesSharedDecoderWithIndependentAnalysisCursor()
    {
        using var scratch = new CompressedAudioCancellationDirectory();
        var path = Path.Combine(scratch.Path, "fallwater");
        var bytes = DspAudioSourceTests.BuildData();
        await File.WriteAllBytesAsync(path, bytes, Token);
        var provider = new DspMediaDecoderProvider();
        var input = new MediaDecoderInput(path, "duplicate.anything");
        await using var playback = Assert.IsType<PcmDecodedMediaDecoder>(await provider.TryOpenAsync(input, Token));
        await using var analysis = Assert.IsType<PcmDecodedMediaDecoder>(await provider.TryOpenAsync(input, Token));
        Assert.Equal(MediaSampleTime.FromFrames(29, 32000), playback.Description.Duration);
        Assert.Equal(DecodedMediaSeekKind.Replay, playback.Description.SeekKind);
        var first = new float[1];
        var all = new float[40];
        Assert.Equal(new DecodedAudioReadResult(0, 1, TimeSpan.Zero), await playback.ReadAudioAsync(first, Token));
        Assert.Equal(29, (await analysis.ReadAudioAsync(all, Token)).FrameCount);
        Assert.Equal(DspAudioSourceTests.LiteralPcm().Select(value => value / 32768f), all.AsSpan(0, 29).ToArray());
        Assert.Equal(new DecodedAudioReadResult(1, 1, MediaSampleTime.FromFrames(1, 32000)),
            await playback.ReadAudioAsync(first, Token));
        Assert.Equal(-6 / 32768f, first[0]);
        Assert.Equal(await ((IAudioAnalysisIdentityProvider)playback).GetAnalysisIdentityAsync(Token),
            await ((IAudioAnalysisIdentityProvider)analysis).GetAnalysisIdentityAsync(Token));
        var end = playback.Description.Duration!.Value;
        Assert.Equal(new DecodedMediaPosition(end, playback.Selection),
            await playback.SeekAsync(new DecodedMediaSeekRequest(end, playback.Selection), Token));
        Assert.Equal(0, (await playback.ReadAudioAsync(first, Token)).FrameCount);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path, Token));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(96)]
    public async Task UnrecognizedContentDeclinesOnlyAfterClosingItsOwnHandle(int size)
    {
        using var stream = new DspAudioSourceTests.ObservedStream(new byte[size]);
        var provider = new DspMediaDecoderProvider(_ => stream);

        Assert.Null(await provider.TryOpenAsync(new MediaDecoderInput(Path.GetFullPath("unused"), "claimed.dsp"), Token));

        Assert.True(stream.Closed);
        Assert.Equal(1, stream.CloseAttempts);
    }

    [Theory]
    [InlineData("extent")]
    [InlineData("initial")]
    [InlineData("late")]
    [InlineData("trailing")]
    public async Task CoherentHeaderCorruptionCannotBecomeCleanProviderDecline(string mutation)
    {
        var bytes = DspAudioSourceTests.BuildData();
        switch (mutation)
        {
            case "extent": Array.Resize(ref bytes, bytes.Length - 1); break;
            case "initial": bytes[0x3F] = 1; break;
            case "late": bytes[112] = 0x80; break;
            case "trailing": Array.Resize(ref bytes, bytes.Length + 1); break;
        }
        using var stream = new DspAudioSourceTests.ObservedStream(bytes) { MaximumRead = 3 };
        var provider = new DspMediaDecoderProvider(_ => stream);

        await Assert.ThrowsAsync<InvalidDataException>(() => provider.TryOpenAsync(new MediaDecoderInput(Path.GetFullPath("unused"), "voice"), Token).AsTask());

        Assert.True(stream.Closed);
        Assert.Equal(1, stream.CloseAttempts);
    }

    [Theory]
    [InlineData("open")]
    [InlineData("read")]
    [InlineData("position")]
    [InlineData("length")]
    public async Task OriginalNotSupportedInputFailuresCannotBecomeCodecDecline(string stage)
    {
        var original = new NotSupportedException($"original input {stage} failure");
        using var stream = new DspAudioSourceTests.ObservedStream(DspAudioSourceTests.BuildData());
        switch (stage)
        {
            case "read": stream.ReadFailure = original; break;
            case "position": stream.PositionFailure = original; break;
            case "length": stream.LengthFailure = original; break;
        }
        var provider = new DspMediaDecoderProvider(_ => stage == "open" ? throw original : stream);

        var failure = await Assert.ThrowsAsync<NotSupportedException>(() => provider.TryOpenAsync(
            new MediaDecoderInput(Path.GetFullPath("unused"), "extensionless"), Token).AsTask());

        Assert.Same(original, failure);
        Assert.Equal(stage == "open" ? 0 : 1, stream.CloseAttempts);
        Assert.Equal(stage != "open", stream.Closed);
    }

    [Fact]
    public async Task FailedPartialCloseKeepsPreparedPrerequisiteBehindExactOriginalIoFailure()
    {
        using var stream = new DspAudioSourceTests.ObservedStream(DspAudioSourceTests.BuildData());
        var io = new IOException("original DSP admission read");
        stream.ReadFailure = io;
        stream.CloseFailure = new IOException("DSP input close remains blocked");
        var prerequisite = new ObservedOwner();
        var chain = new DecodedMediaProviderChain([new DspMediaDecoderProvider(_ => stream)]);

        var failure = await Assert.ThrowsAsync<IOException>(() => chain.OpenAsync(
            new MediaDecoderInput(Path.GetFullPath("unused"), "extensionless"), prerequisite, Token).AsTask());

        Assert.Same(io, failure);
        Assert.False(stream.Closed);
        Assert.Equal(0, prerequisite.Calls);
        var retirement = Assert.IsAssignableFrom<IAsyncDisposable>(failure.Data[DecodedMediaProviderChain.RetirementDataKey]);
        stream.CloseFailure = null;
        await retirement.DisposeAsync();
        Assert.True(stream.Closed);
        Assert.Equal(1, prerequisite.Calls);
    }

    [Fact]
    public async Task CancellationDuringFullAdmissionPreservesTokenAndClosesPartialInput()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        using var stream = new DspAudioSourceTests.ObservedStream(DspAudioSourceTests.BuildData())
        {
            MaximumRead = 3,
            AfterRead = cancellation.Cancel
        };
        var provider = new DspMediaDecoderProvider(_ => stream);

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.TryOpenAsync(
            new MediaDecoderInput(Path.GetFullPath("unused"), "extensionless"), cancellation.Token).AsTask());

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.True(stream.Closed);
        Assert.Equal(1, stream.CloseAttempts);
    }

    private sealed class ObservedOwner : IAsyncDisposable
    {
        internal int Calls { get; private set; }
        public ValueTask DisposeAsync() { Calls++; return ValueTask.CompletedTask; }
    }
}
