// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks strict MP3 source admission, bounded recovery and owned input retirement without a codec or corpus.</summary>
public sealed class Mp3SourceConversionTests
{
    private static readonly byte[] _previousOutput = [91, 82, 73, 64];

    /// <summary>The recovered carrier's source-qualified omission notice, independent of the production property.</summary>
    private const string RecoveryNotice =
        "Recovered complete MP3 frames; omitted 93 leading bytes and 3974 trailing zero bytes.";

    /// <summary>Short-read stream admission agrees with the retained byte parser for both MPEG versions and recovery.</summary>
    /// <param name="kind">Zero selects MPEG-2 stereo, one its recovered carrier, two MPEG-1 mono and three MPEG-1 stereo.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void StreamProbeRetainsOriginalStrictMetadata(int kind)
    {
        var encoded = kind switch
        {
            0 => MobileAudioTestFixtures.RawMp3(),
            1 => MobileAudioTestFixtures.RecoveredMp3(),
            2 => LatePlatformAudioTests.BuildMp3(),
            _ => LatePlatformAudioTests.BuildMp3(channelMode: 0)
        };
        using var cursor = new BinkProbeTestStream(encoded, encoded.Length, maximumRead: 3);

        var actual = MobileMp3StreamProbe.Read(cursor, TestContext.Current.CancellationToken);

        Assert.NotNull(actual);
        Assert.Equal(MobileAudioFormatSupport.Probe(encoded), actual);
        Assert.Equal("MP3", actual.Format);
        Assert.Equal(kind < 2 ? 16000 : 44100, actual.SampleRate);
        Assert.Equal(kind == 2 ? 1 : 2, actual.Channels);
        Assert.Equal(kind < 2 ? 1728L : 3456L, actual.SampleFrames);
        Assert.Equal(kind == 1 ? 93 : 0, actual.PayloadOffset);
        Assert.Equal(kind == 1 ? 432 : encoded.Length, actual.PayloadLength);
        Assert.Equal(kind == 1 ? 3974 : 0, actual.TrailingPadding);
        Assert.Equal(kind == 1 ? RecoveryNotice : null, actual.RecoveryNote);
        Assert.False(cursor.Closed);
        Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);
    }

    /// <summary>Refuses oversized and truncated declared extents without admitting a codec or changing cursor ownership.</summary>
    /// <param name="oversized">Whether the declared extent exceeds the format limit or extends one byte beyond the actual input.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StreamProbeRejectsInvalidDeclaredExtent(bool oversized)
    {
        var encoded = MobileAudioTestFixtures.RawMp3();
        using var cursor = new BinkProbeTestStream(encoded,
            oversized ? 64L * 1024 * 1024 + 1 : encoded.Length + 1L,
            actualLength: encoded.Length, maximumRead: 3);
        cursor.Position = 2;

        Assert.Null(MobileMp3StreamProbe.Read(cursor, TestContext.Current.CancellationToken));
        Assert.Equal(2, cursor.Position);
        Assert.False(cursor.Closed);
        if (oversized)
        {
            Assert.Equal(0, cursor.MaximumRequested);
        }
    }

    /// <summary>Only admitted MPEG frames reach the decoder, after the exact original source has closed.</summary>
    /// <param name="recovered">Whether the source contains the original 93-byte fragment and 3974-byte zero trailer.</param>
    /// <param name="forwardOnly">Whether the original cursor exposes neither seeking nor length.</param>
    /// <returns>Completion after exact decoder-input/output readback and private-path retirement.</returns>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SourceStagesOnlyAdmittedBytesBeforeDecoder(bool recovered, bool forwardOnly)
    {
        using var directory = new AudioConversionTestDirectory();
        var encoded = recovered ? MobileAudioTestFixtures.RecoveredMp3() : MobileAudioTestFixtures.RawMp3();
        var original = encoded.ToArray();
        var expectedInput = MobileAudioTestFixtures.RawMp3();
        var decoded = PcmWave();
        using var cursor = new BinkProbeTestStream(encoded, encoded.Length, maximumRead: 7,
            seekable: !forwardOnly);
        using var source = new WavePassThroughTestSource("misleading.dat", () => cursor);
        var token = TestContext.Current.CancellationToken;
        var destination = Path.Combine(directory.Path, "renamed.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, token);
        string? preparedInput = null;
        string? stagedOutput = null;
        var calls = 0;

        // Substitutes only decoding; source admission, range selection and publication remain production code.
        // <summary>Checks the admitted decoder input after original-source retirement and writes independent PCM bytes.</summary>
        // <param name="input">The exact private MPEG payload path selected by production admission.</param>
        // <param name="output">The transactional private WAV path, distinct from the published destination.</param>
        // <param name="error">Empty after the independent PCM fixture has been written.</param>
        // <param name="receivedToken">The unchanged conversion token, checked before any decoder-side test work.</param>
        // <returns>True after the controlled decoder output has been written.</returns>
        // <exception cref="OperationCanceledException">The supplied conversion token is canceled.</exception>
        bool Decode(string input, string output, out string error, CancellationToken receivedToken)
        {
            receivedToken.ThrowIfCancellationRequested();
            Assert.Equal(token, receivedToken);
            calls++;
            preparedInput = input;
            stagedOutput = output;
            Assert.True(cursor.Closed);
            Assert.False(source.Disposed);
            Assert.Equal(expectedInput, File.ReadAllBytes(input));
            Assert.NotEqual(destination, output);
            File.WriteAllBytes(output, decoded);
            error = string.Empty;
            return true;
        }

        var result = MobileAudioFormatSupport.ConvertMp3SourceToWav(source, "renamed", directory.Path,
            Decode, token);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(result.Skipped);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Equal(recovered ? RecoveryNotice : null, result.Notice);
        Assert.Equal(1, calls);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.True(cursor.Closed);
        Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);
        Assert.NotNull(preparedInput);
        Assert.NotNull(stagedOutput);
        Assert.False(File.Exists(preparedInput));
        Assert.False(File.Exists(stagedOutput));
        Assert.Equal(original, encoded);
        Assert.Equal(decoded, await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>Discovery never passes its six-byte discriminator off as complete MP3 data, even when validation fails.</summary>
    /// <param name="recovered">Whether complete frames follow the retained leading fragment.</param>
    /// <param name="forwardOnly">Whether discovery must prepare seeking without calling ReadBytes.</param>
    /// <param name="malformed">Whether a complete internal frame header is deliberately corrupted.</param>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public void DiscoverySeparatesDiscriminatorFromCompleteMetadata(bool recovered, bool forwardOnly, bool malformed)
    {
        var encoded = recovered ? MobileAudioTestFixtures.RecoveredMp3() : MobileAudioTestFixtures.RawMp3();
        if (malformed)
        {
            encoded[(recovered ? 93 : 0) + 144] = 0;
        }
        using var cursor = new BinkProbeTestStream(encoded, encoded.Length, maximumRead: 3,
            seekable: !forwardOnly);
        using var source = new WavePassThroughTestSource("renamed.vag", () => cursor);

        var prefix = MobileAudioFormatSupport.ReadContentProbeData(source, out var complete, out var info,
            TestContext.Current.CancellationToken);

        Assert.Equal(encoded[..6], prefix);
        Assert.False(complete);
        Assert.Equal(MobileAudioFormatSupport.Probe(encoded), info);
        if (malformed)
        {
            Assert.Null(info);
        }
        else
        {
            Assert.NotNull(info);
            Assert.Equal(16000, info.SampleRate);
            Assert.Equal(2, info.Channels);
            Assert.Equal(1728L, info.SampleFrames);
            Assert.Equal(recovered ? 93 : 0, info.PayloadOffset);
            Assert.Equal(recovered ? RecoveryNotice : null, info.RecoveryNote);
        }
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
        Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);
    }

    /// <summary>Malformed framing cannot skip an internal error, a whole leading frame, or nonzero/excessive trailer bytes.</summary>
    /// <param name="defect">The independently selected framing or bounded-recovery violation.</param>
    /// <returns>Completion after confirming no decoder call or replacement of prior output.</returns>
    [Theory]
    [InlineData("magic")]
    [InlineData("truncated")]
    [InlineData("interior")]
    [InlineData("nonzero-tail")]
    [InlineData("excess-padding")]
    [InlineData("whole-leading-frame")]
    [InlineData("missing-padding")]
    public async Task MalformedCarrierNeverReachesDecoder(string defect)
    {
        using var directory = new AudioConversionTestDirectory();
        var encoded = Malformed(defect);
        Assert.Null(MobileAudioFormatSupport.Probe(encoded));
        using var cursor = new WavePassThroughTestStream(new MemoryStream(encoded, false), 3,
            exposeLength: false);
        using var source = new WavePassThroughTestSource("invalid.mp3", () => cursor);
        var token = TestContext.Current.CancellationToken;
        var destination = Path.Combine(directory.Path, "preserved.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, token);
        var calls = 0;

        // <summary>Records unexpected decoder admission for a malformed MP3 carrier.</summary>
        // <param name="input">The unexpected private decoder input, which this refusal fixture does not open.</param>
        // <param name="output">The unexpected decoder output, which this fixture must not create.</param>
        // <param name="error">The controlled failure description if erroneous admission occurs.</param>
        // <param name="receivedToken">The request token, checked before recording the unexpected call.</param>
        // <returns>False if reached without cancellation; the enclosing test requires zero calls.</returns>
        // <exception cref="OperationCanceledException">The supplied conversion token is canceled.</exception>
        bool Decode(string input, string output, out string error, CancellationToken receivedToken)
        {
            receivedToken.ThrowIfCancellationRequested();
            calls++;
            error = "Malformed MP3 must not reach a decoder.";
            return false;
        }

        var result = MobileAudioFormatSupport.ConvertMp3SourceToWav(source, "preserved", directory.Path,
            Decode, token);

        Assert.False(result.Success);
        Assert.Equal("Invalid or truncated MP3 audio", result.ErrorMessage);
        Assert.Equal(0, calls);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
        Assert.Equal(_previousOutput, await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>Pre-cancellation avoids source opening; cancellation during short reads retains the caller's token.</summary>
    /// <param name="beforeOpen">Whether cancellation is requested before opening rather than after nine input bytes.</param>
    /// <returns>Completion after checking cursor retirement and unchanged destination bytes.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationPreservesOriginalTokenAndOutput(bool beforeOpen)
    {
        using var directory = new AudioConversionTestDirectory();
        using var cancellation = new CancellationTokenSource();
        var destination = Path.Combine(directory.Path, "preserved.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, TestContext.Current.CancellationToken);
        using var cursor = new WavePassThroughTestStream(new MemoryStream(MobileAudioTestFixtures.RawMp3(), false),
            3, exposeLength: false)
        {
            AfterRead = count =>
            {
                if (!beforeOpen && count >= 9)
                {
                    cancellation.Cancel();
                }
            }
        };
        using var source = new WavePassThroughTestSource("canceled.mp3", () => cursor);
        var calls = 0;
        if (beforeOpen)
        {
            await cancellation.CancelAsync();
        }

        // <summary>Records unexpected decoder admission while retaining the request cancellation token.</summary>
        // <param name="input">The unexpected private input path, which remains unread.</param>
        // <param name="output">The unexpected output path, which remains unwritten.</param>
        // <param name="error">The controlled refusal description if the supplied token is not canceled.</param>
        // <param name="receivedToken">The original conversion token, whose cancellation must propagate unchanged.</param>
        // <returns>False only if unexpectedly invoked with an uncanceled token.</returns>
        // <exception cref="OperationCanceledException">The supplied conversion token is canceled.</exception>
        bool Decode(string input, string output, out string error, CancellationToken receivedToken)
        {
            calls++;
            receivedToken.ThrowIfCancellationRequested();
            error = "Canceled MP3 must not reach a decoder.";
            return false;
        }

        var actual = Assert.ThrowsAny<OperationCanceledException>(() =>
            MobileAudioFormatSupport.ConvertMp3SourceToWav(source, "preserved", directory.Path, Decode,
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

    /// <summary>An original source read exception escapes unchanged after cleanup and before decoder invocation.</summary>
    /// <returns>Completion after confirming exact exception identity and prior output preservation.</returns>
    [Fact]
    public async Task OriginalReadFailureRetainsItsIdentity()
    {
        using var directory = new AudioConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var destination = Path.Combine(directory.Path, "preserved.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, token);
        var expected = new IOException("Original MP3 source read failed.");
        using var cursor = new WavePassThroughTestStream(new MemoryStream(MobileAudioTestFixtures.RawMp3(), false),
            3, exposeLength: false) { ReadFailure = expected, FailAfterBytes = 9 };
        using var source = new WavePassThroughTestSource("read-fault.mp3", () => cursor);
        var calls = 0;

        // <summary>Records unexpected decoder admission after the original source read has failed.</summary>
        // <param name="input">The unexpected decoder input, which is deliberately not read.</param>
        // <param name="output">The unexpected decoder output, which is deliberately not written.</param>
        // <param name="error">The controlled refusal description if the decoder is incorrectly admitted.</param>
        // <param name="receivedToken">The original request token, checked before recording the call.</param>
        // <returns>False if reached; the enclosing test requires source failure before any decoder call.</returns>
        // <exception cref="OperationCanceledException">The supplied conversion token is canceled.</exception>
        bool Decode(string input, string output, out string error, CancellationToken receivedToken)
        {
            receivedToken.ThrowIfCancellationRequested();
            calls++;
            error = "Failed source must not reach a decoder.";
            return false;
        }

        var actual = Assert.Throws<IOException>(() => MobileAudioFormatSupport.ConvertMp3SourceToWav(source,
            "preserved", directory.Path, Decode, token));

        Assert.Same(expected, actual);
        Assert.Equal(0, calls);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
        Assert.Equal(_previousOutput, await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>A failed source close retains its exact retryable cursor and never admits the prepared decoder.</summary>
    /// <returns>Completion after explicit retirement retry closes that original cursor without reopening it.</returns>
    [Fact]
    public async Task OriginalCloseFailureRetainsItsRetryableCursor()
    {
        using var directory = new AudioConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var destination = Path.Combine(directory.Path, "preserved.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, token);
        var expected = new IOException("Original MP3 source close failed.");
        using var cursor = new AudioRetirementTestStream(MobileAudioTestFixtures.RawMp3())
        {
            CloseFailure = expected,
            CloseFailuresRemaining = 1
        };
        using var source = new WavePassThroughTestSource("close-fault.mp3", () => cursor);
        var calls = 0;

        // <summary>Records unexpected decoder admission while the original source cursor still requires retirement.</summary>
        // <param name="input">The unexpected decoder input, whose contents remain unread.</param>
        // <param name="output">The unexpected output path, which this fixture must not create.</param>
        // <param name="error">The controlled refusal description for an unretired original input.</param>
        // <param name="receivedToken">The original request token, checked before recording the call.</param>
        // <returns>False if reached; the enclosing test requires zero decoder calls.</returns>
        // <exception cref="OperationCanceledException">The supplied conversion token is canceled.</exception>
        bool Decode(string input, string output, out string error, CancellationToken receivedToken)
        {
            receivedToken.ThrowIfCancellationRequested();
            calls++;
            error = "Unretired source must not reach a decoder.";
            return false;
        }

        var actual = Assert.Throws<IOException>(() => MobileAudioFormatSupport.ConvertMp3SourceToWav(source,
            "preserved", directory.Path, Decode, token));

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

    /// <summary>Metadata preparation preserves the original forward-cursor failure instead of falling back to ReadBytes.</summary>
    [Fact]
    public void DiscoveryReadFailureRetainsItsIdentity()
    {
        var expected = new IOException("Original MP3 metadata read failed.");
        using var cursor = new WavePassThroughTestStream(new MemoryStream(MobileAudioTestFixtures.RawMp3(), false),
            3, exposeLength: false) { ReadFailure = expected, FailAfterBytes = 9 };
        using var source = new WavePassThroughTestSource("metadata-fault.mp3", () => cursor);

        var actual = Assert.Throws<IOException>(() => MobileAudioFormatSupport.ReadContentProbeData(source,
            out _, out _, TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>The real portable operation honors prepared bytes before trying its newly streamed MP3 source route.</summary>
    /// <returns>Completion after the invalid prepared payload leaves source and destination untouched.</returns>
    [Fact]
    public async Task PreparedPayloadKeepsPrecedenceInActualOperation()
    {
        using var directory = new AudioConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var destination = Path.Combine(directory.Path, "preserved.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, token);
        using var source = new WavePassThroughTestSource("prepared.mp3",
            () => throw new InvalidOperationException("Prepared MP3 must prevent source opening."));
        var request = new AudioConversionRequest(source, "prepared.mp3", "MP3", directory.Path, "preserved")
        {
            Payload = [1, 2, 3]
        };

        var result = AudioConversionOperations.Execute(request, token);

        Assert.False(result.Success);
        Assert.Equal("Invalid or truncated MP3 audio", result.ErrorMessage);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Equal(_previousOutput, await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>Malformed MPEG-like data retains the original filename-based CLI selection and failure behavior.</summary>
    /// <param name="extension">The physical filename suffix, either content-gated DAT or explicitly named MP3.</param>
    /// <param name="selected">Whether the original CLI includes the filename as an audio candidate.</param>
    /// <param name="expectedExit">The existing no-candidate or malformed-conversion exit code.</param>
    /// <returns>Completion after actual CLI execution preserves the original input and existing output.</returns>
    [Theory]
    [InlineData(".dat", false, 0)]
    [InlineData(".mp3", true, 1)]
    public async Task MalformedSyncRetainsCliFilenameRouting(string extension, bool selected, int expectedExit)
    {
        using var input = new AudioConversionTestDirectory();
        using var output = new AudioConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var encoded = Malformed("interior");
        var source = Path.Combine(input.Path, "malformed" + extension);
        var destination = Path.Combine(output.Path, "malformed.wav");
        await File.WriteAllBytesAsync(source, encoded, token);
        await File.WriteAllBytesAsync(destination, _previousOutput, token);

        var candidates = AudioCommand.SelectNamedCandidatePaths([source], token);

        Assert.Equal(selected ? new[] { source } : Array.Empty<string>(), candidates);
        Assert.Equal(expectedExit, AudioCommand.Execute(input.Path, output.Path, false, 0,
            cancellationToken: token));
        Assert.Equal(encoded, await File.ReadAllBytesAsync(source, token));
        Assert.Equal(_previousOutput, await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(output.Path)));
    }

    /// <summary>Authors malformed carriers independently of the streaming parser under test.</summary>
    /// <param name="defect">The exact violation named by the malformed-input theory.</param>
    /// <returns>A fresh small carrier whose original complete-byte parser must refuse.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The requested synthetic defect is unknown.</exception>
    private static byte[] Malformed(string defect)
    {
        var raw = MobileAudioTestFixtures.RawMp3();
        switch (defect)
        {
            case "magic": raw[0] = 0; return raw;
            case "truncated": return raw[..^1];
            case "interior": raw[144] = 0; return raw;
            case "nonzero-tail":
                var recovered = MobileAudioTestFixtures.RecoveredMp3();
                recovered[^1] = 1;
                return recovered;
            case "excess-padding": return [.. raw, .. new byte[4097]];
            case "whole-leading-frame":
                var whole = MobileAudioTestFixtures.MpegFrame();
                whole[3] = 0xaa;
                return [.. whole, .. raw, .. new byte[3974]];
            case "missing-padding": return [.. MobileAudioTestFixtures.Mp3LeadingFragment(), .. raw];
            default: throw new ArgumentOutOfRangeException(nameof(defect));
        }
    }

    /// <summary>Authors a stereo 16 kHz PCM16 WAV without calling a production writer or MP3 decoder.</summary>
    /// <returns>A complete 52-byte RIFF containing two independently chosen stereo frames.</returns>
    private static byte[] PcmWave()
    {
        var wave = new byte[52];
        "RIFF"u8.CopyTo(wave);
        BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(4), 44);
        "WAVEfmt "u8.CopyTo(wave.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(16), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(22), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(24), 16000);
        BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(28), 64000);
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(32), 4);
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
