using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Vid1;
using NeversoftMultitool.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Exercises actual VID scanning and Ogg remuxing from retained sources, substituting only the external decoder.</summary>
public sealed class Vid1SourceConversionTests : IDisposable
{
    private readonly string _outputRoot;
    private readonly string _outputDirectory;
    private readonly string? _sampleBuildsDirectory;
    private static readonly int[] ExpectedTrackOrder = [0, 1, 2];
    private static readonly ulong[] ExpectedGranules = [0, 0, 0, 1365, 2731, 4096];

    /// <summary>Creates one bounded output directory beneath the checkout's existing TestOutput root.</summary>
    /// <param name="paths">The existing assembly fixture; no corpus discovery is performed.</param>
    public Vid1SourceConversionTests(TestPaths paths)
    {
        _outputRoot = paths.TestOutputDir ?? throw new InvalidOperationException("TestOutput root was not found.");
        _sampleBuildsDirectory = paths.SampleBuildsDir;
        _outputDirectory = Path.Combine(_outputRoot, "vid1-source-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_outputDirectory);
    }

    /// <summary>Removes only this test's bounded output directory after conversion and source cleanup finish.</summary>
    public void Dispose() => TestDirectoryCleanup.Delete(_outputDirectory, _outputRoot, "vid1-source-");

    /// <summary>Archive identity and short reads retain language order, exact Ogg packet bytes and the caller's renamed stem.</summary>
    /// <param name="seekable">Whether the original cursor supports random access or requires bounded staging.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ArchiveSourcePreservesAllTracksAndPlannedNames(bool seekable)
    {
        var data = Fixture();
        using var cursor = new ObservedInput(data, seekable);
        using var source = new WavePassThroughTestSource("original.vid", () => cursor);
        var oggPaths = new List<string>();
        var tracks = new List<int>();

        var result = await Vid1AudioExtractor.ConvertToWavAsync(source, "renamed", _outputDirectory, null,
            TestContext.Current.CancellationToken, async (input, output, token) =>
            {
                oggPaths.Add(input);
                var track = tracks.Count;
                AssertOgg(await File.ReadAllBytesAsync(input, token), track);
                tracks.Add(track);
                Assert.Equal(track == 0 ? "renamed.wav" : $"renamed_track{track}.wav", Path.GetFileName(output));
                Assert.False(source.Disposed);
                await File.WriteAllBytesAsync(output, WaveForTrack(track), token);
                return (true, "");
            });

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(3, result.SamplesWritten);
        Assert.Equal(ExpectedTrackOrder, tracks);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCalls);
        Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);
        if (!seekable)
        {
            Assert.Equal(data.Length, cursor.BytesRead);
        }
        for (var track = 0; track < 3; track++)
        {
            var name = track == 0 ? "renamed.wav" : $"renamed_track{track}.wav";
            Assert.Equal(WaveForTrack(track), await File.ReadAllBytesAsync(Path.Combine(_outputDirectory, name),
                TestContext.Current.CancellationToken));
        }
        Assert.Equal(3, Directory.GetFiles(_outputDirectory).Length);
        Assert.All(oggPaths, path => Assert.False(File.Exists(path)));
    }

    /// <summary>A positioned seekable cursor admits only its remaining VID extent rather than rewinding a prefixed carrier.</summary>
    [Fact]
    public async Task PositionedCursorPreservesRemainingExtent()
    {
        var payload = Fixture();
        var carrier = new byte[payload.Length + 31];
        carrier.AsSpan(0, 31).Fill(0xCC);
        payload.CopyTo(carrier, 31);
        using var cursor = new ObservedInput(carrier, seekable: true) { Position = 31 };
        using var source = new WavePassThroughTestSource("offset.vid", () => cursor);
        var calls = 0;

        var result = await Vid1AudioExtractor.ConvertToWavAsync(source, "positioned", _outputDirectory, 0,
            TestContext.Current.CancellationToken, async (input, output, token) =>
            {
                calls++;
                AssertOgg(await File.ReadAllBytesAsync(input, token), 0);
                await File.WriteAllBytesAsync(output, WaveForTrack(0), token);
                return (true, "");
            });

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, calls);
        Assert.Equal(1, result.SamplesWritten);
        Assert.True(cursor.Closed);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>An explicit original-language ordinal produces just that track and its original numeric suffix.</summary>
    [Fact]
    public async Task SelectedTrackRetainsOriginalOrdinal()
    {
        using var cursor = new ObservedInput(Fixture(), seekable: false);
        using var source = new WavePassThroughTestSource("dubbed.vid", () => cursor);
        string? oggPath = null;
        var calls = 0;

        var result = await Vid1AudioExtractor.ConvertToWavAsync(source, "chosen", _outputDirectory, 2,
            TestContext.Current.CancellationToken, async (input, output, token) =>
            {
                calls++;
                oggPath = input;
                AssertOgg(await File.ReadAllBytesAsync(input, token), 2);
                Assert.Equal("chosen_track2.wav", Path.GetFileName(output));
                await File.WriteAllBytesAsync(output, WaveForTrack(2), token);
                return (true, "");
            });

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, calls);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Equal(Path.Combine(_outputDirectory, "chosen_track2.wav"), Assert.Single(Directory.GetFiles(_outputDirectory)));
        Assert.NotNull(oggPath);
        Assert.False(File.Exists(oggPath));
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>A malformed unselected language rejects the complete source before the selected track reaches decoding.</summary>
    [Fact]
    public async Task MalformedOtherTrackPreventsDecoderAdmission()
    {
        var data = Fixture();
        var lastAudio = data.AsSpan().LastIndexOf("AUDD"u8);
        Assert.True(lastAudio > 0);
        data[lastAudio + 0x14] = 0xFF;
        using var cursor = new ObservedInput(data, seekable: false);
        using var source = new WavePassThroughTestSource("malformed.vid", () => cursor);
        var calls = 0;

        var result = await Vid1AudioExtractor.ConvertToWavAsync(source, "selected", _outputDirectory, 0,
            TestContext.Current.CancellationToken, (_, _, _) =>
            {
                calls++;
                return Task.FromResult((false, "Unexpected decoder."));
            });

        Assert.False(result.Success);
        Assert.Equal("VID1 audio packet header is invalid", result.ErrorMessage);
        Assert.Equal(0, calls);
        Assert.Empty(Directory.GetFiles(_outputDirectory));
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>A later decoder failure or cancellation preserves earlier completed tracks and the legacy zero result count.</summary>
    /// <param name="cancel">Whether the second track is canceled rather than returning a decoder error.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LaterTrackFailureRetainsEarlierOutput(bool cancel)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var cursor = new ObservedInput(Fixture(), seekable: false);
        using var source = new WavePassThroughTestSource("partial.vid", () => cursor);
        var calls = 0;
        var oggPaths = new List<string>();

        var result = await Vid1AudioExtractor.ConvertToWavAsync(source, "partial", _outputDirectory, null,
            cancellation.Token, async (input, output, token) =>
            {
                var track = calls++;
                oggPaths.Add(input);
                AssertOgg(await File.ReadAllBytesAsync(input, token), track);
                await File.WriteAllBytesAsync(output, WaveForTrack(track), token);
                if (track == 0)
                {
                    return (true, "");
                }
                if (cancel)
                {
                    await cancellation.CancelAsync();
                    token.ThrowIfCancellationRequested();
                }
                return (false, "Controlled second-track failure.");
            });

        Assert.False(result.Success);
        Assert.Equal(0, result.SamplesWritten);
        Assert.Equal(cancel ? "Cancelled" : "Controlled second-track failure.", result.ErrorMessage);
        Assert.Equal(2, calls);
        var first = Path.Combine(_outputDirectory, "partial.wav");
        Assert.Equal(first, Assert.Single(Directory.GetFiles(_outputDirectory)));
        Assert.Equal(WaveForTrack(0), await File.ReadAllBytesAsync(first, TestContext.Current.CancellationToken));
        Assert.All(oggPaths, path => Assert.False(File.Exists(path)));
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>A pre-canceled source request cannot open a cursor or enter external decoder discovery.</summary>
    [Fact]
    public async Task PrecancelledSourceAdmissionPreservesToken()
    {
        using var source = new WavePassThroughTestSource("cancel.vid", () => throw new IOException("Unexpected open."));
        var token = new CancellationToken(true);

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Vid1AudioExtractor.ConvertToWavAsync(source, "cancel", _outputDirectory, null, token));

        Assert.Equal(token, failure.CancellationToken);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Empty(Directory.GetFiles(_outputDirectory));
    }

    /// <summary>Original source opening and forward-copy failures retain their exception identity.</summary>
    /// <param name="failOpening">Whether the source fails before returning its independently owned cursor.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SourceFailureRemainsOriginalException(bool failOpening)
    {
        var expected = new IOException("Original VID source failure.");
        using var cursor = new ObservedInput(Fixture(), seekable: false) { ReadFailure = expected };
        using var source = new WavePassThroughTestSource("fault.vid", () => failOpening ? throw expected : cursor);

        var actual = await Assert.ThrowsAsync<IOException>(() =>
            Vid1AudioExtractor.ConvertToWavAsync(source, "fault", _outputDirectory, null, TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.Equal(!failOpening, cursor.Closed);
        Assert.False(source.Disposed);
        Assert.Equal(0, source.Reads);
        Assert.Empty(Directory.GetFiles(_outputDirectory));
    }

    /// <summary>A scanner-caught read failure remains primary even when restoring its borrowed cursor also fails.</summary>
    /// <param name="failRestore">Whether the original cursor independently fails its post-read position restoration.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SwallowedReadFailureRetainsIdentityAcrossPositionRestoration(bool failRestore)
    {
        var expected = new IOException("Original seekable VID read failure.");
        var followup = new IOException("Independent VID position restoration failure.");
        using var cursor = new ObservedInput(Fixture(), seekable: true)
        {
            ReadFailure = expected,
            RestoreFailure = failRestore ? followup : null
        };
        using var source = new WavePassThroughTestSource("seekable-fault.vid", () => cursor);
        var calls = 0;

        var actual = await Assert.ThrowsAsync<IOException>(() =>
            Vid1AudioExtractor.ConvertToWavAsync(source, "fault", _outputDirectory, null,
                TestContext.Current.CancellationToken, (_, _, _) =>
                {
                    calls++;
                    return Task.FromResult((false, "Unexpected decoder."));
                }));

        Assert.Same(expected, actual);
        if (failRestore)
        {
            Assert.Same(followup, actual.Data["Vid1AudioExtractor.SourceFollowupFailure"]);
        }
        Assert.Equal(0, calls);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCalls);
        Assert.False(source.Disposed);
        Assert.Empty(Directory.GetFiles(_outputDirectory));
    }

    /// <summary>A close fault cannot replace the original staging exception or caller cancellation.</summary>
    /// <param name="cancel">Whether the primary read failure is the exact caller cancellation object.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StagingFailureRetainsIdentityWhenCursorCloseAlsoFails(bool cancel)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Exception expected = cancel
            ? new OperationCanceledException("Original VID cancellation.", cancellation.Token)
            : new IOException("Original VID staging read failure.");
        var closeFailure = new IOException("Independent VID cursor close failure.");
        using var cursor = new ObservedInput(Fixture(), seekable: false)
        {
            ReadFailure = expected,
            BeforeRead = () =>
            {
                if (cancel)
                {
                    cancellation.Cancel();
                }
            },
            CloseFailure = closeFailure
        };
        using var source = new WavePassThroughTestSource("double-fault.vid", () => cursor);

        var actual = await Record.ExceptionAsync(() =>
            Vid1AudioExtractor.ConvertToWavAsync(source, "fault", _outputDirectory, null, cancellation.Token));

        Assert.Same(expected, actual);
        Assert.NotNull(actual);
        Assert.Same(closeFailure, actual.Data["Vid1AudioExtractor.InputCleanupFailure"]);
        if (cancel)
        {
            Assert.Equal(cancellation.Token, Assert.IsType<OperationCanceledException>(actual).CancellationToken);
        }
        Assert.Equal(1, cursor.DisposeCalls);
        Assert.False(source.Disposed);
        Assert.Empty(Directory.GetFiles(_outputDirectory));
    }

    /// <summary>A successful conversion followed by source-close failure retains its written track and original close exception.</summary>
    [Fact]
    public async Task CursorCloseFailureRetainsCompletedTrack()
    {
        var expected = new IOException("Original VID close failure.");
        using var cursor = new ObservedInput(Fixture(), seekable: true) { CloseFailure = expected };
        using var source = new WavePassThroughTestSource("close.vid", () => cursor);
        string? oggPath = null;

        var actual = await Assert.ThrowsAsync<IOException>(() =>
            Vid1AudioExtractor.ConvertToWavAsync(source, "closed", _outputDirectory, 0,
                TestContext.Current.CancellationToken, async (input, output, token) =>
                {
                    oggPath = input;
                    AssertOgg(await File.ReadAllBytesAsync(input, token), 0);
                    await File.WriteAllBytesAsync(output, WaveForTrack(0), token);
                    return (true, "");
                }));

        Assert.Same(expected, actual);
        Assert.NotNull(oggPath);
        Assert.False(File.Exists(oggPath));
        Assert.Equal(WaveForTrack(0), await File.ReadAllBytesAsync(Path.Combine(_outputDirectory, "closed.wav"),
            TestContext.Current.CancellationToken));
        Assert.Equal(1, cursor.DisposeCalls);
        Assert.False(source.Disposed);
    }

    /// <summary>An explicit payload never opens or materializes the source, regardless of the operation entry point.</summary>
    /// <param name="asynchronous">Whether the asynchronous common operation is selected.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreparedPayloadRetainsPrecedence(bool asynchronous)
    {
        using var source = new WavePassThroughTestSource("absent.vid", () => throw new IOException("Unexpected open."));
        var request = new AudioConversionRequest(source, source.EntryName, "VID", _outputDirectory, "prepared")
        {
            Payload = [1, 2, 3]
        };

        var result = asynchronous
            ? await new AudioConversionOperation().ExecuteAsync(request, TestContext.Current.CancellationToken)
            : AudioConversionOperation.Execute(request, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Empty(Directory.GetFiles(_outputDirectory));
    }

    /// <summary>Both common operation entry points use the unprepared VID source without whole-payload reads.</summary>
    /// <param name="asynchronous">Whether the asynchronous common operation is selected.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnpreparedOperationUsesOriginalCursor(bool asynchronous)
    {
        using var cursor = new ObservedInput([1, 2, 3], seekable: false);
        using var source = new WavePassThroughTestSource("malformed.vid", () => cursor);
        var request = new AudioConversionRequest(source, source.EntryName, "VID", _outputDirectory, "unprepared");

        var result = asynchronous
            ? await new AudioConversionOperation().ExecuteAsync(request, TestContext.Current.CancellationToken)
            : AudioConversionOperation.Execute(request, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
        Assert.Empty(Directory.GetFiles(_outputDirectory));
    }

    /// <summary>Runs the exact original GameCube fixture through the real source, remux and external decoder route when explicitly selected.</summary>
    [CorpusFact]
    public async Task OriginalGameCubeSourceProducesRenamedStereoWave()
    {
        var path = _sampleBuildsDirectory is null ? string.Empty : Path.Combine(_sampleBuildsDirectory,
            "Tony Hawk's American Wasteland (2005-8-22, GC - Final)", "movies", "vid", "atvi.vid");
        Assert.SkipWhen(!File.Exists(path), "Exact original THAW GameCube atvi.vid fixture is unavailable.");
        Assert.SkipWhen(SfdConverter.FindFfmpeg() is null, "The existing FFmpeg executable is unavailable.");
        Assert.Equal(1_821_888, new FileInfo(path).Length);
        FileStream? cursor = null;
        using var source = new WavePassThroughTestSource("atvi.vid", () => cursor = File.OpenRead(path), path);
        try
        {
            var result = await Vid1AudioExtractor.ConvertToWavAsync(source, "original-renamed", _outputDirectory, 0,
                TestContext.Current.CancellationToken);

            Assert.True(result.Success, result.ErrorMessage);
            Assert.Equal(1, result.SamplesWritten);
            Assert.Equal(1, source.Opens);
            Assert.Equal(0, source.Reads);
            Assert.False(source.Disposed);
            Assert.NotNull(cursor);
            Assert.False(cursor.CanRead);
            var output = Path.Combine(_outputDirectory, "original-renamed.wav");
            Assert.Equal(output, Assert.Single(Directory.GetFiles(_outputDirectory)));
            using var wave = File.OpenRead(output);
            AssertStereoWave(wave);
        }
        finally
        {
            if (cursor is not null)
            {
                await cursor.DisposeAsync();
            }
        }
    }

    /// <summary>Checks PCM format and nonempty frame alignment independently without loading decoded sample data.</summary>
    /// <param name="wave">The borrowed output cursor positioned at its RIFF header.</param>
    private static void AssertStereoWave(Stream wave)
    {
        Span<byte> header = stackalloc byte[12];
        wave.ReadExactly(header);
        Assert.True(header[..4].SequenceEqual("RIFF"u8));
        Assert.True(header[8..].SequenceEqual("WAVE"u8));
        var end = 8L + BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
        Assert.Equal(wave.Length, end);
        var foundFormat = false;
        var foundData = false;
        Span<byte> chunk = stackalloc byte[8];
        Span<byte> format = stackalloc byte[16];
        while (wave.Position < end)
        {
            Assert.True(end - wave.Position >= chunk.Length);
            wave.ReadExactly(chunk);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
            var next = wave.Position + size + (size & 1);
            Assert.True(next <= end);
            if (chunk[..4].SequenceEqual("fmt "u8))
            {
                Assert.True(size >= format.Length);
                wave.ReadExactly(format);
                Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(format));
                Assert.Equal(2, BinaryPrimitives.ReadUInt16LittleEndian(format[2..]));
                Assert.Equal(44_100u, BinaryPrimitives.ReadUInt32LittleEndian(format[4..]));
                Assert.Equal(4, BinaryPrimitives.ReadUInt16LittleEndian(format[12..]));
                Assert.Equal(16, BinaryPrimitives.ReadUInt16LittleEndian(format[14..]));
                foundFormat = true;
            }
            else if (chunk[..4].SequenceEqual("data"u8))
            {
                Assert.True(size > 0);
                Assert.Equal(0u, size % 4);
                foundData = true;
            }
            wave.Position = next;
        }
        Assert.True(foundFormat);
        Assert.True(foundData);
    }

    /// <summary>Repeats an independently authored frame so every language has three distinguishable original packets.</summary>
    /// <returns>The small three-language VID fixture; no production parser constructs the expected bytes.</returns>
    private static byte[] Fixture()
    {
        var data = Vid1TestBuilder.CreateMultiTrackVid1(3, track => 32000 + track * 1000,
            track => track + 1, _ => 4096);
        var frameOffset = data.AsSpan().IndexOf("FRAM"u8);
        var frame = data.AsSpan(frameOffset).ToArray();
        return [.. data, .. frame, .. frame];
    }

    /// <summary>Creates a valid small WAV whose independent payload length identifies its original track.</summary>
    /// <param name="track">The original zero-based language ordinal.</param>
    /// <returns>Deterministic decoded bytes used only by the substitute external decoder.</returns>
    private static byte[] WaveForTrack(int track) => WavePassThroughTestData.Build(8 + track * 2);

    /// <summary>Checks actual remux pages against literal source packets and an independent bitwise Ogg checksum.</summary>
    /// <param name="bytes">Actual Ogg bytes produced by the scanner/remux pipeline.</param>
    /// <param name="track">The original language ordinal which must survive remuxing.</param>
    private static void AssertOgg(byte[] bytes, int track)
    {
        var offset = 0;
        for (var page = 0; page < 6; page++)
        {
            Assert.True(bytes.Length - offset >= 28);
            Assert.Equal("OggS"u8.ToArray(), bytes.AsSpan(offset, 4).ToArray());
            Assert.Equal(0, bytes[offset + 4]);
            var flags = page == 0 ? 2 : 0;
            if (page == 5)
            {
                flags = 4;
            }
            Assert.Equal(flags, bytes[offset + 5]);
            Assert.Equal(0x31564944u + (uint)track, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 14)));
            Assert.Equal((uint)page, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 18)));
            Assert.Equal(ExpectedGranules[page], BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(offset + 6)));
            var segments = bytes[offset + 26];
            Assert.True(bytes.Length - offset >= 27 + segments);
            var payloadLength = 0;
            for (var segment = 0; segment < segments; segment++)
            {
                payloadLength += bytes[offset + 27 + segment];
            }
            var pageLength = 27 + segments + payloadLength;
            Assert.True(bytes.Length - offset >= pageLength);
            var pageBytes = bytes.AsSpan(offset, pageLength).ToArray();
            var expectedCrc = BinaryPrimitives.ReadUInt32LittleEndian(pageBytes.AsSpan(22));
            pageBytes.AsSpan(22, 4).Clear();
            Assert.Equal(expectedCrc, OggChecksum(pageBytes));
            var payload = bytes.AsSpan(offset + 27 + segments, payloadLength);
            if (page == 0)
            {
                var expected = new byte[30];
                expected[0] = 1;
                "vorbis"u8.CopyTo(expected.AsSpan(1));
                expected[11] = (byte)(track + 1);
                BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(12), (uint)(32000 + track * 1000));
                expected[28] = 0xB8;
                expected[29] = 1;
                Assert.Equal(expected, payload.ToArray());
            }
            else if (page == 1)
            {
                Assert.True(payload.StartsWith("\u0003vorbis"u8));
            }
            else if (page == 2)
            {
                byte[] expected = [5, 118, 111, 114, 98, 105, 115, 21, 24, 27, 30, 33, 36, 39, 42, 45];
                Assert.Equal(expected, payload.ToArray());
            }
            else
            {
                Assert.Equal(new byte[] { 0x60, (byte)(0x10 + track), 0x22, 0x33 }, payload.ToArray());
            }
            offset += pageLength;
        }
        Assert.Equal(bytes.Length, offset);
    }

    /// <summary>Evaluates the published Ogg polynomial bitwise without production checksum tables or parser helpers.</summary>
    /// <param name="page">The complete page with its four checksum bytes cleared.</param>
    /// <returns>The independent unsigned Ogg CRC for comparison to the serialized page.</returns>
    private static uint OggChecksum(ReadOnlySpan<byte> page)
    {
        uint crc = 0;
        foreach (var value in page)
        {
            crc ^= (uint)value << 24;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 0x80000000) != 0 ? (crc << 1) ^ 0x04C11DB7 : crc << 1;
            }
        }
        return crc;
    }

    /// <summary>Observes one original cursor, short reads and one injected close fault without owning the caller's source.</summary>
    /// <param name="data">The independently authored encoded input.</param>
    /// <param name="seekable">Whether the original supports positioning and length observations.</param>
    private sealed class ObservedInput(byte[] data, bool seekable) : Stream
    {
        private readonly MemoryStream _input = new(data, writable: false);
        private bool _readAttempted;
        /// <summary>Gets the total original bytes returned to the consumer.</summary>
        internal long BytesRead { get; private set; }
        /// <summary>Gets the largest requested read length before short-read fragmentation.</summary>
        internal int MaximumRequested { get; private set; }
        /// <summary>Gets how many close attempts reached the original cursor.</summary>
        internal int DisposeCalls { get; private set; }
        /// <summary>Gets whether the underlying input has successfully retired.</summary>
        internal bool Closed { get; private set; }
        /// <summary>Gets an optional original read failure retained by identity.</summary>
        internal Exception? ReadFailure { get; init; }
        /// <summary>Gets an optional restoration failure enabled only after a read attempt.</summary>
        internal Exception? RestoreFailure { get; init; }
        /// <summary>Gets an optional first-close failure; a final test-owned close can release the fixture.</summary>
        internal Exception? CloseFailure { get; init; }
        /// <summary>Gets an optional same-stack action immediately before the injected read outcome.</summary>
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
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(Read(buffer.Span));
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
