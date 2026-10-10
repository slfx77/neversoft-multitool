using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Exercises FSB source ownership and actual sample preparation while substituting only the external decoder.</summary>
public sealed class Fsb3SourceConversionTests : IDisposable
{
    private readonly string _outputRoot;
    private readonly string _outputDirectory;

    /// <summary>Creates a bounded, uniquely owned output directory within the checkout's TestOutput root.</summary>
    /// <param name="paths">The existing repository fixture; no corpus search is performed.</param>
    public Fsb3SourceConversionTests(TestPaths paths)
    {
        _outputRoot = paths.TestOutputDir ?? throw new InvalidOperationException("TestOutput root was not found.");
        _outputDirectory = Path.Combine(_outputRoot, "fsb-source-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_outputDirectory);
    }

    /// <summary>Removes only the bounded test directory after all conversion work has completed.</summary>
    public void Dispose() => TestDirectoryCleanup.Delete(_outputDirectory, _outputRoot, "fsb-source-");

    /// <summary>Lists an archived bank from one fragmented cursor, preserving positioned seekable or forward-only input semantics.</summary>
    /// <param name="seekable">Whether a prefixed carrier can expose its remaining bank directly.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProbeRetainsMetadataAndOriginalSource(bool seekable)
    {
        var bankBytes = Fsb3AudioBankTests.BuildMixedBank();
        var prefix = seekable ? 19 : 0;
        var carrier = new byte[prefix + bankBytes.Length];
        carrier.AsSpan(0, prefix).Fill(0xCC);
        bankBytes.CopyTo(carrier, prefix);
        using var cursor = new ObservedInput(carrier, seekable);
        if (seekable)
        {
            cursor.Position = prefix;
        }
        using var source = new WavePassThroughTestSource("original.fsb.xen", () => cursor);

        var bank = Fsb3AudioBank.Probe(source, TestContext.Current.CancellationToken);

        Assert.NotNull(bank);
        Assert.Equal(2, bank.Samples.Count);
        Assert.Equal("theme.mp3", bank.Samples[0].Name);
        Assert.Equal(Fsb3AudioCodec.MpegLayer3, bank.Samples[0].Codec);
        Assert.Equal(44_100, bank.Samples[0].SampleRate);
        Assert.Equal(2, bank.Samples[0].Channels);
        Assert.Equal("voice.xma", bank.Samples[1].Name);
        Assert.Equal(Fsb3AudioCodec.Xma1, bank.Samples[1].Codec);
        Assert.Equal(48_000, bank.Samples[1].SampleRate);
        Assert.Equal(1, bank.Samples[1].Channels);
        Assert.All(bank.Samples, sample => Assert.Equal(1d, sample.DurationSeconds));
        AssertRetired(source, cursor);
        if (!seekable)
        {
            Assert.Equal(bankBytes.Length, cursor.BytesRead);
            Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);
        }
        Assert.Equal(Fsb3AudioBankTests.BuildMixedBank(), carrier.AsSpan(prefix).ToArray());
        Assert.Empty(Directory.GetFileSystemEntries(_outputDirectory));
    }

    /// <summary>Exports each original sample in order from a forward-only archive cursor with exact encoded payloads and a renamed bank.</summary>
    [Fact]
    public void ArchivedExportPreservesContainersNamesAndOrder()
    {
        var bankBytes = Fsb3AudioBankTests.BuildMixedBank();
        using var cursor = new ObservedInput(bankBytes, seekable: false);
        using var source = new WavePassThroughTestSource("original.fsb.ps3", () => cursor);
        var calls = 0;
        var encodedPaths = new List<string>();
        var bankDirectory = Path.Combine(_outputDirectory, "renamed");

        var result = Fsb3AudioBank.ConvertToWav(source, "renamed", _outputDirectory, Decode,
            TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(2, result.SamplesWritten);
        Assert.Equal(2, calls);
        Assert.Equal(Wave(0), File.ReadAllBytes(Path.Combine(bankDirectory, "00000_theme.wav")));
        Assert.Equal(Wave(1), File.ReadAllBytes(Path.Combine(bankDirectory, "00001_voice.wav")));
        Assert.Equal(2, Directory.GetFiles(bankDirectory).Length);
        Assert.All(encodedPaths, path => Assert.False(File.Exists(path)));
        AssertRetired(source, cursor);
        Assert.Equal(bankBytes.Length, cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);

        // Observe the real prepared sample before writing independent valid PCM output.
        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var sample = calls++;
            encodedPaths.Add(input);
            AssertPlayable(File.ReadAllBytes(input), sample, bankBytes);
            Assert.Equal(bankDirectory, Path.GetDirectoryName(output));
            Assert.False(source.Disposed);
            File.WriteAllBytes(output, Wave(sample));
            error = string.Empty;
            return true;
        }
    }

