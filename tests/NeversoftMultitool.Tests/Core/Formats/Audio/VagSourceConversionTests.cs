using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Qualifies original VAG/SPU/KVAG source conversion with independent samples and retained compatibility boundaries.</summary>
public sealed class VagSourceConversionTests
{
    /// <summary>Mono sources preserve authored rates, overrides, first-end behavior and complete-block partial-tail flooring.</summary>
    /// <param name="kind">Headered VAG, raw SPU or malformed-header fallback.</param>
    /// <param name="forwardOnly">Whether source preparation must retain a bounded snapshot.</param>
    /// <param name="rateOverride">The original optional sample-rate override.</param>
    /// <param name="endEarly">Whether an early end marker truncates an otherwise complete extent.</param>
    [Theory]
    [InlineData("vagp", false, 0, false)]
    [InlineData("raw", false, 0, false)]
    [InlineData("vagp", true, 11025, false)]
    [InlineData("raw", true, 44100, false)]
    [InlineData("raw", false, 0, true)]
    [InlineData("malformed", false, 0, false)]
    public void MonoSourcePreservesSamplesRatesAndFallback(string kind, bool forwardOnly, int rateOverride, bool endEarly)
    {
        using var directory = new AudioConversionTestDirectory();
        using var cursor = new VagConversionTestStream(kind == "malformed" ? "vagp" : kind,
            3 * 16 + (kind == "raw" ? 5 : 0), seekable: !forwardOnly)
        {
            EndLeft = endEarly ? 1 : -1
        };
        if (kind == "malformed")
        {
            BinaryPrimitives.WriteInt32BigEndian(cursor.Header.AsSpan(16), 0);
        }
        using var source = new WavePassThroughTestSource("original.vag", () => cursor);

        var result = VagDecoder.ConvertSourceToWav(source, "converted", directory.Path, rateOverride,
            TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        var rate = kind == "vagp" ? 32000 : 22050;
        if (rateOverride > 0)
        {
            rate = rateOverride;
        }
        var frames = (endEarly ? 2 : 3) * 28;
        if (kind == "malformed")
        {
            frames = 28;
        }
        var path = Path.Combine(directory.Path, "converted.wav");
        AssertWave(path, rate, 1, frames);
        if (kind == "malformed")
        {
            using var original = new VagConversionTestStream("vagp", 3 * 16);
            BinaryPrimitives.WriteInt32BigEndian(original.Header.AsSpan(16), 0);
#pragma warning disable xUnit1051 // Exercise the public compatibility overload, whose token is CancellationToken.None.
            var legacy = VagDecoder.ConvertToWav(SmallBytes(original), "legacy", directory.Path);
#pragma warning restore xUnit1051
            Assert.True(legacy.Success, legacy.ErrorMessage);
            Assert.Equal(File.ReadAllBytes(Path.Combine(directory.Path, "legacy.wav")), File.ReadAllBytes(path));
        }
        else
        {
            using var output = File.OpenRead(path);
            foreach (var index in new[] { 0, 1, 27, frames - 1 })
            {
                AssertSample(output, index, (short)(index % 2 + 1));
            }
        }
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
        Assert.InRange(cursor.MaximumRequestedBytes, 1, 65536);
    }

    /// <summary>Filter-one history from constant two-nibbles reaches seventeen and remains continuous across blocks and windows.</summary>
    [Fact]
    public void MonoHistorySurvivesWindowBoundaries()
    {
        using var directory = new AudioConversionTestDirectory();
        using var cursor = new VagConversionTestStream("raw", 2000 * 16) { SpuHeaderByte = 0x1C, PackedByte = 0x22 };
        using var source = new WavePassThroughTestSource("history.vag", () => cursor);

        var result = VagDecoder.ConvertSourceToWav(source, "history", directory.Path,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        var path = Path.Combine(directory.Path, "history.wav");
        AssertWave(path, 22050, 1, 56000);
        using var output = File.OpenRead(path);
        foreach (var index in new[] { 0, 1, 15, 28, 32760, 55999 })
        {
            AssertSample(output, index, (short)Math.Min(index + 2, 17));
        }
        Assert.Equal(0, source.Reads);
    }

    /// <summary>A valid header with an incomplete declared payload retains the exact original truncation diagnostic.</summary>
    [Fact]
    public void TruncatedVagDeclarationCannotPublish()
    {
        using var directory = new AudioConversionTestDirectory();
        using var cursor = new VagConversionTestStream("vagp", 16);
        BinaryPrimitives.WriteInt32BigEndian(cursor.Header.AsSpan(12), 32);
        using var source = new WavePassThroughTestSource("truncated.vag", () => cursor);

        var result = VagDecoder.ConvertSourceToWav(source, "truncated", directory.Path,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("VAG payload is truncated: header declares 32 bytes, but only 16 bytes are available.", result.ErrorMessage);
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Path));
        Assert.True(cursor.Closed);
        Assert.Equal(0, source.Reads);
    }

    /// <summary>Correlated chunk envelopes retain signed channel identity, shorter ends and aligned left-only tails.</summary>
    /// <param name="variant">The independently authored channel and tail layout.</param>
    [Theory]
    [InlineData("normal")]
    [InlineData("left-tail")]
    [InlineData("short-right")]
    [InlineData("partial-after-end")]
    public void StereoSourceKeepsChunkMappingAndShortestTimeline(string variant)
    {
        using var directory = new AudioConversionTestDirectory();
        var chunk = VagConversionTestStream.StereoChunkBytes;
        var bytes = 4L * chunk;
        if (variant == "left-tail")
        {
            bytes += chunk;
        }
        if (variant == "partial-after-end")
        {
            bytes += 15;
        }
        using var cursor = new VagConversionTestStream("stereo", bytes)
        {
            EndRight = variant == "short-right" ? 7000 : -1,
            EndLeft = variant == "partial-after-end" ? 12287 : -1
        };
        using var source = new WavePassThroughTestSource("music", () => cursor);

        var result = VagDecoder.ConvertSourceToWav(source, "music", directory.Path,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        var frames = variant == "short-right" ? 7001 * 28 : 12288 * 28;
        var path = Path.Combine(directory.Path, "music.wav");
        AssertWave(path, 48000, 2, frames);
        using var output = File.OpenRead(path);
        foreach (var frame in new[] { 0, 100 * 28, 6144 * 28, frames - 1 })
        {
            var amplitude = frame / 28 / 100 % 2 == 0 ? 7 * 512 : 512;
            AssertSample(output, frame * 2L, (short)amplitude);
            AssertSample(output, frame * 2L + 1, (short)-amplitude);
        }
        Assert.Equal(0, source.Reads);
        Assert.InRange(cursor.MaximumRequestedBytes, 1, 65536);
        Assert.True(cursor.Closed);
    }

    /// <summary>A partial channel without an earlier end cannot publish a misleading truncated stereo WAV.</summary>
    /// <param name="right">Whether the final partial block belongs to the right lane.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StereoPartialTailWithoutEndRetainsDiagnostic(bool right)
    {
        using var directory = new AudioConversionTestDirectory();
        var chunk = VagConversionTestStream.StereoChunkBytes;
        using var cursor = new VagConversionTestStream("stereo", 4L * chunk + (right ? chunk : 0) + 15);
        using var source = new WavePassThroughTestSource("partial", () => cursor);

        var result = VagDecoder.ConvertSourceToWav(source, "partial", directory.Path,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal($"Stereo music {(right ? "right" : "left")} channel has a 15-byte partial SPU-ADPCM block without an earlier end marker.", result.ErrorMessage);
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Path));
        Assert.Equal(0, source.Reads);
    }

    /// <summary>KVAG high-first nibbles retain independent stereo predictors and mono sequencing across bounded windows.</summary>
    /// <param name="channels">One predictor or two independently updated channel predictors.</param>
    /// <param name="forwardOnly">Whether bounded preparation must retain the complete original extent.</param>
    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    public void KvagSourcePreservesNibbleOrderAndSeparateStates(int channels, bool forwardOnly)
    {
        using var directory = new AudioConversionTestDirectory();
        using var cursor = new VagConversionTestStream("kvag", 40001, seekable: !forwardOnly) { PackedByte = 0x12 };
        BinaryPrimitives.WriteUInt16LittleEndian(cursor.Header.AsSpan(12), (ushort)(channels - 1));
        using var source = new WavePassThroughTestSource("original.kvag", () => cursor);

        var result = KvagAudio.ConvertSourceToWav(source, "kvag", directory.Path, 11025,
            TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        var path = Path.Combine(directory.Path, "kvag.wav");
        AssertWave(path, 11025, channels, 80002 / channels);
        using var output = File.OpenRead(path);
        foreach (var index in new[] { 0, 1, 2, 3, 32768, 80001 })
        {
            long expected;
            if (channels == 2)
            {
                expected = (index / 2L + 1) * (index % 2 == 0 ? 1 : 3);
            }
            else
            {
                expected = index % 2 == 0 ? index / 2L * 4 + 1 : (index / 2L + 1) * 4;
            }
            AssertSample(output, index, (short)Math.Min(expected, short.MaxValue));
        }
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.InRange(cursor.MaximumRequestedBytes, 1, 65536);
    }

    /// <summary>Prepared conversion retains independent channel predictors across bounded windows without changing its input.</summary>
    /// <param name="channels">One shared mono state or two independent interleaved states.</param>
    /// <param name="rateOverride">A positive effective rate or a nonpositive authored-rate request.</param>
    [Theory]
    [InlineData(1, 0)]
    [InlineData(1, 24000)]
    [InlineData(2, -1)]
    [InlineData(2, 24000)]
    public void PreparedKvagPreservesPcmAcrossWindowBoundaries(int channels, int rateOverride)
    {
        using var directory = new AudioConversionTestDirectory();
        using var encoded = new VagConversionTestStream("kvag", 40001) { PackedByte = 0x12 };
        BinaryPrimitives.WriteUInt16LittleEndian(encoded.Header.AsSpan(12), (ushort)(channels - 1));
        var payload = SmallBytes(encoded);
        var original = payload.ToArray();

#pragma warning disable xUnit1051 // Exercise the public compatibility overload, whose token is CancellationToken.None.
        var result = KvagAudio.ConvertToWav(payload, "prepared", directory.Path, rateOverride);
#pragma warning restore xUnit1051

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Equal(original, payload);
        var path = Path.Combine(directory.Path, "prepared.wav");
        AssertWave(path, rateOverride > 0 ? rateOverride : 22050, channels, 80002 / channels);
        using var output = File.OpenRead(path);
        ReadOnlySpan<int> indices = [0, 1, 2, 3, 32766, 32767, 32768, 32769, 65536, 80001];
        foreach (var index in indices)
        {
            // Nibbles 1 and 2 keep the step index at zero: mono adds 1 then 3;
            // stereo adds 1 on the left and 3 on the right, independently.
            long expected;
            if (channels == 2)
            {
                expected = (index / 2L + 1) * (index % 2 == 0 ? 1 : 3);
            }
            else
            {
                expected = index % 2 == 0 ? index / 2L * 4 + 1 : (index / 2L + 1) * 4;
            }
            AssertSample(output, index, (short)Math.Min(expected, short.MaxValue));
        }
        Assert.Single(Directory.EnumerateFiles(directory.Path));
    }

    /// <summary>Malformed bytes and failed final publication preserve existing destinations and leave no staging file.</summary>
    /// <param name="directoryConflict">Whether a valid conversion encounters an existing directory at its WAV destination.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreparedKvagFailurePreservesExistingDestination(bool directoryConflict)
    {
        using var directory = new AudioConversionTestDirectory();
        using var encoded = new VagConversionTestStream("kvag", 32) { PackedByte = 0x12 };
        var payload = SmallBytes(encoded);
        var path = Path.Combine(directory.Path, "prepared.wav");
        byte[] original = [0x51, 0x72, 0x19, 0x05];
        var retained = path;
        if (directoryConflict)
        {
            Directory.CreateDirectory(path);
            retained = Path.Combine(path, "retained.bin");
        }
        else
        {
            payload[4] ^= 1; // Declared size no longer matches the prepared bytes.
        }
        File.WriteAllBytes(retained, original);

#pragma warning disable xUnit1051 // Exercise the public compatibility overload, whose token is CancellationToken.None.
        var result = KvagAudio.ConvertToWav(payload, "prepared", directory.Path);
#pragma warning restore xUnit1051

        Assert.False(result.Success);
        Assert.Equal(original, File.ReadAllBytes(retained));
        Assert.Single(Directory.EnumerateFileSystemEntries(directory.Path));
        if (!directoryConflict)
        {
            Assert.Equal("Invalid or truncated KVAG audio.", result.ErrorMessage);
        }
    }

    /// <summary>The byte compatibility entry point retains its null-input diagnostic without creating output.</summary>
    [Fact]
    public void PreparedKvagNullInputRetainsInvalidCarrierDiagnostic()
    {
        using var directory = new AudioConversionTestDirectory();

#pragma warning disable xUnit1051 // Exercise the public compatibility overload, whose token is CancellationToken.None.
        var result = KvagAudio.ConvertToWav(null!, "prepared", directory.Path);
#pragma warning restore xUnit1051

        Assert.False(result.Success);
        Assert.Equal("Invalid or truncated KVAG audio.", result.ErrorMessage);
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Path));
    }

