using System.Buffers.Binary;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Qualifies bounded SND sources against independently known engine samples and retained operation contracts.</summary>
public sealed class Thug2PcSndSourceTests
{
    /// <summary>Nibble one emits one increment per sample and retains saturation across bounded decoding windows.</summary>
    /// <param name="samples">The independently authored even or odd decoded count.</param>
    /// <param name="forwardOnly">Whether the original source requires bounded seekable preparation.</param>
    [Theory]
    [InlineData(6, false)]
    [InlineData(7, false)]
    [InlineData(40001, false)]
    [InlineData(40001, true)]
    public void SourceConversionPreservesExactSamplesAndOddCount(int samples, bool forwardOnly)
    {
        using var directory = new AudioConversionTestDirectory();
        using var cursor = new Thug2PcSndTestStream(samples, seekable: !forwardOnly, maximumReadBytes: 4096);
        using var source = new WavePassThroughTestSource("original.snd", () => cursor);

        var result = Thug2PcSndDecoder.ConvertSourceToWav(source, "renamed", directory.Path,
            TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.SamplesWritten);
        AssertKnownWav(Path.Combine(directory.Path, "renamed.wav"), samples);
        Assert.InRange(cursor.MaximumRequestedBytes, 1, 65536);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>Source metadata and the duration facade preserve independently known frames and the retained byte probe.</summary>
    /// <param name="forwardOnly">Whether metadata must establish the complete extent through bounded preparation.</param>
    /// <param name="facade">Whether the public duration route is exercised.</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void SourceMetadataPreservesKnownByteDuration(bool forwardOnly, bool facade)
    {
        var legacy = Thug2PcSndDecoder.Probe(SmallBytes(1001));
        using var cursor = new Thug2PcSndTestStream(1001, seekable: !forwardOnly);
        using var source = new WavePassThroughTestSource("metadata.snd", () => cursor);
        var token = TestContext.Current.CancellationToken;

        var duration = facade ? AudioDurationProbe.ProbeSnd(source, token)
            : Thug2PcSndDecoder.ProbeSource(source, token)?.DurationSeconds;

        Assert.NotNull(legacy);
        Assert.Equal((double?)(1001 / 22050.0), duration);
        Assert.Equal((double?)legacy.DurationSeconds, duration);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>The discriminator uses the full original extent, including trailing bytes beyond the first data chunk.</summary>
    /// <param name="trailingForward">Whether a forward-only source has extra bytes reaching the declared decoded extent.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OrdinaryPcmDiscriminatorCannotAdmitPackedSound(bool trailingForward)
    {
        using var directory = new AudioConversionTestDirectory();
        var bytes = SmallBytes(100);
        if (trailingForward)
        {
            // The first data ends at byte 94; the full source reaches the decoded RIFF extent at 244.
            bytes = [.. bytes, .. new byte[150]];
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)(bytes.Length - 8));
        }
        Assert.Null(Thug2PcSndDecoder.Probe(bytes));
        using var source = new WavePassThroughTestSource("ordinary.snd",
            () => new LatePlatformAudioTestStream(bytes, seekable: !trailingForward));

        Assert.Null(Thug2PcSndDecoder.ProbeSource(source, TestContext.Current.CancellationToken));
        var result = Thug2PcSndDecoder.ConvertSourceToWav(source, "rejected", directory.Path,
            TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Contains("RIFF length does not describe a larger decoded stream", result.ErrorMessage);
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Path));
        Assert.Equal(0, source.Reads);
    }

    /// <summary>Malformed markers, clamped tails and post-data garbage retain the original byte-probe classification.</summary>
    /// <param name="variant">The independently altered geometry or trailing layout.</param>
    [Theory]
    [InlineData("tag")]
    [InlineData("alignment")]
    [InlineData("decoded-count")]
    [InlineData("truncated")]
    [InlineData("trailing")]
    public void SourceMetadataRetainsMalformedAndTailClassification(string variant)
    {
        var bytes = SmallBytes(51);
        switch (variant)
        {
            case "tag": BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(20), 0x0069); break;
            case "alignment": BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(32), 1); break;
            case "decoded-count": BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(28), 101); break;
            case "truncated": bytes = bytes[..^1]; break;
            case "trailing": bytes = [.. bytes, 0x62, 0x61, 0x64, 0x21, 0xFF, 0xFF, 0xFF, 0xFF]; break;
        }
        var legacy = Thug2PcSndDecoder.Probe(bytes);
        using var cursor = new MemoryStream(bytes, writable: false);
        using var source = new WavePassThroughTestSource("variant.snd", () => cursor);

        var result = Thug2PcSndDecoder.ProbeSource(source, TestContext.Current.CancellationToken);

        Assert.Equal(legacy, result);
        if (variant == "trailing")
        {
            Assert.NotNull(result);
            Assert.Equal(51 / 22050.0, result.DurationSeconds);
        }
        else
        {
            Assert.Null(result);
        }
        Assert.False(cursor.CanRead);
        Assert.Equal(0, source.Reads);
    }

    /// <summary>Original read failure or cancellation during later windows preserves the prior destination and caller token.</summary>
    /// <param name="cancel">Whether the interruption cancels instead of throwing the exact source error.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InterruptedSourcePreservesOriginalFailureAndPriorOutput(bool cancel)
    {
        using var directory = new AudioConversionTestDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var destination = Path.Combine(directory.Path, "converted.wav");
        var original = "previous complete WAV"u8.ToArray();
        File.WriteAllBytes(destination, original);
        var failure = new IOException("Original SND source read failed.");
        Thug2PcSndTestStream? cursor = null;
        cursor = new Thug2PcSndTestStream(100000, maximumReadBytes: 4096)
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
        using var source = new WavePassThroughTestSource("interrupted.snd", () => cursor);

        var actual = Assert.ThrowsAny<Exception>(() =>
        {
            _ = Thug2PcSndDecoder.ConvertSourceToWav(source, "converted", directory.Path, cancellation.Token);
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
        Assert.False(source.Disposed);
    }

    /// <summary>A failed cursor retirement retains successful output and prevents release of the caller lease until retry.</summary>
    /// <returns>Completion after one failed retry and successful ordered retirement.</returns>
    [Fact]
    public async Task FailedCursorCloseRetainsOutputBeforeCallerLease()
    {
        using var directory = new AudioConversionTestDirectory();
        var failure = new IOException("SND cursor remains held.");
        using var cursor = new Thug2PcSndTestStream(7) { CloseFailure = failure, CloseFailuresRemaining = 2 };
        using var source = new WavePassThroughTestSource("owned.snd", () => cursor);
        var lease = new AssetInputRetirementFixture("lease", []);

        var actual = Assert.Throws<IOException>(() =>
        {
            _ = Thug2PcSndDecoder.ConvertSourceToWav(source, "owned", directory.Path, TestContext.Current.CancellationToken);
        });

        Assert.Same(failure, actual);
        Assert.True(Assert.IsType<AudioConvertResult>(actual.Data["AudioSourceInput.OperationResult"]).Success);
        AssertKnownWav(Path.Combine(directory.Path, "owned.wav"), 7);
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        var owner = new MediaInputOwner(retirement, new ExploreArchiveOwner(lease));
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => owner.DisposeAsync().AsTask()));
        Assert.False(cursor.Closed);
        Assert.Equal(0, lease.Attempts);
        await owner.DisposeAsync();
        Assert.True(cursor.Closed);
        Assert.Equal(1, lease.SuccessfulDisposals);
        Assert.False(source.Disposed);
    }

    /// <summary>Actual operation entry points use the exact supplied source for physical hints and renamed outputs.</summary>
    /// <param name="asynchronous">Whether the asynchronous handler is exercised.</param>
    /// <param name="physical">Whether a missing physical hint must not replace the original cursor.</param>
    /// <param name="stem">The original or renamed output stem.</param>
    /// <returns>Completion after exact output and source-access assertions.</returns>
    [Theory]
    [InlineData(false, false, "renamed")]
    [InlineData(false, true, "original")]
    [InlineData(true, true, "renamed")]
    public async Task SourceOperationPreservesPhysicalHintsAndRenamedOutputs(bool asynchronous, bool physical, string stem)
    {
        using var directory = new AudioConversionTestDirectory();
        using var cursor = new Thug2PcSndTestStream(51);
        using var source = new WavePassThroughTestSource("original.snd", () => cursor,
            physical ? Path.Combine(directory.Path, "absent", "original.snd") : null);
        var request = new AudioConversionRequest(source, source.EntryName, "SND", directory.Path, stem);
        var token = TestContext.Current.CancellationToken;

        var result = asynchronous ? await new AudioConversionOperation().ExecuteAsync(request, token)
            : AudioConversionOperations.Execute(request, token);

        Assert.True(result.Success, result.ErrorMessage);
        AssertKnownWav(Path.Combine(directory.Path, stem + ".wav"), 51);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>Prepared SND bytes retain precedence over unavailable physical paths and forbidden cursor admission.</summary>
    /// <param name="asynchronous">Whether the asynchronous or synchronous operation is exercised.</param>
    /// <returns>Completion after exact samples, unchanged bytes and zero source access.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreparedPayloadCannotOpenOriginalSource(bool asynchronous)
    {
        using var directory = new AudioConversionTestDirectory();
        var payload = SmallBytes(7);
        var original = payload.ToArray();
        using var source = new WavePassThroughTestSource("prepared.snd",
            () => throw new InvalidOperationException("Prepared SND must not open its original source."),
            Path.Combine(directory.Path, "absent", "prepared.snd"));
        var request = new AudioConversionRequest(source, source.EntryName, "SND", directory.Path, "prepared") { Payload = payload };
        var token = TestContext.Current.CancellationToken;

        var result = asynchronous ? await new AudioConversionOperation().ExecuteAsync(request, token)
            : AudioConversionOperations.Execute(request, token);

        Assert.True(result.Success, result.ErrorMessage);
        AssertKnownWav(Path.Combine(directory.Path, "prepared.wav"), 7);
        Assert.Equal(original, payload);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
    }

    /// <summary>Invalid output stems cannot publish or escape the existing destination.</summary>
    /// <param name="stem">The deliberately invalid stem.</param>
    [Theory]
    [InlineData("")]
    [InlineData("../escape")]
    public void InvalidStemCannotPublishOutput(string stem)
    {
        using var directory = new AudioConversionTestDirectory();
        using var cursor = new Thug2PcSndTestStream(7);
        using var source = new WavePassThroughTestSource("stem.snd", () => cursor);

        var result = Thug2PcSndDecoder.ConvertSourceToWav(source, stem, directory.Path,
            TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Contains("non-empty file-name stem without path components", result.ErrorMessage);
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Path));
        Assert.Equal(0, source.Reads);
        Assert.Equal(source.Opens == 1, cursor.Closed);
    }

    /// <summary>The loose-path metadata gate agrees with a retained source and independently authored sample count.</summary>
    /// <returns>Completion after writing the small original fixture and checking both metadata entry points.</returns>
    [Fact]
    public async Task PhysicalPathProbeMatchesOriginalSourceMetadata()
    {
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, "original.snd");
        var bytes = SmallBytes(51);
        await File.WriteAllBytesAsync(path, bytes, TestContext.Current.CancellationToken);
        using var source = new WavePassThroughTestSource("original.snd", () => new MemoryStream(bytes, writable: false), path);

        var physical = Thug2PcSndDecoder.Probe(path);
        var retained = Thug2PcSndDecoder.ProbeSource(source, TestContext.Current.CancellationToken);

        Assert.NotNull(physical);
        Assert.Equal(51 / 22050.0, physical.DurationSeconds);
        Assert.Equal(physical, retained);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
    }

    /// <summary>Actual source conversion matches independently captured executable PCM hashes, including an odd cross-window clip.</summary>
    /// <param name="fileName">The existing corpus fixture.</param>
    /// <param name="sampleRate">The executable-oracle sample rate.</param>
    /// <param name="sampleCount">The executable-oracle mono sample count.</param>
    /// <param name="expectedHash">SHA256 of the independently captured signed little-endian PCM.</param>
    /// <returns>Completion after source conversion and actual published-payload comparison.</returns>
    [CorpusTheory]
    [InlineData("SloppyLanding.snd", 11025, 16185,
        "5d574f299b37a98bc52c776e64b37af76f23920e5a663c3086664283feca53d5")]
    [InlineData("GrindWireSpark.snd", 22050, 46397,
        "60f0342123d3787e6ed58eaff74782a0c467c192f1c1bf2f47e6b9a536c350d6")]
    public async Task ConvertOriginalSourceMatchesExecutableOracle(string fileName, int sampleRate,
        int sampleCount, string expectedHash)
    {
        var path = new TestPaths().FindSampleFile("Tony Hawk's Underground 2 (2004-10-5, PC - Final)", fileName);
        Assert.SkipWhen(path is null, $"{fileName} not present in Sample/Builds");
        using var directory = new AudioConversionTestDirectory();
        using var source = new WavePassThroughTestSource(fileName, () => File.OpenRead(path), path);

        var result = Thug2PcSndDecoder.ConvertSourceToWav(source, "converted", directory.Path,
            TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        var wav = await File.ReadAllBytesAsync(Path.Combine(directory.Path, "converted.wav"),
            TestContext.Current.CancellationToken);
        Assert.Equal(44 + sampleCount * 2, wav.Length);
        Assert.Equal(sampleRate, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24)));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(wav.AsSpan(22)));
        Assert.Equal(expectedHash, Convert.ToHexString(SHA256.HashData(wav.AsSpan(44))).ToLowerInvariant());
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Materializes only a small compatibility fixture for the retained byte API.</summary>
    /// <param name="samples">Independent decoded sample count.</param>
    /// <returns>A complete header and 0x11 body, without using production encoding logic.</returns>
    private static byte[] SmallBytes(int samples)
    {
        using var source = new Thug2PcSndTestStream(samples);
        using var output = new MemoryStream();
        source.CopyTo(output);
        return output.ToArray();
    }

    /// <summary>Checks exact PCM16 geometry and independently known samples across the window boundary and odd tail.</summary>
    /// <param name="path">The published WAV.</param>
    /// <param name="samples">Independent expected sample count.</param>
    private static void AssertKnownWav(string path, int samples)
    {
        using var output = File.OpenRead(path);
        Span<byte> header = stackalloc byte[44];
        output.ReadExactly(header);
        Assert.Equal(44L + samples * 2L, output.Length);
        Assert.True(header[..4].SequenceEqual("RIFF"u8));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(header[20..]));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(header[22..]));
        Assert.Equal(22050, BinaryPrimitives.ReadInt32LittleEndian(header[24..]));
        Assert.Equal(samples * 2U, BinaryPrimitives.ReadUInt32LittleEndian(header[40..]));
        Span<byte> sample = stackalloc byte[2];
        foreach (var index in new[] { 0, samples / 2, samples - 1, Math.Min(samples - 1, 32767), Math.Min(samples - 1, 32768) })
        {
            output.Position = 44L + index * 2L;
            output.ReadExactly(sample);
            Assert.Equal((short)Math.Min(index + 1, short.MaxValue), BinaryPrimitives.ReadInt16LittleEndian(sample));
        }
    }
}