    /// <summary>Audition of the second sample preserves its original ordinal and only publishes that sample.</summary>
    [Fact]
    public void SelectedChildUsesOriginalOrdinalAndStem()
    {
        var bankBytes = Fsb3AudioBankTests.BuildMixedBank();
        using var cursor = new ObservedInput(bankBytes, seekable: true);
        using var source = new WavePassThroughTestSource("original.fsb.xen", () => cursor);
        var calls = 0;
        string? encodedPath = null;

        var output = Fsb3AudioBank.ConvertSingleToWav(source, "preview", 1, _outputDirectory, Decode,
            TestContext.Current.CancellationToken);

        var expected = Path.Combine(_outputDirectory, "preview", "00001_voice.wav");
        Assert.Equal(expected, output);
        Assert.Equal(1, calls);
        Assert.Equal(expected, Assert.Single(Directory.GetFiles(Path.GetDirectoryName(expected)!)));
        Assert.Equal(Wave(1), File.ReadAllBytes(expected));
        Assert.NotNull(encodedPath);
        Assert.False(File.Exists(encodedPath));
        AssertRetired(source, cursor);

        // Check that selected-child preparation supplied the authored XMA packet bytes.
        bool Decode(string input, string destination, out string error, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            calls++;
            encodedPath = input;
            AssertPlayable(File.ReadAllBytes(input), 1, bankBytes);
            File.WriteAllBytes(destination, Wave(1));
            error = string.Empty;
            return true;
        }
    }

    /// <summary>A later decoder rejection preserves its prior destination, the completed first sample and the partial count.</summary>
    /// <param name="invalidSuccess">Whether the decoder reports success despite emitting an invalid WAV.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LaterFailurePreservesDestinationAndCompletedCount(bool invalidSuccess)
    {
        using var cursor = new ObservedInput(Fsb3AudioBankTests.BuildMixedBank(), seekable: false);
        using var source = new WavePassThroughTestSource("partial.fsb", () => cursor);
        var bankDirectory = Path.Combine(_outputDirectory, "partial");
        Directory.CreateDirectory(bankDirectory);
        var previous = "previous sample"u8.ToArray();
        var second = Path.Combine(bankDirectory, "00001_voice.wav");
        File.WriteAllBytes(second, previous);
        var calls = 0;

        var result = Fsb3AudioBank.ConvertToWav(source, "partial", _outputDirectory, Decode,
            TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.False(result.Skipped);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Equal(invalidSuccess ? "Decoder produced no playable WAV for FSB sample 1" : "Controlled decoder failure.",
            result.ErrorMessage);
        Assert.Equal(2, calls);
        Assert.Equal(previous, File.ReadAllBytes(second));
        Assert.Equal(Wave(0), File.ReadAllBytes(Path.Combine(bankDirectory, "00000_theme.wav")));
        Assert.Equal(2, Directory.GetFiles(bankDirectory).Length);
        AssertRetired(source, cursor);

        // Complete the first sample and deliberately produce a rejected second staged output.
        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Assert.True(File.Exists(input));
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

    /// <summary>Conversion cancellation throws the caller's original exception and preserves already published samples and prior targets.</summary>
    [Fact]
    public void CancellationAfterFirstSampleThrowsAndRetainsOutputs()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var expected = new OperationCanceledException("Original FSB conversion cancellation.", cancellation.Token);
        using var cursor = new ObservedInput(Fsb3AudioBankTests.BuildMixedBank(), seekable: true);
        using var source = new WavePassThroughTestSource("cancel.fsb", () => cursor);
        var bankDirectory = Path.Combine(_outputDirectory, "cancel");
        Directory.CreateDirectory(bankDirectory);
        var second = Path.Combine(bankDirectory, "00001_voice.wav");
        var previous = "previous second sample"u8.ToArray();
        File.WriteAllBytes(second, previous);
        var calls = 0;

        var actual = Assert.Throws<OperationCanceledException>(() =>
            Fsb3AudioBank.ConvertToWav(source, "cancel", _outputDirectory, Decode, cancellation.Token));

        Assert.Same(expected, actual);
        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Equal(2, calls);
        Assert.Equal(previous, File.ReadAllBytes(second));
        Assert.Equal(Wave(0), File.ReadAllBytes(Path.Combine(bankDirectory, "00000_theme.wav")));
        Assert.Equal(2, Directory.GetFiles(bankDirectory).Length);
        AssertRetired(source, cursor);

        // Throw the captured caller cancellation after creating only a partial second staged file.
        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Assert.True(File.Exists(input));
            error = string.Empty;
            if (calls++ == 0)
            {
                File.WriteAllBytes(output, Wave(0));
                return true;
            }
            File.WriteAllBytes(output, "partial"u8.ToArray());
            cancellation.Cancel();
            throw expected;
        }
    }

