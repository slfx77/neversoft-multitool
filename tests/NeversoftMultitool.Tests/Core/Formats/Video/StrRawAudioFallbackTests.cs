using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Video;
using NeversoftMultitool.Tests.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Pins malformed STR audio's continuous raw XA interpretation and transactional scratch-file lifetime.</summary>
public sealed class StrRawAudioFallbackTests
{
    private const int SectorBytes = 2336;
    private const string OutputName = "audio.wav";
    private static readonly byte[] ExistingOutput = [0x81, 0x29, 0xf3, 0x47];

    /// <summary>Headers, sector tails and mixed channels remain part of one continuous raw ADPCM stream.</summary>
    /// <param name="riff">Whether the source includes RIFF/CDXA sync bytes outside normalized sectors.</param>
    /// <param name="audioSectors">The number of mixed-channel sectors, whose combined length is divisible by 128.</param>
    /// <returns>The asynchronous comparison of complete reference and candidate WAV bytes.</returns>
    [Theory]
    [InlineData(false, 4)]
    [InlineData(true, 4)]
    [InlineData(false, 8)]
    [InlineData(true, 8)]
    public async Task ContinuousRawGroupsMatchLegacyAndRemainUnselected(bool riff, int audioSectors)
    {
        var token = TestContext.Current.CancellationToken;
        var normalized = CreateVideo(audioSectors);
        var data = riff ? StrStreamTestFixture.Riff(normalized) : normalized;
        using var scratch = new XaStreamConversionFixture();
        var reference = XaDecoder.ConvertToWav(StrDemuxer.ExtractAudioSectors(data), "audio", scratch.Expected);
        Assert.True(reference.Success, reference.ErrorMessage);
        using var input = new StrObservedStream(data) { MaximumRead = 13 };
        var reader = new StrStreamReader(input, posterProfile: false, cancellationToken: token);
        Assert.Equal(100, reader.ReadNextFrame(token)!.FrameNumber);

        Assert.Null(StrConverter.PrepareAudio(reader, scratch.Actual, token));

        var output = Assert.Single(Directory.GetFiles(scratch.Actual, "*", SearchOption.AllDirectories));
        Assert.Equal(Path.Combine(scratch.Actual, OutputName), output);
        var expected = await File.ReadAllBytesAsync(Path.Combine(scratch.Expected, OutputName), token);
        var actual = await File.ReadAllBytesAsync(output, token);
        Assert.Equal(expected, actual);
        Assert.Equal(37800, BinaryPrimitives.ReadInt32LittleEndian(actual.AsSpan(24)));
        Assert.Equal(2, BinaryPrimitives.ReadUInt16LittleEndian(actual.AsSpan(22)));
        Assert.Equal(44 + audioSectors * SectorBytes / 128 * 224 * sizeof(short), actual.Length);
        Assert.Empty(Directory.GetDirectories(scratch.Actual));
        AssertBorrowedCursor(reader, input);
    }

