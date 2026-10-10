using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Exercises archived THAW bank streams and ownership while substituting only the external decoder.</summary>
public sealed class ThawXmaBankSourceTests : IDisposable
{
    private const string OriginalName = "music_xma.wad";
    private const string CompanionName = "music_xma.dat";
    private readonly string _outputRoot;
    private readonly string _outputDirectory;

    /// <summary>Creates a uniquely owned output directory without querying the corpus.</summary>
    /// <param name="paths">The existing checkout fixture providing its TestOutput directory.</param>
    public ThawXmaBankSourceTests(TestPaths paths)
    {
        _outputRoot = paths.TestOutputDir ?? throw new InvalidOperationException("TestOutput root was not found.");
        _outputDirectory = Path.Combine(_outputRoot, "thaw-bank-source-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_outputDirectory);
    }

    /// <summary>Removes only this instance's verified directory after all owned inputs have retired.</summary>
    public void Dispose() => TestDirectoryCleanup.Delete(_outputDirectory, _outputRoot, "thaw-bank-source-");

    /// <summary>Preserves hash order, offset permutation and original DAT naming from positioned or forward cursors.</summary>
    /// <param name="seekable">Whether the bank follows a prefix in a seekable carrier.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProbeUsesRemainingExtentAndOriginalCompanion(bool seekable)
    {
        var pair = ThawXmaBankTests.BuildPair();
        var prefix = seekable ? 19 : 0;
        var carrier = new byte[prefix + pair.Wad.Length];
        carrier.AsSpan(0, prefix).Fill(0xCC);
        pair.Wad.CopyTo(carrier, prefix);
        using var cursor = new BinkProbeTestStream(carrier, carrier.Length, maximumRead: 3, seekable: seekable);
        if (seekable)
        {
            cursor.Position = prefix;
        }
        using var source = Source(cursor, pair.Index);

        var bank = ThawXmaBank.ProbeSource(source, OriginalName, TestContext.Current.CancellationToken);

        Assert.NotNull(bank);
        Assert.Equal(44, bank.IndexSize);
        Assert.Equal(4096, bank.DataSize);
        Assert.Collection(bank.Samples,
            first =>
            {
                Assert.Equal(0, first.Index);
                Assert.Equal(0xB90A3A81u, first.NameHash);
                Assert.Equal("Anl_MBF_PitBull.png", first.Name);
                Assert.Equal(2048, first.DataOffset);
            },
            second =>
            {
                Assert.Equal(1, second.Index);
                Assert.Equal(pair.UnknownHash, second.NameHash);
                Assert.Equal($"0x{pair.UnknownHash:X8}", second.Name);
                Assert.Equal(0, second.DataOffset);
            });
        Assert.All(bank.Samples, sample =>
        {
            Assert.Equal(2048, sample.CompressedSize);
            Assert.Equal(22_050, sample.SampleRate);
            Assert.Equal(1, sample.Channels);
        });
        Assert.Equal(seekable ? 8 : pair.Wad.Length, cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);
        AssertRetired(source, cursor);
        Assert.Equal(pair.Wad, carrier.AsSpan(prefix).ToArray());
        Assert.Empty(Directory.GetFileSystemEntries(_outputDirectory));
    }

    /// <summary>Exports both hash-ordered samples from one forward cursor with exact encoded ranges and a renamed output bank.</summary>
    [Fact]
    public void ArchivedExportPreservesEncodedSamplesAndNames()
    {
        var pair = ThawXmaBankTests.BuildPair();
        using var cursor = new BinkProbeTestStream(pair.Wad, pair.Wad.Length, maximumRead: 3, seekable: false);
        using var source = Source(cursor, pair.Index);
        var encodedPaths = new List<string>();
        var calls = 0;

        var result = ThawXmaBank.ConvertSourceToWav(source, OriginalName, "renamed", _outputDirectory, Decode,
            TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(2, result.SamplesWritten);
        Assert.Equal(2, calls);
        AssertPublished("renamed", pair.UnknownHash, 2);
        Assert.All(encodedPaths, path => Assert.False(File.Exists(path)));
        Assert.Equal(pair.Wad.Length, cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);
        AssertRetired(source, cursor);

        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var sample = calls++;
            AssertPlayable(File.ReadAllBytes(input), sample, pair.Wad);
            encodedPaths.Add(input);
            Assert.False(source.Disposed);
            File.WriteAllBytes(output, Wave(sample));
            error = string.Empty;
            return true;
        }
    }

    /// <summary>Audition preserves the second sample's original ordinal and copies only its authored range after validation.</summary>
    [Fact]
    public void SelectedChildUsesOriginalOrdinalAndSampleBytes()
    {
        var pair = ThawXmaBankTests.BuildPair();
        using var cursor = new BinkProbeTestStream(pair.Wad, pair.Wad.Length, maximumRead: 3);
        using var source = Source(cursor, pair.Index);
        var calls = 0;

        var output = ThawXmaBank.ConvertSingleSourceToWav(source, OriginalName, "preview", 1, _outputDirectory,
            Decode, TestContext.Current.CancellationToken);

        var expected = SamplePath("preview", 1, pair.UnknownHash);
        Assert.Equal(expected, output);
        Assert.Equal(expected, Assert.Single(Directory.GetFiles(Path.GetDirectoryName(expected)!)));
        Assert.Equal(Wave(1), File.ReadAllBytes(expected));
        Assert.Equal(1, calls);
        Assert.Equal(8 + 2048, cursor.BytesRead);
        AssertRetired(source, cursor);

        bool Decode(string input, string destination, out string error, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            calls++;
            AssertPlayable(File.ReadAllBytes(input), 1, pair.Wad);
            File.WriteAllBytes(destination, Wave(1));
            error = string.Empty;
            return true;
        }
    }

    /// <summary>A later decoder failure preserves completed output, the failed target and the partial-success count.</summary>
    /// <param name="invalidSuccess">Whether the decoder returns success with an invalid staged WAV.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LaterDecoderFailurePreservesEarlierOutput(bool invalidSuccess)
    {
        var pair = ThawXmaBankTests.BuildPair();
        using var cursor = new BinkProbeTestStream(pair.Wad, pair.Wad.Length);
        using var source = Source(cursor, pair.Index);
        var previous = "previous second sample"u8.ToArray();
        var second = SamplePath("partial", 1, pair.UnknownHash);
        Directory.CreateDirectory(Path.GetDirectoryName(second)!);
        File.WriteAllBytes(second, previous);
        var calls = 0;

        var result = ThawXmaBank.ConvertSourceToWav(source, OriginalName, "partial", _outputDirectory, Decode,
            TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.False(result.Skipped);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Equal(invalidSuccess ? "Decoder produced no playable WAV for XMA sample 1" : "Controlled decoder failure.",
            result.ErrorMessage);
        Assert.Equal(2, calls);
        Assert.Equal(Wave(0), File.ReadAllBytes(SamplePath("partial", 0, pair.UnknownHash)));
        Assert.Equal(previous, File.ReadAllBytes(second));
        Assert.Equal(2, Directory.GetFiles(Path.GetDirectoryName(second)!).Length);
        AssertRetired(source, cursor);

        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            AssertPlayable(File.ReadAllBytes(input), calls, pair.Wad);
            if (calls++ == 0)
            {
                File.WriteAllBytes(output, Wave(0));
                error = string.Empty;
                return true;
            }
            File.WriteAllBytes(output, "RIFF"u8.ToArray());
            error = "Controlled decoder failure.";
            return invalidSuccess;
        }
    }

    /// <summary>Pre-cancellation prevents both primary opening and companion lookup in every source entry point.</summary>
    /// <param name="route">Zero probes, one exports the bank and two auditions one sample.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void PrecancelledRequestDoesNotOpenOrResolveCompanion(int route)
    {
        using var source = new ThawXmaBankTestSource(() => throw new IOException("Unexpected open."),
            _ => throw new IOException("Unexpected companion lookup."));
        var token = new CancellationToken(true);

        var actual = Assert.Throws<OperationCanceledException>(() => InvokeRoute(source, route, token));

        Assert.Equal(token, actual.CancellationToken);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.Empty(source.CompanionReads);
        Assert.False(source.Disposed);
    }

    /// <summary>Cancellation while staging a forward bank stops bounded consumption before DAT resolution.</summary>
    [Fact]
    public void ForwardPreparationCancellationRetiresCursorBeforeCompanionLookup()
    {
        var pair = ThawXmaBankTests.BuildPair();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var cursor = new BinkProbeTestStream(pair.Wad, pair.Wad.Length, maximumRead: 3, seekable: false)
        {
            AfterRead = _ => cancellation.Cancel()
        };
        using var source = Source(cursor, pair.Index);

        var actual = Assert.Throws<OperationCanceledException>(() =>
            ThawXmaBank.ProbeSource(source, OriginalName, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Equal(3, cursor.BytesRead);
        Assert.Empty(source.CompanionReads);
        AssertRetired(source, cursor, companionRead: false);
        Assert.Empty(Directory.GetFileSystemEntries(_outputDirectory));
    }

    /// <summary>Decoder cancellation keeps the first committed sample and the prior second target while cleaning private stages.</summary>
    [Fact]
    public void CancellationAfterFirstSampleRetainsPublishedAndPriorOutputs()
    {
        var pair = ThawXmaBankTests.BuildPair();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var expected = new OperationCanceledException("Original THAW decoder cancellation.", cancellation.Token);
        using var cursor = new BinkProbeTestStream(pair.Wad, pair.Wad.Length);
        using var source = Source(cursor, pair.Index);
        var previous = "previous second sample"u8.ToArray();
        var second = SamplePath("cancel", 1, pair.UnknownHash);
        Directory.CreateDirectory(Path.GetDirectoryName(second)!);
        File.WriteAllBytes(second, previous);
        var calls = 0;

        var actual = Assert.Throws<OperationCanceledException>(() =>
            ThawXmaBank.ConvertSourceToWav(source, OriginalName, "cancel", _outputDirectory, Decode, cancellation.Token));

        Assert.Same(expected, actual);
        Assert.Equal(2, calls);
        Assert.Equal(Wave(0), File.ReadAllBytes(SamplePath("cancel", 0, pair.UnknownHash)));
        Assert.Equal(previous, File.ReadAllBytes(second));
        Assert.Equal(2, Directory.GetFiles(Path.GetDirectoryName(second)!).Length);
        AssertRetired(source, cursor);

        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            AssertPlayable(File.ReadAllBytes(input), calls, pair.Wad);
            if (calls++ == 0)
            {
                File.WriteAllBytes(output, Wave(0));
                error = string.Empty;
                return true;
            }
            File.WriteAllBytes(output, "partial"u8.ToArray());
            cancellation.Cancel();
            throw expected;
        }
    }

    /// <summary>An observed primary-open failure precedes even a missing DAT and retains original exception identity.</summary>
    [Fact]
    public void SourceOpenFailurePrecedesMissingCompanion()
    {
        var expected = new IOException("Original THAW source open failure.");
        using var source = new ThawXmaBankTestSource(() => throw expected, _ => null);

        var actual = Assert.Throws<IOException>(() =>
            ThawXmaBank.ConvertSourceToWav(source, OriginalName, "open", _outputDirectory, UnexpectedDecoder,
                TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.Empty(source.CompanionReads);
        Assert.False(source.Disposed);
        Assert.Empty(Directory.GetFileSystemEntries(_outputDirectory));
    }

    /// <summary>An observed WAD read fault escapes result/null normalization and retains an independent retirement diagnostic.</summary>
    /// <param name="route">Zero probes, one exports the bank and two auditions one sample.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void OriginalReadFailureRetainsCleanupDiagnostic(int route)
    {
        var pair = ThawXmaBankTests.BuildPair();
        var expected = new IOException("Original THAW WAD read failure.");
        var cleanup = new IOException("Independent THAW cursor retirement failure.");
        using var cursor = new BinkProbeTestStream(pair.Wad, pair.Wad.Length)
        {
            ReadFailure = expected,
            FailAfterBytes = 0,
            CloseFailure = cleanup
        };
        using var source = Source(cursor, pair.Index);

        var actual = Assert.Throws<IOException>(() => InvokeRoute(source, route, TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.Same(cleanup, actual.Data["AudioSourceInput.InputCleanupFailure"]);
        Assert.True(cursor.ReadFailureRaised);
        AssertRetired(source, cursor);
        Assert.Empty(Directory.GetFileSystemEntries(_outputDirectory));
    }

    /// <summary>A final cursor-close error retains committed files and the completed conversion result diagnostic.</summary>
    [Fact]
    public void CompletedExportRetainsResultWhenCursorCloseFails()
    {
        var pair = ThawXmaBankTests.BuildPair();
        var expected = new IOException("Original THAW cursor close failure.");
        using var cursor = new BinkProbeTestStream(pair.Wad, pair.Wad.Length) { CloseFailure = expected };
        using var source = Source(cursor, pair.Index);
        var calls = 0;

        var actual = Assert.Throws<IOException>(() =>
            ThawXmaBank.ConvertSourceToWav(source, OriginalName, "completed", _outputDirectory, Decode,
                TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        var completed = Assert.IsType<AudioConvertResult>(actual.Data["AudioSourceInput.OperationResult"]);
        Assert.True(completed.Success);
        Assert.Equal(2, completed.SamplesWritten);
        Assert.Equal(2, calls);
        AssertPublished("completed", pair.UnknownHash, 2);
        AssertRetired(source, cursor);

        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            AssertPlayable(File.ReadAllBytes(input), calls, pair.Wad);
            File.WriteAllBytes(output, Wave(calls++));
            error = string.Empty;
            return true;
        }
    }

    /// <summary>Missing DAT retains the existing null/skip boundary after primary source preparation.</summary>
    /// <param name="route">Zero probes, one exports the bank and two auditions one sample.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void MissingCompanionRetainsExistingResult(int route)
    {
        var pair = ThawXmaBankTests.BuildPair();
        using var cursor = new BinkProbeTestStream(pair.Wad, pair.Wad.Length, seekable: false);
        using var source = new ThawXmaBankTestSource(() => cursor, name =>
        {
            Assert.Equal(CompanionName, name);
            Assert.Equal(pair.Wad.Length, cursor.BytesRead);
            return null;
        });

        var result = InvokeRoute(source, route, TestContext.Current.CancellationToken);

        if (route == 1)
        {
            var skipped = Assert.IsType<AudioConvertResult>(result);
            Assert.True(skipped.Skipped);
            Assert.Equal("Matching XMA .dat index not found", skipped.ErrorMessage);
        }
        else
        {
            Assert.Null(result);
        }
        Assert.Equal(pair.Wad.Length, cursor.BytesRead);
        AssertRetired(source, cursor);
        Assert.Empty(Directory.GetFileSystemEntries(_outputDirectory));
    }

    /// <summary>Companion resolver exceptions remain outside conversion-result and audition-null normalization.</summary>
    /// <param name="route">One exports the bank and two auditions one sample.</param>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void CompanionFailureRemainsOriginal(int route)
    {
        var pair = ThawXmaBankTests.BuildPair();
        var expected = new IOException("Original THAW DAT failure.");
        using var cursor = new BinkProbeTestStream(pair.Wad, pair.Wad.Length);
        using var source = new ThawXmaBankTestSource(() => cursor, _ => throw expected);

        var actual = Assert.Throws<IOException>(() => InvokeRoute(source, route, TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        AssertRetired(source, cursor);
        Assert.Empty(Directory.GetFileSystemEntries(_outputDirectory));
    }

    /// <summary>The sync archived route streams invalid indexed input; async prepared payloads retain precedence over a physical source.</summary>
    /// <param name="prepared">Whether the request supplies malformed prepared WAD bytes and uses the async facade.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OperationPreservesArchivedAdmissionAndPreparedPrecedence(bool prepared)
    {
        var pair = ThawXmaBankTests.BuildPair();
        using var cursor = new BinkProbeTestStream(pair.Wad, pair.Wad.Length, seekable: false);
        using var source = new ThawXmaBankTestSource(
            () => prepared ? throw new IOException("Unexpected prepared source open.") : cursor,
            name =>
            {
                Assert.Equal(CompanionName, name);
                return prepared ? pair.Index : [.. pair.Index, 0];
            }, prepared ? Path.Combine(_outputDirectory, "absent.wad") : null);
        var request = new AudioConversionRequest(source, OriginalName, "THAW XMA", _outputDirectory, "operation")
        {
            Payload = prepared ? [1, 2, 3] : null
        };

        var result = prepared
            ? await new AudioConversionOperation().ExecuteAsync(request, TestContext.Current.CancellationToken)
            : AudioConversionOperation.Execute(request, TestContext.Current.CancellationToken);

        Assert.True(result.Skipped);
        Assert.Equal("Not an exact THAW Xbox 360 XMA DAT/WAD pair", result.ErrorMessage);
        Assert.Equal(prepared ? 0 : 1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.Equal(CompanionName, Assert.Single(source.CompanionReads));
        Assert.False(source.Disposed);
        Assert.Equal(!prepared, cursor.Closed);
        Assert.Equal(prepared ? 0 : 1, cursor.DisposeCount);
        Assert.Empty(Directory.GetFileSystemEntries(_outputDirectory));
    }

    /// <summary>Runs one existing source entry point with a decoder that must remain unreachable.</summary>
    /// <param name="source">The caller-owned source.</param>
    /// <param name="route">Zero probes, one exports the bank and two auditions one sample.</param>
    /// <param name="token">The caller's operation token.</param>
    /// <returns>The original metadata, result or selected path without interpreting its failure contract.</returns>
    private object? InvokeRoute(ThawXmaBankTestSource source, int route, CancellationToken token) => route switch
    {
        0 => ThawXmaBank.ProbeSource(source, OriginalName, token),
        1 => ThawXmaBank.ConvertSourceToWav(source, OriginalName, "route", _outputDirectory, UnexpectedDecoder, token),
        2 => ThawXmaBank.ConvertSingleSourceToWav(source, OriginalName, "route", 0, _outputDirectory, UnexpectedDecoder, token),
        _ => throw new ArgumentOutOfRangeException(nameof(route))
    };

    /// <summary>Creates a source that resolves exactly the original filename's companion.</summary>
    /// <param name="cursor">The independently owned WAD cursor.</param>
    /// <param name="index">The DAT payload, or null for a missing companion.</param>
    /// <returns>A retained asset whose displayed entry name deliberately differs from the original filename.</returns>
    private static ThawXmaBankTestSource Source(Stream cursor, byte[]? index) => new(() => cursor, name =>
    {
        Assert.Equal(CompanionName, name);
        return index;
    });

    /// <summary>Checks cursor retirement without transferring the source owner's lifetime.</summary>
    /// <param name="source">The borrowed asset.</param>
    /// <param name="cursor">The one opened cursor.</param>
    /// <param name="companionRead">Whether source preparation reached DAT resolution.</param>
    private static void AssertRetired(ThawXmaBankTestSource source, BinkProbeTestStream cursor, bool companionRead = true)
    {
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        if (companionRead)
        {
            Assert.Equal(CompanionName, Assert.Single(source.CompanionReads));
        }
        else
        {
            Assert.Empty(source.CompanionReads);
        }
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCount);
    }

    /// <summary>Rejects decoder entry when source validation or cancellation should prevent admission.</summary>
    /// <param name="input">The unexpected encoded input.</param>
    /// <param name="output">The unexpected staged output.</param>
    /// <param name="error">No ordinary decoder result is returned.</param>
    /// <param name="token">The unchanged operation token.</param>
    /// <returns>Never returns because decoder entry is a test failure.</returns>
    private static bool UnexpectedDecoder(string input, string output, out string error, CancellationToken token) =>
        throw new InvalidOperationException($"Unexpected decoder: {input} -> {output}, canceled={token.IsCancellationRequested}.");

    /// <summary>Checks independent canonical XMA fields and exact authored packet bytes.</summary>
    /// <param name="encoded">The real encoded file presented to the injected decoder.</param>
    /// <param name="sample">The original hash-ordered sample ordinal.</param>
    /// <param name="wad">The independently authored WAD fixture.</param>
    private static void AssertPlayable(byte[] encoded, int sample, byte[] wad)
    {
        Assert.InRange(sample, 0, 1);
        Assert.Equal(2128, encoded.Length);
        Assert.True(encoded.AsSpan(0, 4).SequenceEqual("RIFF"u8));
        Assert.Equal(2120u, BinaryPrimitives.ReadUInt32LittleEndian(encoded.AsSpan(4)));
        Assert.True(encoded.AsSpan(8, 8).SequenceEqual("WAVEfmt "u8));
        Assert.Equal(52u, BinaryPrimitives.ReadUInt32LittleEndian(encoded.AsSpan(16)));
        Assert.Equal(0x166, BinaryPrimitives.ReadUInt16LittleEndian(encoded.AsSpan(20)));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(encoded.AsSpan(22)));
        Assert.Equal(22_050u, BinaryPrimitives.ReadUInt32LittleEndian(encoded.AsSpan(24)));
        Assert.Equal(4096u, BinaryPrimitives.ReadUInt32LittleEndian(encoded.AsSpan(44)));
        Assert.Equal(0x8000u, BinaryPrimitives.ReadUInt32LittleEndian(encoded.AsSpan(48)));
        Assert.Equal(4096u, BinaryPrimitives.ReadUInt32LittleEndian(encoded.AsSpan(56)));
        Assert.Equal(4, encoded[69]);
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(encoded.AsSpan(70)));
        Assert.True(encoded.AsSpan(72, 4).SequenceEqual("data"u8));
        Assert.Equal(2048u, BinaryPrimitives.ReadUInt32LittleEndian(encoded.AsSpan(76)));
        Assert.Equal(wad.AsSpan(sample == 0 ? 2048 : 0, 2048).ToArray(), encoded.AsSpan(80).ToArray());
    }

    /// <summary>Authors a small valid PCM WAV independently of production decoding and validation.</summary>
    /// <param name="sample">The original sample ordinal, reflected in the PCM bytes.</param>
    /// <returns>A complete mono 22050 Hz PCM16 WAV.</returns>
    private static byte[] Wave(int sample)
    {
        var bytes = new byte[52];
        "RIFF"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 44);
        "WAVEfmt "u8.CopyTo(bytes.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(22), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(24), 22_050);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(28), 44_100);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(32), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(34), 16);
        "data"u8.CopyTo(bytes.AsSpan(36));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(40), 8);
        bytes.AsSpan(44).Fill((byte)(sample + 1));
        return bytes;
    }

    /// <summary>Gets the unchanged format-specific final path within this test's private output tree.</summary>
    /// <param name="stem">The explicit requested output-bank stem.</param>
    /// <param name="sample">The original hash-ordered sample ordinal.</param>
    /// <param name="unknownHash">The independent fixture's unresolved second hash.</param>
    /// <returns>The expected published WAV path.</returns>
    private string SamplePath(string stem, int sample, uint unknownHash) => Path.Combine(_outputDirectory, stem,
        sample == 0 ? "0000_Anl_MBF_PitBull.wav" : $"0001_0x{unknownHash:X8}.wav");

    /// <summary>Checks exact published samples and the absence of leftover private stages.</summary>
    /// <param name="stem">The requested output bank.</param>
    /// <param name="unknownHash">The independent fixture's unresolved second hash.</param>
    /// <param name="count">The expected number of published samples.</param>
    private void AssertPublished(string stem, uint unknownHash, int count)
    {
        Assert.Equal(count, Directory.GetFiles(Path.Combine(_outputDirectory, stem)).Length);
        for (var sample = 0; sample < count; sample++)
        {
            Assert.Equal(Wave(sample), File.ReadAllBytes(SamplePath(stem, sample, unknownHash)));
        }
    }
}