    /// <summary>Original read failures survive staging, parser result normalization and independent position-restoration failure.</summary>
    /// <param name="route">Zero uses forward staging, one a selected-child parser failure, and two adds failed seekable restoration.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void SourceReadFailureRemainsPrimary(int route)
    {
        var expected = new IOException("Original FSB source read failure.");
        var followup = new IOException("Independent FSB position restoration failure.");
        using var cursor = new ObservedInput(Fsb3AudioBankTests.BuildMixedBank(), seekable: route != 0)
        {
            ReadFailure = expected,
            RestoreFailure = route == 2 ? followup : null
        };
        using var source = new WavePassThroughTestSource("fault.fsb", () => cursor);

        var actual = Assert.Throws<IOException>(() =>
        {
            if (route == 1)
            {
                Fsb3AudioBank.ConvertSingleToWav(source, "fault", 0, _outputDirectory,
                    UnexpectedDecoder, TestContext.Current.CancellationToken);
            }
            else
            {
                Fsb3AudioBank.ConvertToWav(source, "fault", _outputDirectory,
                    UnexpectedDecoder, TestContext.Current.CancellationToken);
            }
        });

        Assert.Same(expected, actual);
        if (route == 2)
        {
            Assert.Same(followup, actual.Data["AudioSourceReadStream.FollowupFailure"]);
        }
        AssertRetired(source, cursor);
        Assert.Empty(Directory.GetFileSystemEntries(_outputDirectory));
    }