    /// <summary>The existing 64 MiB KVAG limit rejects a matching virtual declaration before allocating or decoding its body.</summary>
    [Fact]
    public void OversizedKvagDeclarationRemainsUnsupported()
    {
        using var directory = new AudioConversionTestDirectory();
        using var cursor = new VagConversionTestStream("kvag", 64L * 1024 * 1024 + 1) { PackedByte = 0x12, ReadableLimit = 48 };
        using var source = new WavePassThroughTestSource("oversized.kvag", () => cursor);

        var result = KvagAudio.ConvertSourceToWav(source, "oversized", directory.Path,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Contains("Invalid or truncated KVAG audio", result.ErrorMessage);
        Assert.InRange(cursor.BytesRead, 0, 48);
        Assert.Equal(0, source.Reads);
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Path));
    }

    /// <summary>Prepared VAGp, raw SPU and chunked stereo retain literal PCM and rates across bounded writer windows.</summary>
    /// <param name="kind">The independently generated VAGp, raw SPU or correlated stereo layout.</param>
    /// <param name="rateOverride">A positive effective rate or zero to preserve the authored/default rate.</param>
    [Theory]
    [InlineData("vagp", 0)]
    [InlineData("vagp", 44100)]
    [InlineData("raw", 0)]
    [InlineData("raw", 11025)]
    [InlineData("stereo", 0)]
    [InlineData("stereo", 24000)]
    public void PreparedSpuPreservesIndependentPcmAcrossWindows(string kind, int rateOverride)
    {
        using var directory = new AudioConversionTestDirectory();
        var stereo = kind == "stereo";
        using var encoded = new VagConversionTestStream(kind,
            stereo ? 4L * VagConversionTestStream.StereoChunkBytes : 2000 * 16)
        {
            SpuHeaderByte = 0x1C,
            PackedByte = 0x22
        };
        var payload = SmallBytes(encoded);
        var original = payload.ToArray();

#pragma warning disable xUnit1051 // Exercise the public compatibility overload, whose token is CancellationToken.None.
        var result = VagDecoder.ConvertToWav(payload, "prepared", directory.Path, rateOverride);
#pragma warning restore xUnit1051

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Equal(original, payload);
        var channels = stereo ? 2 : 1;
        var frames = stereo ? 12288 * 28 : 2000 * 28;
        var authoredRate = kind switch
        {
            "vagp" => 32000,
            "stereo" => 48000,
            _ => 22050
        };
        var path = Path.Combine(directory.Path, "prepared.wav");
        AssertWave(path, rateOverride > 0 ? rateOverride : authoredRate, channels, frames);
        using var output = File.OpenRead(path);
        if (stereo)
        {
            // Shift-three, filter-zero blocks contain signed nibbles +/-7 or +/-1,
            // switching every hundred blocks. Channels have opposite signs.
            foreach (var frame in new[] { 0, 27, 28, 2799, 2800, 32759, 32760, 32761,
                         6144 * 28 - 1, 6144 * 28, 6144 * 28 + 1, frames - 1 })
            {
                var amplitude = frame / 28 / 100 % 2 == 0 ? 7 * 512 : 512;
                AssertSample(output, frame * 2L, (short)amplitude);
                AssertSample(output, frame * 2L + 1, (short)-amplitude);
            }
        }
        else
        {
            // Filter-one constant nibbles reach seventeen; resetting history at the
            // 32760-sample writer boundary would emit two again and fail this oracle.
            foreach (var index in new[] { 0, 1, 14, 15, 27, 28, 32759, 32760, 32761, frames - 1 })
            {
                AssertSample(output, index, (short)Math.Min(index + 2, 17));
            }
        }
        Assert.Single(Directory.EnumerateFiles(directory.Path));
    }

    /// <summary>The internal prepared-byte adapters preserve the original pre-canceled token without creating output.</summary>
    /// <param name="kvag">Whether to exercise SSI KVAG rather than Sony SPU conversion.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreparedByteAdapterPreCancellationRetainsTokenAndOutput(bool kvag)
    {
        using var directory = new AudioConversionTestDirectory();
        using var encoded = new VagConversionTestStream(kvag ? "kvag" : "vagp", 32);
        var payload = SmallBytes(encoded);
        var original = payload.ToArray();
        var output = Path.Combine(directory.Path, "not-created");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.Cancel();

        var actual = Assert.Throws<OperationCanceledException>(() =>
        {
            if (kvag)
            {
                KvagAudio.ConvertToWav(payload, "prepared", output, 0, cancellation.Token);
            }
            else
            {
                VagDecoder.ConvertToWav(payload, "prepared", output, 0, cancellation.Token);
            }
        });

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Equal(original, payload);
        Assert.False(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Path));
    }

    /// <summary>A canceled prepared operation preserves its token and cannot substitute an unavailable original source.</summary>
    /// <param name="kvag">Whether the prepared payload selects KVAG instead of VAG.</param>
    /// <returns>Completion after admission cancellation, unchanged bytes and zero source/output access are checked.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreparedOperationPreCancellationDoesNotAdmitOriginalSource(bool kvag)
    {
        using var directory = new AudioConversionTestDirectory();
        using var encoded = new VagConversionTestStream(kvag ? "kvag" : "vagp", 32);
        var payload = SmallBytes(encoded);
        var original = payload.ToArray();
        using var source = new WavePassThroughTestSource("prepared.vag",
            () => throw new InvalidOperationException("Prepared cancellation cannot open the original source."),
            Path.Combine(directory.Path, "absent", "prepared.vag"));
        var output = Path.Combine(directory.Path, "not-created");
        var request = new AudioConversionRequest(source, source.EntryName, kvag ? "KVAG" : "VAG", output, "prepared")
        {
            Payload = payload
        };
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();

        var actual = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new AudioConversionOperation().ExecuteAsync(request, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Equal(original, payload);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.False(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Path));
    }

    /// <summary>Prepared SPU admission and destination failures preserve existing files and leave no stage behind.</summary>
    /// <param name="directoryConflict">Whether valid bytes encounter a directory instead of malformed bytes encountering a file.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreparedSpuFailurePreservesExistingDestination(bool directoryConflict)
    {
        using var directory = new AudioConversionTestDirectory();
        using var encoded = new VagConversionTestStream("vagp", 32);
        var payload = SmallBytes(encoded);
        var originalPayload = payload.ToArray();
        var path = Path.Combine(directory.Path, "prepared.wav");
        var retained = path;
        byte[] originalOutput = [0x53, 0x74, 0x21, 0x08];
        if (directoryConflict)
        {
            Directory.CreateDirectory(path);
            retained = Path.Combine(path, "retained.bin");
        }
        else
        {
            BinaryPrimitives.WriteInt32BigEndian(payload.AsSpan(12), 48);
            originalPayload = payload.ToArray();
        }
        File.WriteAllBytes(retained, originalOutput);

#pragma warning disable xUnit1051 // Exercise the public compatibility overload, whose token is CancellationToken.None.
        var result = VagDecoder.ConvertToWav(payload, "prepared", directory.Path);
#pragma warning restore xUnit1051

        Assert.False(result.Success);
        Assert.Equal(0, result.SamplesWritten);
        Assert.Equal(originalPayload, payload);
        Assert.Equal(originalOutput, File.ReadAllBytes(retained));
        Assert.Single(Directory.EnumerateFileSystemEntries(directory.Path));
        if (!directoryConflict)
        {
            Assert.Equal("VAG payload is truncated: header declares 48 bytes, but only 32 bytes are available.",
                result.ErrorMessage);
        }
    }

    /// <summary>Prepared SPU or KVAG bytes retain precedence over unavailable physical hints and original cursors.</summary>
    /// <param name="kvag">Whether the prepared bytes use KVAG instead of SPU.</param>
    /// <returns>Completion after exact output and unchanged-payload checks.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreparedPayloadCannotAdmitSource(bool kvag)
    {
        using var directory = new AudioConversionTestDirectory();
        using var encoded = new VagConversionTestStream(kvag ? "kvag" : "vagp", 32) { PackedByte = kvag ? (byte)0x12 : (byte)0x21 };
        var payload = SmallBytes(encoded);
        var original = payload.ToArray();
        using var source = new WavePassThroughTestSource("prepared.vag",
            () => throw new InvalidOperationException("Prepared VAG/KVAG cannot open its original source."),
            Path.Combine(directory.Path, "absent", "prepared.vag"));
        var request = new AudioConversionRequest(source, source.EntryName, kvag ? "KVAG" : "VAG", directory.Path, "prepared") { Payload = payload };

        var result = await new AudioConversionOperation().ExecuteAsync(request, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(original, payload);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        AssertWave(Path.Combine(directory.Path, "prepared.wav"), kvag ? 22050 : 32000, 1, kvag ? 64 : 56);
    }

    /// <summary>Synchronous and asynchronous operation routes preserve exact source identity and renamed output defaults.</summary>
    /// <param name="asynchronous">Whether the asynchronous handler is exercised.</param>
    /// <param name="physical">Whether a physical hint must not replace the supplied cursor.</param>
    /// <param name="stem">The unchanged or renamed output stem.</param>
    /// <returns>Completion after original-source and output assertions.</returns>
    [Theory]
    [InlineData(false, false, "renamed")]
    [InlineData(false, true, "original")]
    [InlineData(true, true, "renamed")]
    public async Task SourceDispatchPreservesPhysicalAndRenamedRoutes(bool asynchronous, bool physical, string stem)
    {
        using var directory = new AudioConversionTestDirectory();
        using var cursor = new VagConversionTestStream("vagp", 32);
        using var source = new WavePassThroughTestSource("original.vag", () => cursor,
            physical ? Path.Combine(directory.Path, "absent", "original.vag") : null);
        var request = new AudioConversionRequest(source, source.EntryName, "VAG", directory.Path, stem, 44100);
        var token = TestContext.Current.CancellationToken;

        var result = asynchronous ? await new AudioConversionOperation().ExecuteAsync(request, token)
            : AudioConversionOperations.Execute(request, token);

        Assert.True(result.Success, result.ErrorMessage);
        AssertWave(Path.Combine(directory.Path, stem + ".wav"), 44100, 1, 56);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>Actual source failure or cancellation retains the prior destination instead of publishing partial PCM.</summary>
    /// <param name="cancel">Whether the controlled read cancels rather than throwing the original input error.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InterruptedSourcePreservesOriginalFailureAndOutput(bool cancel)
    {
        using var directory = new AudioConversionTestDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var destination = Path.Combine(directory.Path, "converted.wav");
        var original = "previous complete WAV"u8.ToArray();
        File.WriteAllBytes(destination, original);
        var failure = new IOException("Original VAG source failed.");
        VagConversionTestStream? cursor = null;
        cursor = new VagConversionTestStream("vagp", 4000 * 16)
        {
            AfterRead = () =>
            {
                if (cursor is not { BytesRead: > 20000 })
                {
                    return;
                }
                if (cancel)
                {
                    cancellation.Cancel();
                }
                else
                {
                    throw failure;
                }
            }
        };
        using var ownedCursor = cursor;
        using var source = new WavePassThroughTestSource("interrupted.vag", () => cursor);

        var actual = Assert.ThrowsAny<Exception>(() =>
        {
            _ = VagDecoder.ConvertSourceToWav(source, "converted", directory.Path, cancellationToken: cancellation.Token);
        });

        if (cancel)
        {
            Assert.Equal(cancellation.Token, Assert.IsType<OperationCanceledException>(actual).CancellationToken);
        }
        else
        {
            Assert.Same(failure, actual);
        }
        Assert.Equal(original, File.ReadAllBytes(destination));
        Assert.Single(Directory.EnumerateFileSystemEntries(directory.Path));
        Assert.True(cursor.Closed);
        Assert.Equal(0, source.Reads);
    }

    /// <summary>A successful conversion retains output and its cursor ahead of the caller lease when source closure fails.</summary>
    /// <returns>Completion after one failed retained-owner retry and successful ordered retirement.</returns>
    [Fact]
    public async Task FailedCursorCloseRetainsOutputAndCallerLease()
    {
        using var directory = new AudioConversionTestDirectory();
        var failure = new IOException("VAG cursor is still held.");
        using var cursor = new VagConversionTestStream("vagp", 32) { CloseFailure = failure, CloseFailuresRemaining = 2 };
        using var source = new WavePassThroughTestSource("owned.vag", () => cursor);
        var lease = new AssetInputRetirementFixture("lease", []);

        var actual = Assert.Throws<IOException>(() =>
        {
            _ = VagDecoder.ConvertSourceToWav(source, "owned", directory.Path, cancellationToken: TestContext.Current.CancellationToken);
        });

        Assert.Same(failure, actual);
        Assert.True(Assert.IsType<AudioConvertResult>(actual.Data["AudioSourceInput.OperationResult"]).Success);
        AssertWave(Path.Combine(directory.Path, "owned.wav"), 32000, 1, 56);
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        var owner = new MediaInputOwner(retirement, new ExploreArchiveOwner(lease));
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => owner.DisposeAsync().AsTask()));
        Assert.Equal(0, lease.Attempts);
        await owner.DisposeAsync();
        Assert.True(cursor.Closed);
        Assert.Equal(1, lease.SuccessfulDisposals);
        Assert.False(source.Disposed);
    }

    /// <summary>Small valid mono source probes retain independently known frames and the original byte metadata.</summary>
    /// <param name="headered">Whether the original source uses an authored VAGp header.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SourceProbePreservesKnownMonoMetadata(bool headered)
    {
        using var cursor = new VagConversionTestStream(headered ? "vagp" : "raw", 48);
        using var original = new VagConversionTestStream(headered ? "vagp" : "raw", 48);
        var legacy = VagDecoder.Probe(SmallBytes(original));
        using var source = new WavePassThroughTestSource("metadata.vag", () => cursor);

        var result = VagDecoder.ProbeSource(source, TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal(legacy, result);
        Assert.Equal(84 / (double)(headered ? 32000 : 22050), result.DurationSeconds);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
    }

    /// <summary>Ordinary VAG candidates use only a discriminator while competing mobile signatures retain complete classification.</summary>
    /// <param name="kind">The original VAGp, raw SPU, KVAG or competing Ogg prefix.</param>
    /// <param name="completePayload">Whether the existing mobile parser still requires complete input bytes.</param>
    /// <returns>Completion after the original bytes are stored and the classification boundary is checked.</returns>
    [Theory]
    [InlineData("vagp", false)]
    [InlineData("raw", false)]
    [InlineData("kvag", false)]
    [InlineData("ogg", true)]
    public async Task ContentRoutingReadsOnlySupportedDiscriminator(string kind, bool completePayload)
    {
        using var directory = new AudioConversionTestDirectory();
        using var fixture = new VagConversionTestStream(kind, 32);
        var original = SmallBytes(fixture);
        if (kind == "ogg")
        {
            "OggS"u8.CopyTo(original);
        }
        var path = Path.Combine(directory.Path, kind == "kvag" ? "original.bin" : "original.vag");
        await File.WriteAllBytesAsync(path, original, TestContext.Current.CancellationToken);

        var actual = MobileAudioFormatSupport.ReadContentProbeData(path, out var isCompletePayload,
            TestContext.Current.CancellationToken);

        Assert.Equal(completePayload, isCompletePayload);
        if (completePayload)
        {
            Assert.Equal(original, actual);
        }
        else
        {
            Assert.InRange(actual.Length, 1, 6);
            Assert.Equal(original[..6], actual);
        }
    }

    /// <summary>Archive-style VAG routing reads only its original discriminator and retires the cursor without owning its caller.</summary>
    /// <param name="kvag">Whether a renamed KVAG magic prefix competes with the raw VAG extension route.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SourceContentRoutingRetiresOnlyOwnedCursor(bool kvag)
    {
        using var cursor = new VagConversionTestStream(kvag ? "kvag" : "raw", 32) { ReadableLimit = 6 };
        using var source = new WavePassThroughTestSource(kvag ? "original.bin" : "original.vag", () => cursor);

        var actual = MobileAudioFormatSupport.ReadContentProbeData(source, out var isCompletePayload,
            TestContext.Current.CancellationToken);

        byte[] expected = kvag ? [(byte)'K', (byte)'V', (byte)'A', (byte)'G', 32, 0]
            : [0x0C, 0, 0x21, 0x21, 0x21, 0x21];
        Assert.Equal(expected, actual);
        Assert.False(isCompletePayload);
        Assert.Equal(0, source.Reads);
        Assert.Equal(6, cursor.BytesRead);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>One original Zodiac archive song converts through retained source cursors to independent FFmpeg PCM.</summary>
    /// <returns>Completion after bounded source and published-payload hashing with the archive retained through every read.</returns>
    [Fact]
    public async Task ArchivedKvagSourceMatchesIndependentFfmpegGolden()
    {
        const string song = "thps402.vag";
        var paths = new TestPaths();
        var builds = paths.SampleBuildsDir;
        Assert.SkipWhen(builds is null || !File.Exists(Path.Combine(builds, "mobile-catalog.json")),
            "Mobile corpus unavailable.");
        using var catalog = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(builds, "mobile-catalog.json"),
            TestContext.Current.CancellationToken));
        var variant = Assert.Single(catalog.RootElement.GetProperty("variants").EnumerateArray(), item =>
            item.GetProperty("status").GetString() == "imported" &&
            item.GetProperty("title").GetProperty("platform").GetString() == "Zodiac");
        var root = Path.Combine(builds, variant.GetProperty("outputPath").GetString()!);
        var archivePath = Directory.EnumerateFiles(root, "THSL.dat", SearchOption.AllDirectories).Single();
        Assert.NotNull(paths.GoldenFilesDir);
        using var golden = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(paths.GoldenFilesDir, "MobileAudio.json"),
            TestContext.Current.CancellationToken));
        var expected = Assert.Single(golden.RootElement.GetProperty("kvag").EnumerateArray(), item =>
            item.GetProperty("name").GetString() == song);
        using var archive = ArchiveFileSystem.TryOpen(archivePath);
        Assert.NotNull(archive);
        var backend = ArchiveAssetBackend.TryBorrowLegacy(archive);
        Assert.NotNull(backend);
        var source = new ArchiveAssetSource(backend, Assert.Single(archive.Entries, entry => entry.Name == song));
        var token = TestContext.Current.CancellationToken;
        await using (var original = source.OpenRead(token))
        {
            Assert.Equal(expected.GetProperty("sourceSha256").GetString(),
                Convert.ToHexStringLower(await SHA256.HashDataAsync(original, token)));
        }
        using var directory = new AudioConversionTestDirectory();

        var result = KvagAudio.ConvertSourceToWav(source, "archived", directory.Path, cancellationToken: token);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.SamplesWritten);
        await using var output = File.OpenRead(Path.Combine(directory.Path, "archived.wav"));
        var header = new byte[44];
        await output.ReadExactlyAsync(header, token);
        var pcmBytes = expected.GetProperty("pcmBytes").GetInt32();
        Assert.True(header.AsSpan(0, 4).SequenceEqual("RIFF"u8));
        Assert.Equal((uint)pcmBytes, BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(40)));
        Assert.Equal(44L + pcmBytes, output.Length);
        Assert.Equal(expected.GetProperty("pcmSha256").GetString(),
            Convert.ToHexStringLower(await SHA256.HashDataAsync(output, token)));
    }

    /// <summary>The public file facade preserves source bytes, dotted stems, format rates and closed input handles.</summary>
    /// <param name="kind">The literal VAGp, raw SPU, correlated stereo or KVAG input layout.</param>
    /// <param name="rateOverride">A representative positive rate or zero for authored/default timing.</param>
    [Theory]
    [InlineData("vagp", 0)]
    [InlineData("raw", 0)]
    [InlineData("raw", 44100)]
    [InlineData("stereo", 24000)]
    [InlineData("kvag", 0)]
    [InlineData("kvag", 11025)]
    public void FileFacadePreservesFormatDefaultsStemAndClosedInput(string kind, int rateOverride)
    {
        using var directory = new AudioConversionTestDirectory();
        using var encoded = new VagConversionTestStream(kind,
            kind == "stereo" ? 4L * VagConversionTestStream.StereoChunkBytes : 32)
        {
            PackedByte = kind == "kvag" ? (byte)0x12 : (byte)0x21
        };
        var original = SmallBytes(encoded);
        var input = Path.Combine(directory.Path, "Clip.With.Dots." + kind);
        var output = Path.Combine(directory.Path, "exports");
        File.WriteAllBytes(input, original);

        var result = VagDecoder.ConvertToWav(input, output, rateOverride);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Equal(original, File.ReadAllBytes(input));
        var path = Path.Combine(output, "Clip.With.Dots.wav");
        Assert.Equal(path, Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories)));
        var authoredRate = kind switch
        {
            "vagp" => 32000,
            "stereo" => 48000,
            _ => 22050
        };
        var frames = kind switch
        {
            "stereo" => 12288 * 28,
            "kvag" => 64,
            _ => 56
        };
        AssertWave(path, rateOverride > 0 ? rateOverride : authoredRate, kind == "stereo" ? 2 : 1, frames);
        using var wave = File.OpenRead(path);
        AssertSample(wave, 0, kind == "stereo" ? (short)(7 * 512) : (short)1);
        if (kind == "stereo")
        {
            AssertSample(wave, 1, (short)(-7 * 512));
        }
        using var exclusive = new FileStream(input, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(original.Length, exclusive.Length);
    }

    /// <summary>A missing file retains the ordinary file-read diagnostic without creating its output directory.</summary>
    [Fact]
    public void FileFacadeMissingInputRetainsIoDiagnosticAndNoOutput()
    {
        using var directory = new AudioConversionTestDirectory();
        var input = Path.Combine(directory.Path, "missing.vag");
        var output = Path.Combine(directory.Path, "not-created");
        var expected = Assert.Throws<FileNotFoundException>(() => { _ = File.ReadAllBytes(input); });

        var result = VagDecoder.ConvertToWav(input, output);

        Assert.False(result.Success);
        Assert.Equal(expected.Message, result.ErrorMessage);
        Assert.Equal(0, result.SamplesWritten);
        Assert.False(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Path));
    }

    /// <summary>The deliberate source-alias repair rejects a WAV-named source rather than replacing its original encoded bytes.</summary>
    [Fact]
    public void FileFacadeRejectsSamePathOutputAndClosesOriginalInput()
    {
        using var directory = new AudioConversionTestDirectory();
        using var encoded = new VagConversionTestStream("vagp", 32);
        var original = SmallBytes(encoded);
        var input = Path.Combine(directory.Path, "original.wav");
        File.WriteAllBytes(input, original);

        var result = VagDecoder.ConvertToWav(input, directory.Path);

        Assert.False(result.Success);
        Assert.Equal(0, result.SamplesWritten);
        Assert.Contains("protected source", result.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(original, File.ReadAllBytes(input));
        Assert.Equal(input, Assert.Single(Directory.EnumerateFileSystemEntries(directory.Path)));
        using var exclusive = new FileStream(input, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(original.Length, exclusive.Length);
    }

    /// <summary>A conflicting WAV directory keeps its marker and original source while the facade retires every opened input handle.</summary>
    [Fact]
    public void FileFacadeDestinationConflictPreservesMarkerAndClosesInput()
    {
        using var directory = new AudioConversionTestDirectory();
        using var encoded = new VagConversionTestStream("vagp", 32);
        var original = SmallBytes(encoded);
        var input = Path.Combine(directory.Path, "original.vag");
        File.WriteAllBytes(input, original);
        var output = Path.Combine(directory.Path, "exports");
        var conflicting = Path.Combine(output, "original.wav");
        Directory.CreateDirectory(conflicting);
        var marker = Path.Combine(conflicting, "retained.bin");
        byte[] sentinel = [0x56, 0x34, 0x12, 0x07];
        File.WriteAllBytes(marker, sentinel);

        var result = VagDecoder.ConvertToWav(input, output);

        Assert.False(result.Success);
        Assert.Equal(0, result.SamplesWritten);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        Assert.Equal(original, File.ReadAllBytes(input));
        Assert.Equal(sentinel, File.ReadAllBytes(marker));
        Assert.Equal(conflicting, Assert.Single(Directory.EnumerateFileSystemEntries(output)));
        Assert.Equal(marker, Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories)));
        using var exclusive = new FileStream(input, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(original.Length, exclusive.Length);
    }

    /// <summary>Materializes only a small explicit compatibility fixture from an independently generated cursor.</summary>
    /// <param name="input">Borrowed small virtual input, positioned at its start.</param>
    /// <returns>Small original bytes for the retained byte API.</returns>
    private static byte[] SmallBytes(Stream input)
    {
        using var output = new MemoryStream();
        input.CopyTo(output);
        return output.ToArray();
    }

    /// <summary>Checks concrete WAV format and complete-frame extent without loading its payload.</summary>
    /// <param name="path">The actual published WAV.</param>
    /// <param name="rate">Independent expected rate.</param>
    /// <param name="channels">Independent expected channel count.</param>
    /// <param name="frames">Independent complete frame count.</param>
    private static void AssertWave(string path, int rate, int channels, long frames)
    {
        using var output = File.OpenRead(path);
        Span<byte> header = stackalloc byte[44];
        output.ReadExactly(header);
        Assert.Equal(44 + frames * channels * 2, output.Length);
        Assert.True(header[..4].SequenceEqual("RIFF"u8));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(header[20..]));
        Assert.Equal(channels, BinaryPrimitives.ReadUInt16LittleEndian(header[22..]));
        Assert.Equal(rate, BinaryPrimitives.ReadInt32LittleEndian(header[24..]));
        Assert.Equal(frames * channels * 2, BinaryPrimitives.ReadUInt32LittleEndian(header[40..]));
    }

    /// <summary>Checks one independently expected signed PCM sample through a fixed two-byte read.</summary>
    /// <param name="output">Borrowed WAV cursor.</param>
    /// <param name="index">Interleaved sample index.</param>
    /// <param name="expected">Independent expected signed sample.</param>
    private static void AssertSample(Stream output, long index, short expected)
    {
        output.Position = 44 + index * 2;
        Span<byte> bytes = stackalloc byte[2];
        output.ReadExactly(bytes);
        Assert.Equal(expected, BinaryPrimitives.ReadInt16LittleEndian(bytes));
    }
}
