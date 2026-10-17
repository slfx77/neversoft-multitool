// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks AMR source staging, exact framing and retirement without loading a codec or materializing its source.</summary>
public sealed class AmrSourceConversionTests
{
    private static readonly byte[] _previousOutput = [91, 82, 73, 64];

    /// <summary>Both AMR rates retain exact bytes from short reads and close the original cursor before decoding.</summary>
    /// <param name="wide">Whether the literal input is AMR-WB rather than narrowband.</param>
    /// <param name="forwardOnly">Whether the owned original cursor exposes no seek or extent information.</param>
    /// <returns>Completion after output readback and retirement of both private decoder paths.</returns>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SourceStagesExactNarrowOrWideBytesBeforeDecoder(bool wide, bool forwardOnly)
    {
        using var directory = new AudioConversionTestDirectory();
        var encoded = Amr(wide, wide && forwardOnly ? 1200 : 2);
        var decoded = PcmWave(wide ? 16000 : 8000);
        using var cursor = new BinkProbeTestStream(encoded, encoded.Length, maximumRead: 7,
            seekable: !forwardOnly);
        using var source = new WavePassThroughTestSource("original.amr", () => cursor);
        string? preparedInput = null;
        string? stagedOutput = null;
        var calls = 0;
        var token = TestContext.Current.CancellationToken;
        var destination = Path.Combine(directory.Path, "renamed.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, token);

        bool Decode(string input, string output, out string error, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Equal(token, cancellationToken);
            calls++;
            preparedInput = input;
            stagedOutput = output;
            Assert.True(cursor.Closed);
            Assert.False(source.Disposed);
            Assert.Equal(encoded, File.ReadAllBytes(input));
            Assert.NotEqual(destination, output);
            File.WriteAllBytes(output, decoded);
            error = string.Empty;
            return true;
        }

        var result = MobileAudioFormatSupport.ConvertAmrSourceToWav(source, "renamed", directory.Path, Decode, token);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(result.Skipped);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Null(result.Notice);
        Assert.Equal(1, calls);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.True(cursor.Closed);
        Assert.Equal(encoded.Length, cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);
        Assert.NotNull(preparedInput);
        Assert.NotNull(stagedOutput);
        Assert.False(File.Exists(preparedInput));
        Assert.False(File.Exists(stagedOutput));
        Assert.Equal(decoded, await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>Invalid NB/WB framing fails before decoder invocation and preserves an existing completed output.</summary>
    /// <param name="wide">Whether the malformed carrier declares wideband.</param>
    /// <param name="defect">The independently changed magic, frame population, reserved mode, padding bits or extent.</param>
    /// <returns>Completion after confirming that the original output bytes remain untouched.</returns>
    [Theory]
    [InlineData(false, "magic")]
    [InlineData(true, "magic")]
    [InlineData(false, "empty")]
    [InlineData(true, "empty")]
    [InlineData(false, "reserved")]
    [InlineData(true, "reserved")]
    [InlineData(false, "header-bits")]
    [InlineData(true, "header-bits")]
    [InlineData(false, "truncated")]
    [InlineData(true, "truncated")]
    public async Task MalformedSourceNeverReachesDecoder(bool wide, string defect)
    {
        using var directory = new AudioConversionTestDirectory();
        var encoded = Amr(wide);
        var headerLength = wide ? 9 : 6;
        switch (defect)
        {
            case "magic": encoded[0] = (byte)'?'; break;
            case "empty": encoded = encoded[..headerLength]; break;
            case "reserved": encoded[headerLength] = (byte)(((wide ? 10 : 9) << 3) | 4); break;
            case "header-bits": encoded[headerLength] |= 0x83; break;
            case "truncated": encoded = encoded[..(headerLength + (wide ? 60 : 31))]; break;
        }
        using var cursor = new WavePassThroughTestStream(new MemoryStream(encoded, false), 3, exposeLength: false);
        using var source = new WavePassThroughTestSource("invalid.amr", () => cursor);
        var token = TestContext.Current.CancellationToken;
        var destination = Path.Combine(directory.Path, "preserved.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, token);
        var calls = 0;

        bool Decode(string input, string output, out string error, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            calls++;
            error = "Malformed source must not be decoded.";
            return false;
        }

        var result = MobileAudioFormatSupport.ConvertAmrSourceToWav(source, "preserved", directory.Path, Decode, token);

        Assert.False(result.Success);
        Assert.Equal("Invalid or truncated AMR audio", result.ErrorMessage);
        Assert.Equal(0, calls);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
        Assert.Equal(_previousOutput, await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>Pre-cancellation avoids opening and cancellation between short reads retires the one opened source.</summary>
    /// <param name="beforeOpen">Whether cancellation precedes the first source operation.</param>
    /// <returns>Completion after confirming the original token and destination survive cancellation.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationCannotReachDecoder(bool beforeOpen)
    {
        using var directory = new AudioConversionTestDirectory();
        var destination = Path.Combine(directory.Path, "preserved.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, TestContext.Current.CancellationToken);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var cursor = new WavePassThroughTestStream(new MemoryStream(Amr(false), false), 3, exposeLength: false)
        {
            AfterRead = count =>
            {
                if (count >= 9)
                {
                    cancellation.Cancel();
                }
            }
        };
        using var source = new WavePassThroughTestSource("canceled.amr", () => cursor);
        var calls = 0;
        if (beforeOpen)
        {
            await cancellation.CancelAsync();
        }

        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            calls++;
            token.ThrowIfCancellationRequested();
            error = "Canceled source must not be decoded.";
            return false;
        }

        var actual = Assert.ThrowsAny<OperationCanceledException>(() =>
            MobileAudioFormatSupport.ConvertAmrSourceToWav(source, "preserved", directory.Path, Decode,
                cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Equal(0, calls);
        Assert.Equal(beforeOpen ? 0 : 1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.Equal(!beforeOpen, cursor.Closed);
        Assert.False(source.Disposed);
        Assert.Equal(_previousOutput,
            await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>An original fragmented-input failure propagates unchanged after its cursor closes, without decoding.</summary>
    /// <returns>Completion after checking source exception identity and unchanged destination bytes.</returns>
    [Fact]
    public async Task OriginalReadFailureRetainsItsIdentity()
    {
        using var directory = new AudioConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var destination = Path.Combine(directory.Path, "preserved.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, token);
        var expected = new IOException("Original AMR source read failed.");
        using var cursor = new WavePassThroughTestStream(new MemoryStream(Amr(false), false), 3, exposeLength: false)
        {
            ReadFailure = expected,
            FailAfterBytes = 9
        };
        using var source = new WavePassThroughTestSource("read-fault.amr", () => cursor);
        var calls = 0;

        bool Decode(string input, string output, out string error, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            calls++;
            error = "Failed source must not be decoded.";
            return false;
        }

        var actual = Assert.Throws<IOException>(() =>
            MobileAudioFormatSupport.ConvertAmrSourceToWav(source, "preserved", directory.Path, Decode, token));

        Assert.Same(expected, actual);
        Assert.Equal(0, calls);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
        Assert.Equal(_previousOutput, await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>A failed original cursor close remains primary and retains the same retryable owner before decoding.</summary>
    /// <returns>Completion after explicit retirement retry closes the exact original cursor without reopening it.</returns>
    [Fact]
    public async Task OriginalCloseFailureRetainsItsRetryableCursor()
    {
        using var directory = new AudioConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var destination = Path.Combine(directory.Path, "preserved.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, token);
        var expected = new IOException("Original AMR source close failed.");
        using var cursor = new AudioRetirementTestStream(Amr(false))
        {
            CloseFailure = expected,
            CloseFailuresRemaining = 1
        };
        using var source = new WavePassThroughTestSource("close-fault.amr", () => cursor);
        var calls = 0;

        bool Decode(string input, string output, out string error, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            calls++;
            error = "Unretired source must not be decoded.";
            return false;
        }

        var actual = Assert.Throws<IOException>(() =>
            MobileAudioFormatSupport.ConvertAmrSourceToWav(source, "preserved", directory.Path, Decode, token));

        Assert.Same(expected, actual);
        Assert.Same(cursor, actual.Data["AudioSourceInput.InputRetirement"]);
        Assert.False(cursor.Closed);
        Assert.Equal(1, cursor.DisposeAttempts);
        Assert.Equal(0, calls);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        await retirement.DisposeAsync();
        Assert.True(cursor.Closed);
        Assert.Equal(2, cursor.DisposeAttempts);
        Assert.Same(retirement, AudioSourceInput.GetRetirement(actual));
        Assert.Equal(_previousOutput, await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>The actual portable dispatcher validates an explicit prepared payload without opening the original source.</summary>
    /// <returns>Completion after the invalid payload leaves the existing destination and source untouched.</returns>
    [Fact]
    public async Task PreparedPayloadKeepsPrecedenceInTheActualOperation()
    {
        using var directory = new AudioConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var destination = Path.Combine(directory.Path, "preserved.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, token);
        using var source = new WavePassThroughTestSource("prepared.amr",
            () => throw new InvalidOperationException("Prepared payload must prevent source opening."));
        var request = new AudioConversionRequest(source, "prepared.amr", "AMR", directory.Path, "preserved")
        {
            Payload = [1, 2, 3]
        };

        var result = AudioConversionOperations.Execute(request, token);

        Assert.False(result.Success);
        Assert.Equal("Invalid or truncated AMR audio", result.ErrorMessage);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Equal(_previousOutput, await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>Discovery returns only the AMR discriminator while validating metadata from one fragmented forward cursor.</summary>
    /// <param name="wide">Whether the original source declares AMR-WB.</param>
    /// <param name="malformed">Whether the first speech frame declares a reserved mode.</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ForwardDiscoveryKeepsPrefixSeparateFromValidatedMetadata(bool wide, bool malformed)
    {
        var encoded = Amr(wide);
        if (malformed)
        {
            encoded[wide ? 9 : 6] = (byte)(((wide ? 10 : 9) << 3) | 4);
        }
        using var cursor = new WavePassThroughTestStream(new MemoryStream(encoded, false), 3, exposeLength: false);
        using var source = new WavePassThroughTestSource("discovery.amr", () => cursor);

        var prefix = MobileAudioFormatSupport.ReadContentProbeData(source, out var complete, out var info,
            TestContext.Current.CancellationToken);

        Assert.Equal(encoded[..6], prefix);
        Assert.Equal(6, prefix.Length);
        Assert.False(complete);
        if (malformed)
        {
            Assert.Null(info);
        }
        else
        {
            Assert.NotNull(info);
            Assert.Equal("AMR", info.Format);
            Assert.Equal(wide ? 16000 : 8000, info.SampleRate);
            Assert.Equal(1, info.Channels);
            Assert.Equal(wide ? 960L : 480L, info.SampleFrames);
            Assert.Equal(encoded.Length, cursor.BytesRead);
        }
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
        Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);
    }

    /// <summary>Discovery preserves the exact original source failure and closes its single cursor without byte fallback.</summary>
    [Fact]
    public void DiscoveryReadFailureRetainsItsIdentity()
    {
        var expected = new IOException("Original AMR discovery read failed.");
        using var cursor = new WavePassThroughTestStream(new MemoryStream(Amr(false), false), 3, exposeLength: false)
        {
            ReadFailure = expected,
            FailAfterBytes = 9
        };
        using var source = new WavePassThroughTestSource("discovery-fault.amr", () => cursor);

        var actual = Assert.Throws<IOException>(() => MobileAudioFormatSupport.ReadContentProbeData(source,
            out _, out _, TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>Authors maximum-sized NB/WB speech frames followed by a one-byte no-data frame.</summary>
    /// <param name="wide">Whether each complete speech frame contains 61 bytes rather than 32.</param>
    /// <param name="frames">The independently chosen complete speech-frame count.</param>
    /// <returns>Literal framing with opaque deterministic speech bytes and no inferred padding or suffix.</returns>
    private static byte[] Amr(bool wide, int frames = 2)
    {
        ReadOnlySpan<byte> header = wide ? "#!AMR-WB\n"u8 : "#!AMR\n"u8;
        var frameSize = wide ? 61 : 32;
        var data = new byte[header.Length + frames * frameSize + 1];
        header.CopyTo(data);
        for (var frame = 0; frame < frames; frame++)
        {
            var start = header.Length + frame * frameSize;
            data[start] = wide ? (byte)0x44 : (byte)0x3c;
            for (var offset = 1; offset < frameSize; offset++)
            {
                data[start + offset] = (byte)(offset + 0x20);
            }
        }
        data[^1] = 0x7c;
        return data;
    }

    /// <summary>Authors mono PCM16 at the literal AMR rate independently of the production WAV writer.</summary>
    /// <param name="sampleRate">The expected decoder rate, either 8000 or 16000.</param>
    /// <returns>A complete 52-byte PCM container with four fixed signed samples.</returns>
    private static byte[] PcmWave(int sampleRate)
    {
        var wave = new byte[52];
        "RIFF"u8.CopyTo(wave);
        BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(4), 44);
        "WAVEfmt "u8.CopyTo(wave.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(16), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(22), 1);
        BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(24), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(28), sampleRate * 2);
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(32), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(34), 16);
        "data"u8.CopyTo(wave.AsSpan(36));
        BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(40), 8);
        BinaryPrimitives.WriteInt16LittleEndian(wave.AsSpan(44), 1234);
        BinaryPrimitives.WriteInt16LittleEndian(wave.AsSpan(46), -5678);
        BinaryPrimitives.WriteInt16LittleEndian(wave.AsSpan(48), 9012);
        BinaryPrimitives.WriteInt16LittleEndian(wave.AsSpan(50), -3456);
        return wave;
    }
}