    /// <summary>Opening a source fails before any sample or output processing and retains the original exception object.</summary>
    [Fact]
    public void SourceOpenFailureRemainsOriginal()
    {
        var expected = new IOException("Original FSB open failure.");
        using var source = new WavePassThroughTestSource("absent.fsb", () => throw expected);

        var actual = Assert.Throws<IOException>(() => Fsb3AudioBank.Probe(source, TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Empty(Directory.GetFileSystemEntries(_outputDirectory));
    }

    /// <summary>A cursor-close fault never replaces an original staging failure or same-stack caller cancellation.</summary>
    /// <param name="cancel">Whether the primary read failure is caller cancellation rather than an I/O error.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SourceFailureRetainsSeparateCleanupDiagnostic(bool cancel)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Exception expected = cancel
            ? new OperationCanceledException("Original FSB staging cancellation.", cancellation.Token)
            : new IOException("Original FSB staging failure.");
        var closeFailure = new IOException("Independent FSB cursor close failure.");
        using var cursor = new ObservedInput(Fsb3AudioBankTests.BuildMixedBank(), seekable: false)
        {
            ReadFailure = expected,
            CloseFailure = closeFailure,
            BeforeRead = () =>
            {
                if (cancel)
                {
                    cancellation.Cancel();
                }
            }
        };
        using var source = new WavePassThroughTestSource("double-fault.fsb", () => cursor);

        var actual = Record.Exception(() => Fsb3AudioBank.Probe(source, cancellation.Token));

        Assert.Same(expected, actual);
        Assert.NotNull(actual);
        Assert.Same(closeFailure, actual.Data["AudioSourceInput.InputCleanupFailure"]);
        if (cancel)
        {
            Assert.Equal(cancellation.Token, Assert.IsType<OperationCanceledException>(actual).CancellationToken);
        }
        Assert.Equal(1, cursor.DisposeCalls);
        Assert.False(source.Disposed);
        Assert.Equal(0, source.Reads);
    }

    /// <summary>A close failure preserves completed files and exposes their successful result without replacing the original exception.</summary>
    [Fact]
    public void CompletedExportRetainsResultWhenCursorCloseFails()
    {
        var expected = new IOException("Original FSB close failure.");
        var bankBytes = Fsb3AudioBankTests.BuildMixedBank();
        using var cursor = new ObservedInput(bankBytes, seekable: true) { CloseFailure = expected };
        using var source = new WavePassThroughTestSource("close.fsb", () => cursor);
        var calls = 0;

        var actual = Assert.Throws<IOException>(() => Fsb3AudioBank.ConvertToWav(source, "completed", _outputDirectory,
            Decode, TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        var completed = Assert.IsType<AudioConvertResult>(actual.Data["AudioSourceInput.OperationResult"]);
        Assert.True(completed.Success);
        Assert.Equal(2, completed.SamplesWritten);
        Assert.Equal(2, calls);
        var bankDirectory = Path.Combine(_outputDirectory, "completed");
        Assert.Equal(Wave(0), File.ReadAllBytes(Path.Combine(bankDirectory, "00000_theme.wav")));
        Assert.Equal(Wave(1), File.ReadAllBytes(Path.Combine(bankDirectory, "00001_voice.wav")));
        Assert.Equal(2, Directory.GetFiles(bankDirectory).Length);
        Assert.Equal(1, cursor.DisposeCalls);
        Assert.False(source.Disposed);
        Assert.Equal(0, source.Reads);

        // Publish both samples normally before the original cursor's independent retirement fails.
        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var sample = calls++;
            AssertPlayable(File.ReadAllBytes(input), sample, bankBytes);
            File.WriteAllBytes(output, Wave(sample));
            error = string.Empty;
            return true;
        }
    }

    /// <summary>A canceled source request cannot open or materialize the archived bank.</summary>
    [Fact]
    public void PrecancelledSourceDoesNotOpen()
    {
        using var source = new WavePassThroughTestSource("cancel.fsb", () => throw new IOException("Unexpected open."));
        var token = new CancellationToken(true);

        var actual = Assert.Throws<OperationCanceledException>(() => Fsb3AudioBank.Probe(source, token));

        Assert.Equal(token, actual.CancellationToken);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Prepared bytes retain precedence over an absent physical source through both operation entry points.</summary>
    /// <param name="asynchronous">Whether the asynchronous operation facade is selected.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreparedPayloadRetainsPrecedence(bool asynchronous)
    {
        using var source = new WavePassThroughTestSource("absent.fsb", () => throw new IOException("Unexpected open."),
            Path.Combine(_outputDirectory, "absent.fsb"));
        var request = new AudioConversionRequest(source, source.EntryName, "FSB3", _outputDirectory, "prepared")
        {
            Payload = [1, 2, 3]
        };

        var result = asynchronous
            ? await new AudioConversionOperation().ExecuteAsync(request, TestContext.Current.CancellationToken)
            : AudioConversionOperation.Execute(request, TestContext.Current.CancellationToken);

        Assert.True(result.Skipped);
        Assert.Equal("Not an exact, supported FSB3.1 MP3/XMA bank", result.ErrorMessage);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Empty(Directory.GetFileSystemEntries(_outputDirectory));
    }

    /// <summary>An unprepared archived bank reaches source admission without materialization or a real decoder process.</summary>
    /// <param name="asynchronous">Whether the asynchronous operation facade is selected.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ArchivedOperationUsesOriginalCursor(bool asynchronous)
    {
        using var cursor = new ObservedInput([1, 2, 3], seekable: false);
        using var source = new WavePassThroughTestSource("malformed.fsb", () => cursor);
        var request = new AudioConversionRequest(source, source.EntryName, "FSB3", _outputDirectory, "archived");

        var result = asynchronous
            ? await new AudioConversionOperation().ExecuteAsync(request, TestContext.Current.CancellationToken)
            : AudioConversionOperation.Execute(request, TestContext.Current.CancellationToken);

        Assert.True(result.Skipped);
        Assert.Equal("Not an exact, supported FSB3.1 MP3/XMA bank", result.ErrorMessage);
        AssertRetired(source, cursor);
        Assert.Empty(Directory.GetFileSystemEntries(_outputDirectory));
    }

    /// <summary>Checks original cursor retirement without claiming ownership of its AssetSource.</summary>
    /// <param name="source">The caller-owned archived source.</param>
    /// <param name="cursor">The sole cursor admitted for the request.</param>
    private static void AssertRetired(WavePassThroughTestSource source, ObservedInput cursor)
    {
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCalls);
    }

    /// <summary>Rejects decoder entry when malformed metadata or original input failure must prevent admission.</summary>
    /// <param name="input">The unexpected prepared sample path.</param>
    /// <param name="output">The unexpected staged output path.</param>
    /// <param name="error">No error result is returned because admission is a test failure.</param>
    /// <param name="token">The existing operation token.</param>
    /// <returns>Never returns; invocation means parsing admitted an invalid source.</returns>
    private static bool UnexpectedDecoder(string input, string output, out string error, CancellationToken token)
    {
        throw new InvalidOperationException($"Unexpected decoder: {input} -> {output}, canceled={token.IsCancellationRequested}.");
    }

    /// <summary>Checks copied MP3 payloads and the XMA container's independent format fields and exact packet bytes.</summary>
    /// <param name="encoded">The actual private sample supplied to the decoder.</param>
    /// <param name="sample">The original sample ordinal, zero for MP3 and one for XMA.</param>
    /// <param name="bank">The independent mixed-bank fixture.</param>
    private static void AssertPlayable(byte[] encoded, int sample, byte[] bank)
    {
        if (sample == 0)
        {
            Assert.Equal(bank.AsSpan(220, 16).ToArray(), encoded);
            return;
        }
        Assert.Equal(1, sample);
        Assert.Equal(4176, encoded.Length);
        Assert.True(encoded.AsSpan(0, 4).SequenceEqual("RIFF"u8));
        Assert.Equal(4168u, BinaryPrimitives.ReadUInt32LittleEndian(encoded.AsSpan(4)));
        Assert.True(encoded.AsSpan(8, 8).SequenceEqual("WAVEfmt "u8));
        Assert.Equal(52u, BinaryPrimitives.ReadUInt32LittleEndian(encoded.AsSpan(16)));
        Assert.Equal(0x166, BinaryPrimitives.ReadUInt16LittleEndian(encoded.AsSpan(20)));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(encoded.AsSpan(22)));
        Assert.Equal(48_000u, BinaryPrimitives.ReadUInt32LittleEndian(encoded.AsSpan(24)));
        Assert.Equal(48_000u, BinaryPrimitives.ReadUInt32LittleEndian(encoded.AsSpan(44)));
        Assert.True(encoded.AsSpan(72, 4).SequenceEqual("data"u8));
        Assert.Equal(4096u, BinaryPrimitives.ReadUInt32LittleEndian(encoded.AsSpan(76)));
        Assert.Equal(bank.AsSpan(236, 4096).ToArray(), encoded.AsSpan(80).ToArray());
    }

    /// <summary>Authors a tiny valid PCM WAV independently of the production exporter and admission reader.</summary>
    /// <param name="sample">The original sample ordinal whose rate and channel count must be respected.</param>
    /// <returns>A complete header and nonempty frame-aligned PCM payload.</returns>
    private static byte[] Wave(int sample)
    {
        var channels = sample == 0 ? 2 : 1;
        var rate = sample == 0 ? 44_100 : 48_000;
        var bytes = new byte[52];
        "RIFF"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 44);
        "WAVEfmt "u8.CopyTo(bytes.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(22), (ushort)channels);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(24), (uint)rate);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(28), (uint)(rate * channels * 2));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(32), (ushort)(channels * 2));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(34), 16);
        "data"u8.CopyTo(bytes.AsSpan(36));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(40), 8);
        bytes.AsSpan(44).Fill((byte)(sample + 1));
        return bytes;
    }

    /// <summary>Observes one fragmented original cursor and optionally fails reads, restoration or its first retirement.</summary>
    /// <param name="data">The independent encoded fixture or positioned carrier.</param>
    /// <param name="seekable">Whether length and positioning are supported by the original cursor.</param>
    private sealed class ObservedInput(byte[] data, bool seekable) : Stream
    {
        private readonly MemoryStream _input = new(data, writable: false);
        private bool _readAttempted;
        /// <summary>Gets the number of original bytes returned by successful reads.</summary>
        internal long BytesRead { get; private set; }
        /// <summary>Gets the largest requested read buffer before fragmentation.</summary>
        internal int MaximumRequested { get; private set; }
        /// <summary>Gets the number of retirement attempts reaching this cursor.</summary>
        internal int DisposeCalls { get; private set; }
        /// <summary>Gets whether the original cursor was successfully closed.</summary>
        internal bool Closed { get; private set; }
        /// <summary>Gets an optional original read exception.</summary>
        internal Exception? ReadFailure { get; init; }
        /// <summary>Gets an independent restoration failure enabled only after a read attempt.</summary>
        internal Exception? RestoreFailure { get; init; }
        /// <summary>Gets an optional first-close failure; test-owned disposal can subsequently release the fixture.</summary>
        internal Exception? CloseFailure { get; init; }
        /// <summary>Gets an optional same-stack action before a read outcome.</summary>
        internal Action? BeforeRead { get; init; }
        /// <inheritdoc />
        public override bool CanRead => !Closed;
        /// <inheritdoc />
        public override bool CanSeek => !Closed && seekable;
        /// <inheritdoc />
        public override bool CanWrite => false;
        /// <inheritdoc />
        public override long Length => seekable ? _input.Length : throw new NotSupportedException();
        /// <inheritdoc />
        public override long Position
        {
            get => seekable ? _input.Position : throw new NotSupportedException();
            set
            {
                if (!seekable)
                {
                    throw new NotSupportedException();
                }
                if (_readAttempted && RestoreFailure is { } failure)
                {
                    throw failure;
                }
                _input.Position = value;
            }
        }
        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        /// <inheritdoc />
        public override int Read(Span<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(Closed, this);
            _readAttempted = true;
            BeforeRead?.Invoke();
            if (ReadFailure is { } failure)
            {
                throw failure;
            }
            MaximumRequested = Math.Max(MaximumRequested, buffer.Length);
            var count = _input.Read(buffer[..Math.Min(buffer.Length, 3)]);
            BytesRead += count;
            return count;
        }
        /// <inheritdoc />
        public override long Seek(long offset, SeekOrigin origin) => seekable
            ? _input.Seek(offset, origin) : throw new NotSupportedException();
        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            if (disposing && !Closed)
            {
                DisposeCalls++;
                if (DisposeCalls == 1 && CloseFailure is { } failure)
                {
                    throw failure;
                }
                _input.Dispose();
                Closed = true;
            }
            base.Dispose(disposing);
        }
        /// <inheritdoc />
        public override void Flush() => throw new NotSupportedException();
        /// <inheritdoc />
        public override void SetLength(long value) => throw new NotSupportedException();
        /// <inheritdoc />
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