    /// <summary>Original preflight failures win over an output conflict and cannot leave any staged WAV bytes.</summary>
    /// <param name="ioFailure">Whether the original source throws I/O failure instead of cancellation.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreflightFailurePreservesOriginalExceptionAndCreatesNoOutput(bool ioFailure)
    {
        using var scratch = new XaStreamConversionFixture();
        Directory.CreateDirectory(Path.Combine(scratch.Actual, OutputName));
        using var input = new StrObservedStream(CreateVideo(4));
        var reader = new StrStreamReader(input, posterProfile: false,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(100, reader.ReadNextFrame(TestContext.Current.CancellationToken)!.FrameNumber);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Exception failure = ioFailure
            ? new IOException("Original fallback preflight source failure.")
            : new OperationCanceledException("Original fallback preflight cancellation.", cancellation.Token);
        long bytesAtFailure = -1;
        input.AfterRead = () =>
        {
            if (input.Position == 2L * SectorBytes)
            {
                bytesAtFailure = input.BytesRead;
                Assert.Empty(Directory.GetFiles(scratch.Actual, "*", SearchOption.AllDirectories));
                if (!ioFailure)
                {
                    cancellation.Cancel();
                }
                throw failure;
            }
        };

        var actual = Record.Exception(() => StrConverter.PrepareAudio(reader, scratch.Actual, cancellation.Token));

        Assert.Same(failure, actual);
        Assert.True(bytesAtFailure > 0);
        Assert.Equal(bytesAtFailure, input.BytesRead);
        Assert.Empty(Directory.GetFiles(scratch.Actual, "*", SearchOption.AllDirectories));
        input.AfterRead = null;
        AssertBorrowedCursor(reader, input);
    }

    /// <summary>A second-pass source failure discards partial PCM and preserves any previous final WAV.</summary>
    /// <param name="existingOutput">Whether an earlier final output must survive the failed replacement.</param>
    /// <returns>The asynchronous setup and verification of the existing output sentinel.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DecodePassFailureRemovesStageAndPreservesPriorFile(bool existingOutput)
    {
        var token = TestContext.Current.CancellationToken;
        using var scratch = new XaStreamConversionFixture();
        var destination = Path.Combine(scratch.Actual, OutputName);
        if (existingOutput)
        {
            await File.WriteAllBytesAsync(destination, ExistingOutput, token);
        }
        using var input = new StrObservedStream(CreateVideo(4));
        var reader = new StrStreamReader(input, posterProfile: false, cancellationToken: token);
        Assert.Equal(100, reader.ReadNextFrame(token)!.FrameNumber);
        var failure = new IOException("Original second-pass source failure.");
        var payloadVisits = 0;
        long bytesAtFailure = -1;
        input.AfterRead = () =>
        {
            // The second audio sector is read once in preflight, then again after the first sector was decoded.
            if (input.Position == 4L * SectorBytes && ++payloadVisits == 2)
            {
                bytesAtFailure = input.BytesRead;
                throw failure;
            }
        };

        var actual = Assert.Throws<IOException>(() => StrConverter.PrepareAudio(reader, scratch.Actual, token));

        Assert.Same(failure, actual);
        Assert.Equal(2, payloadVisits);
        Assert.Equal(bytesAtFailure, input.BytesRead);
        var files = Directory.GetFiles(scratch.Actual, "*", SearchOption.AllDirectories);
        if (existingOutput)
        {
            Assert.Equal(destination, Assert.Single(files));
            Assert.Equal(ExistingOutput, await File.ReadAllBytesAsync(destination, token));
        }
        else
        {
            Assert.Empty(files);
        }
        Assert.Empty(Directory.GetDirectories(scratch.Actual));
        input.AfterRead = null;
        AssertBorrowedCursor(reader, input);
    }

    /// <summary>An unreplaceable final path retains the legacy null result without leaking a partial WAV.</summary>
    [Fact]
    public void OutputConflictRemainsUnselectedWithoutLeakingStage()
    {
        using var scratch = new XaStreamConversionFixture();
        var conflict = Path.Combine(scratch.Actual, OutputName);
        Directory.CreateDirectory(conflict);
        using var input = new StrObservedStream(CreateVideo(4));
        var token = TestContext.Current.CancellationToken;
        var reader = new StrStreamReader(input, posterProfile: false, cancellationToken: token);
        Assert.Equal(100, reader.ReadNextFrame(token)!.FrameNumber);

        Assert.Null(StrConverter.PrepareAudio(reader, scratch.Actual, token));

        Assert.True(Directory.Exists(conflict));
        Assert.Empty(Directory.GetFiles(scratch.Actual, "*", SearchOption.AllDirectories));
        Assert.Equal(conflict, Assert.Single(Directory.GetDirectories(scratch.Actual)));
        AssertBorrowedCursor(reader, input);
    }

    /// <summary>Constructs nonuniform malformed audio, including bytes outside the usual eighteen XA groups.</summary>
    /// <param name="audioSectors">The small number of audio sectors to interleave with independent video frames.</param>
    /// <returns>Normalized STR sectors whose concatenated audio requires continuous cross-sector raw grouping.</returns>
    private static byte[] CreateVideo(int audioSectors)
    {
        var sectors = new List<byte[]>(2 * audioSectors);
        for (var sector = 0; sector < audioSectors; sector++)
        {
            sectors.Add(StrStreamTestFixture.Video((uint)(100 + sector)));
            var audio = StrStreamTestFixture.Audio(0);
            for (var index = 0; index < audio.Length; index++)
            {
                audio[index] = (byte)((index * 37 + sector * 29 + 17) & 255);
            }
            audio[0] = (byte)(sector + 1);
            audio[1] = (byte)(sector % 2 == 0 ? 7 : 2);
            audio[2] = 0x64;
            audio[3] = (byte)(sector % 2 == 0 ? 1 : 4);
            audio.AsSpan(0, 4).CopyTo(audio.AsSpan(4));
            audio[4] ^= 0x80;
            audio.AsSpan(2312).Fill((byte)(0x90 + sector));
            sectors.Add(audio);
        }
        return StrStreamTestFixture.Join(sectors.ToArray());
    }

    /// <summary>Checks source ownership, maximum read size and the independent frame cursor after audio scanning.</summary>
    /// <param name="reader">The borrowed reader whose first video frame has already been consumed.</param>
    /// <param name="input">The source that must remain usable by the caller.</param>
    private static void AssertBorrowedCursor(StrStreamReader reader, StrObservedStream input)
    {
        Assert.False(input.WasDisposed);
        Assert.InRange(input.MaximumRequest, 1, SectorBytes);
        Assert.Equal(101, reader.ReadNextFrame(TestContext.Current.CancellationToken)!.FrameNumber);
    }
}
