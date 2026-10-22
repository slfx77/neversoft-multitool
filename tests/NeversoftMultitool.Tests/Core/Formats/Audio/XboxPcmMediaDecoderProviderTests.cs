// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Audio;
using Slfx77.Multitool.Media.Playback;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Pins the legacy-container/Shared-range seam with authored bytes and no filesystem or native decoder.</summary>
public sealed class XboxPcmMediaDecoderProviderTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static MediaDecoderInput Input() => new(Path.GetFullPath("unused-xbox-provider-input"), "misnamed.bin");

    /// <summary>The browser's encoded staging route preserves Xbox bytes and reaches the registered provider without rendering a WAV.</summary>
    [Fact]
    public async Task EncodedPlaybackPreparationReachesProviderAndRetiresAfterDecoder()
    {
        var bytes = Wave(tail: 3, riffExtra: 2);
        using var source = new WavePassThroughTestSource("original.pcm", () => new MemoryStream(bytes, writable: false));
        Assert.True(AudioPlaybackPreparation.IsNativeCandidate("PCM"));
        string path;
        await using (var prepared = await AudioPlaybackPreparation.PrepareAsync(source, "original.pcm", bytes.Length, Token))
        {
            path = prepared.FilePath;
            Assert.Equal(".pcm", Path.GetExtension(path));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(path, Token));
            var input = new MediaDecoderInput(path, "original.pcm");
            await using (var decoder = Assert.IsType<PcmDecodedMediaDecoder>(
                             await new XboxPcmMediaDecoderProvider().TryOpenAsync(input, Token)))
            {
                Assert.Equal(TimeSpan.FromMilliseconds(128), decoder.Description.Duration);
                var samples = new float[64];
                var read = await decoder.ReadAudioAsync(samples, Token);
                Assert.Equal(new DecodedAudioReadResult(0, 64, TimeSpan.Zero), read);
                for (var frame = 0; frame < samples.Length; frame++)
                {
                    Assert.Equal((1000 + frame * 2) / 32768f, samples[frame]);
                }
            }
            Assert.True(File.Exists(path));
        }
        Assert.False(File.Exists(path));
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>A declared RIFF endpoint two bytes past EOF retains independent literal mono/stereo cursors.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task LegacyRiffPlusTwoKeepsLiteralSamplesAndIndependentFrameSeeks(int channels)
    {
        var blockAlign = 36 * channels;
        var bytes = Wave(channels, tail: 3, riffExtra: 2, trailingBlocks: 1);
        var original = bytes.ToArray();
        using var firstStream = new ProviderTestStream(bytes, 2 * blockAlign + 3);
        using var secondStream = new ProviderTestStream(bytes, 2 * blockAlign + 3);
        var cursors = new Queue<Stream>([firstStream, secondStream]);
        var provider = new XboxPcmMediaDecoderProvider(_ => cursors.Dequeue());
        var input = Input();
        await using var first = Assert.IsType<PcmDecodedMediaDecoder>(await provider.TryOpenAsync(input, Token));
        await using var second = Assert.IsType<PcmDecodedMediaDecoder>(await provider.TryOpenAsync(input, Token));

        Assert.Empty(cursors);
        Assert.Equal(0, firstStream.PayloadReadCalls);
        Assert.Equal(0, secondStream.PayloadReadCalls);
        Assert.Equal("neversoft-xbox-ima-adpcm", provider.Id);
        Assert.Equal("audio:xbox:0", first.Selection.AudioTrackId);
        Assert.Equal(TimeSpan.FromMilliseconds(128), first.Description.Duration);
        Assert.Equal(DecodedMediaSeekKind.Indexed, first.Description.SeekKind);
        var frame = new float[channels];
        Assert.Equal(new DecodedAudioReadResult(0, 1, TimeSpan.Zero), await first.ReadAudioAsync(frame, Token));
        Assert.Equal(1000 / 32768f, frame[0]);
        if (channels == 2)
        {
            Assert.Equal(-1000 / 32768f, frame[1]);
        }
        var block = new float[64 * channels];
        Assert.Equal(64, (await second.ReadAudioAsync(block, Token)).FrameCount);
        for (var index = 0; index < 64; index++)
        {
            Assert.Equal((1000 + 2 * index) / 32768f, block[index * channels]);
            if (channels == 2)
            {
                Assert.Equal((-1000 - 2 * index) / 32768f, block[index * 2 + 1]);
            }
        }
        Assert.Equal(1L, (await first.ReadAudioAsync(frame, Token)).StartFrame);
        Assert.Equal(1002 / 32768f, frame[0]);
        var position = TimeSpan.FromMilliseconds(75);
        Assert.Equal(new DecodedMediaPosition(position, first.Selection),
            await first.SeekAsync(new DecodedMediaSeekRequest(position, first.Selection), Token));
        Assert.Equal(75L, (await first.ReadAudioAsync(frame, Token)).StartFrame);
        Assert.Equal(2022 / 32768f, frame[0]);
        if (channels == 2)
        {
            Assert.Equal(-3022 / 32768f, frame[1]);
        }
        var end = first.Description.Duration!.Value;
        await first.SeekAsync(new DecodedMediaSeekRequest(end, first.Selection), Token);
        var reads = firstStream.ReadCalls;
        Assert.Equal(0, (await first.ReadAudioAsync(frame, Token)).FrameCount);
        Assert.Equal(reads, firstStream.ReadCalls);
        Assert.Equal(48L + 2 * blockAlign, firstStream.MaximumReadEnd);
        Assert.Equal(blockAlign, firstStream.MaximumReadRequest);
        Assert.Equal(original, bytes);
    }

    /// <summary>Actual EOF clamps a too-large data declaration and an incomplete tail never becomes another block.</summary>
    [Theory]
    [InlineData(1, 0)]
    [InlineData(1, 3)]
    [InlineData(2, 0)]
    [InlineData(2, 71)]
    public async Task ShortDataUsesOnlyAvailableCompleteBlocks(int channels, int tail)
    {
        var bytes = Wave(channels, tail: tail, declaredExtra: 200, riffExtra: 202);
        using var stream = new ProviderTestStream(bytes);
        var provider = new XboxPcmMediaDecoderProvider(_ => stream);
        await using var decoder = Assert.IsType<PcmDecodedMediaDecoder>(await provider.TryOpenAsync(Input(), Token));
        Assert.Equal(0, stream.PayloadReadCalls);
        Assert.Equal(TimeSpan.FromMilliseconds(128), decoder.Description.Duration);
        var samples = new float[64 * channels];
        Assert.Equal(64, (await decoder.ReadAudioAsync(samples, Token)).FrameCount);
        Assert.Equal(64, (await decoder.ReadAudioAsync(samples, Token)).FrameCount);
        Assert.Equal(2000 / 32768f, samples[0]);
        if (channels == 2)
        {
            Assert.Equal(-3000 / 32768f, samples[1]);
        }
        Assert.Equal(0, (await decoder.ReadAudioAsync(samples, Token)).FrameCount);
        Assert.Equal(48L + 2 * 36 * channels, stream.MaximumReadEnd);
    }

    /// <summary>Only unrecognized bytes or a readable foreign WAVE codec permit a clean provider decline.</summary>
    [Theory]
    [InlineData("not-wave")]
    [InlineData("short-magic")]
    [InlineData("other-tag")]
    public async Task UnsupportedContentDeclinesAfterOneSuccessfulClose(string kind)
    {
        var bytes = kind switch
        {
            "short-magic" => new byte[7],
            "not-wave" => new byte[48],
            _ => Wave()
        };
        if (kind == "other-tag")
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(20), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(22), 3);
        }
        using var stream = new ProviderTestStream(bytes);
        var provider = new XboxPcmMediaDecoderProvider(_ => stream);
        Assert.Null(await provider.TryOpenAsync(Input(), Token));
        Assert.True(stream.Closed);
        Assert.Equal(1, stream.CloseAttempts);
        Assert.Equal(0, stream.PayloadReadCalls);
    }

    /// <summary>Recognized malformed layouts and original Xbox geometry errors never become a clean codec decline.</summary>
    [Theory]
    [InlineData("missing-fmt")]
    [InlineData("chunk-bound")]
    [InlineData("channels")]
    [InlineData("alignment")]
    [InlineData("rate")]
    [InlineData("empty")]
    [InlineData("partial-only")]
    public async Task RecognizedCorruptionPropagatesAfterOwnedCursorRetirement(string mutation)
    {
        var bytes = Wave();
        switch (mutation)
        {
            case "missing-fmt": "data"u8.CopyTo(bytes.AsSpan(12)); break;
            case "chunk-bound": BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), uint.MaxValue); break;
            case "channels": BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(22), 3); break;
            case "alignment": BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(32), 35); break;
            case "rate": BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(24), 0); break;
            case "empty": BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(44), 0); break;
            case "partial-only": BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(44), 35); break;
        }
        using var stream = new ProviderTestStream(bytes);
        var provider = new XboxPcmMediaDecoderProvider(_ => stream);
        await Assert.ThrowsAsync<InvalidDataException>(() => provider.TryOpenAsync(Input(), Token).AsTask());
        Assert.True(stream.Closed);
        Assert.Equal(1, stream.CloseAttempts);
        Assert.Equal(0, stream.PayloadReadCalls);
    }

    /// <summary>Legacy informational bits/rate/extension declarations do not accidentally select Shared's strict WAVE parser.</summary>
    [Fact]
    public async Task InformationalLegacyFieldsRemainUninterpreted()
    {
        var bytes = Wave();
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(28), -1);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(34), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(38), 31);
        using var stream = new ProviderTestStream(bytes);
        var provider = new XboxPcmMediaDecoderProvider(_ => stream);
        await using var decoder = Assert.IsType<PcmDecodedMediaDecoder>(await provider.TryOpenAsync(Input(), Token));
        var samples = new float[1];
        Assert.Equal(1, (await decoder.ReadAudioAsync(samples, Token)).FrameCount);
        Assert.Equal(1000 / 32768f, samples[0]);
    }

    /// <summary>Operational NotSupportedException instances retain their original identity and cannot trigger fallback.</summary>
    [Theory]
    [InlineData("open")]
    [InlineData("read")]
    [InlineData("position")]
    [InlineData("length")]
    public async Task OriginalOperationalFailuresCannotBecomeUnsupportedContent(string stage)
    {
        var original = new NotSupportedException($"original Xbox {stage} failure");
        using var stream = new ProviderTestStream(Wave());
        switch (stage)
        {
            case "read": stream.ReadFailure = original; break;
            case "position": stream.PositionFailure = original; break;
            case "length": stream.LengthFailure = original; break;
        }
        var provider = new XboxPcmMediaDecoderProvider(_ => stage == "open" ? throw original : stream);
        var failure = await Assert.ThrowsAsync<NotSupportedException>(() => provider.TryOpenAsync(Input(), Token).AsTask());
        Assert.Same(original, failure);
        Assert.Equal(stage == "open" ? 0 : 1, stream.CloseAttempts);
        Assert.Equal(stage != "open", stream.Closed);
    }

    /// <summary>Pre-cancellation does not invoke the opener or acquire input ownership.</summary>
    [Fact]
    public async Task PreCancellationDoesNotOpenInput()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        await cancellation.CancelAsync();
        var opens = 0;
        var provider = new XboxPcmMediaDecoderProvider(_ => { opens++; throw new IOException("must not open"); });
        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            provider.TryOpenAsync(Input(), cancellation.Token).AsTask());
        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(0, opens);
    }

    /// <summary>Cancellation drains a cursor during opening, magic, metadata, and after Shared has accepted source ownership.</summary>
    [Theory]
    [InlineData("open")]
    [InlineData("magic")]
    [InlineData("metadata")]
    [InlineData("transfer")]
    public async Task CancellationPreservesTokenAndClosesCurrentOwner(string stage)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        using var stream = new ProviderTestStream(Wave());
        if (stage == "magic")
        {
            stream.AfterRead = cancellation.Cancel;
        }
        if (stage == "metadata")
        {
            stream.AfterRead = () =>
            {
                if (stream.ReadCalls == 4)
                {
                    cancellation.Cancel();
                }
            };
        }
        if (stage == "transfer")
        {
            stream.AfterLength = () =>
            {
                if (stream.LengthQueries == 2)
                {
                    cancellation.Cancel();
                }
            };
        }
        var provider = new XboxPcmMediaDecoderProvider(_ =>
        {
            if (stage == "open")
            {
                cancellation.Cancel();
            }
            return stream;
        });
        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            provider.TryOpenAsync(Input(), cancellation.Token).AsTask());
        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.True(stream.Closed);
        Assert.Equal(1, stream.CloseAttempts);
        Assert.Null(failure.Data[IMediaDecoderProvider.PartialDecoderDataKey]);
        Assert.Equal(0, stream.PayloadReadCalls);
    }

    /// <summary>The owning chain cannot release the prepared prerequisite until retained partial input cleanup succeeds.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedPartialCleanupRetainsExactErrorTokenAndSourceLastRetry(bool canceled)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        using var stream = new ProviderTestStream(Wave()) { CloseFailuresRemaining = 2 };
        var original = new IOException("original Xbox admission read failed");
        if (canceled)
        {
            stream.AfterRead = cancellation.Cancel;
        }
        else
        {
            stream.ReadFailure = original;
        }
        var prerequisite = new ObservedOwner();
        var chain = new DecodedMediaProviderChain([new XboxPcmMediaDecoderProvider(_ => stream)]);
        var failure = await Record.ExceptionAsync(() => chain.OpenAsync(Input(), prerequisite, cancellation.Token).AsTask());
        Assert.NotNull(failure);
        if (canceled)
        {
            Assert.Equal(cancellation.Token, Assert.IsAssignableFrom<OperationCanceledException>(failure).CancellationToken);
        }
        else
        {
            Assert.Same(original, failure);
        }
        Assert.Same(stream, failure.Data[IMediaDecoderProvider.PartialDecoderDataKey]);
        Assert.Same(stream.CloseFailure, failure.Data[XboxPcmMediaDecoderProvider.CleanupFailureDataKey]);
        Assert.False(stream.Closed);
        Assert.Equal(2, stream.CloseAttempts);
        Assert.Equal(0, prerequisite.Calls);
        var retirement = Assert.IsAssignableFrom<IAsyncDisposable>(failure.Data[DecodedMediaProviderChain.RetirementDataKey]);
        await retirement.DisposeAsync();
        Assert.True(stream.Closed);
        Assert.Equal(3, stream.CloseAttempts);
        Assert.Equal(1, prerequisite.Calls);
    }

    /// <summary>A decline-close failure is retained after one attempt rather than retried inside the same provider call.</summary>
    [Fact]
    public async Task FailedUnsupportedCloseCannotBecomeCleanDeclineOrEagerRetry()
    {
        using var stream = new ProviderTestStream(new byte[12]) { CloseFailuresRemaining = 1 };
        var provider = new XboxPcmMediaDecoderProvider(_ => stream);
        var failure = await Assert.ThrowsAsync<IOException>(() => provider.TryOpenAsync(Input(), Token).AsTask());
        Assert.Same(stream.CloseFailure, failure);
        Assert.Same(stream, failure.Data[IMediaDecoderProvider.PartialDecoderDataKey]);
        Assert.Equal(1, stream.CloseAttempts);
        Assert.False(stream.Closed);
        await Assert.IsAssignableFrom<IAsyncDisposable>(failure.Data[IMediaDecoderProvider.PartialDecoderDataKey]).DisposeAsync();
        Assert.True(stream.Closed);
        Assert.Equal(2, stream.CloseAttempts);
    }

    /// <summary>A final cancellation retains the constructed Shared decoder if its source cannot close.</summary>
    [Fact]
    public async Task FinalCancellationRetainsConstructedDecoderForExplicitCleanup()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        using var stream = new ProviderTestStream(Wave()) { CloseFailuresRemaining = 1 };
        stream.AfterLength = () =>
        {
            if (stream.LengthQueries == 2)
            {
                cancellation.Cancel();
            }
        };
        var provider = new XboxPcmMediaDecoderProvider(_ => stream);
        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            provider.TryOpenAsync(Input(), cancellation.Token).AsTask());
        Assert.Equal(cancellation.Token, failure.CancellationToken);
        var retirement = Assert.IsType<PcmDecodedMediaDecoder>(failure.Data[IMediaDecoderProvider.PartialDecoderDataKey]);
        Assert.Equal(1, stream.CloseAttempts);
        Assert.False(stream.Closed);
        await retirement.DisposeAsync();
        Assert.True(stream.Closed);
        Assert.Equal(2, stream.CloseAttempts);
    }

    /// <summary>A successfully returned decoder keeps the caller's prepared owner behind a retryable cursor close.</summary>
    [Fact]
    public async Task ReturnedDecoderRetiresCursorBeforePreparedPrerequisite()
    {
        using var stream = new ProviderTestStream(Wave());
        var prerequisite = new ObservedOwner();
        var chain = new DecodedMediaProviderChain([new XboxPcmMediaDecoderProvider(_ => stream)]);
        var decoder = await chain.OpenAsync(Input(), prerequisite, Token);
        stream.CloseFailuresRemaining = 1;
        await Assert.ThrowsAsync<IOException>(() => decoder.DisposeAsync().AsTask());
        Assert.False(stream.Closed);
        Assert.Equal(0, prerequisite.Calls);
        await decoder.DisposeAsync();
        Assert.True(stream.Closed);
        Assert.Equal(1, prerequisite.Calls);
        Assert.Equal(2, stream.CloseAttempts);
    }

    /// <summary>The existing NMT stream reader's int-representation guard remains an I/O failure, without a large allocation.</summary>
    [Fact]
    public async Task LongRiffInputKeepsExistingRepresentationLimit()
    {
        using var stream = new ProviderTestStream(Wave()) { ReportedLength = (long)int.MaxValue + 1 };
        var provider = new XboxPcmMediaDecoderProvider(_ => stream);
        var failure = await Assert.ThrowsAsync<IOException>(() => provider.TryOpenAsync(Input(), Token).AsTask());
        Assert.Equal("The audio input exceeds the original int byte-array representation limit.", failure.Message);
        Assert.True(stream.Closed);
        Assert.Equal(1, stream.CloseAttempts);
        Assert.Equal(0, stream.PayloadReadCalls);
    }

    /// <summary>Opening never reads payload headers; later corruption keeps absolute diagnostics and explicit seek recovery.</summary>
    [Fact]
    public async Task MalformedLaterBlockRemainsLazyAndCannotBecomeProviderDecline()
    {
        var bytes = Wave(2);
        bytes[48 + 72 + 4 + 2] = 89;
        using var stream = new ProviderTestStream(bytes);
        var provider = new XboxPcmMediaDecoderProvider(_ => stream);
        await using var decoder = Assert.IsType<PcmDecodedMediaDecoder>(await provider.TryOpenAsync(Input(), Token));
        Assert.Equal(0, stream.PayloadReadCalls);
        var samples = new float[128];
        Assert.Equal(64, (await decoder.ReadAudioAsync(samples, Token)).FrameCount);
        var failure = await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await decoder.ReadAudioAsync(samples, Token);
        });
        Assert.Contains("block 1, channel 1", failure.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await decoder.ReadAudioAsync(samples, Token);
        });
        await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.Zero, decoder.Selection), Token);
        Assert.Equal(64, (await decoder.ReadAudioAsync(samples, Token)).FrameCount);
    }

    /// <summary>A custom opener must still provide the independent readable seekable cursor needed by the existing source.</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task MissingCapabilitiesFailBeforeParserAndRetireOwnedCursor(bool readable, bool seekable)
    {
        using var stream = new ProviderTestStream(Wave(), readable: readable, seekable: seekable);
        var provider = new XboxPcmMediaDecoderProvider(_ => stream);
        await Assert.ThrowsAsync<ArgumentException>(() => provider.TryOpenAsync(Input(), Token).AsTask());
        Assert.Equal(0, stream.ReadCalls);
        Assert.Equal(0, stream.LengthQueries);
        Assert.Equal(1, stream.CloseAttempts);
        Assert.True(stream.Closed);
    }

    /// <summary>Authors RIFF fields and Xbox channel words independently; one nibble gives an exact signed two-unit ramp.</summary>
    private static byte[] Wave(int channels = 1, int tail = 0, int declaredExtra = 0, int riffExtra = 0,
        int trailingBlocks = 0)
    {
        var blockAlign = 36 * channels;
        var dataLength = 2 * blockAlign + tail;
        var bytes = new byte[48 + dataLength + trailingBlocks * blockAlign];
        "RIFF"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), checked((uint)(bytes.Length - 8 + riffExtra)));
        "WAVEfmt "u8.CopyTo(bytes.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), 20);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(20), 0x69);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(22), checked((ushort)channels));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(24), 1000);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(28), 1000 * blockAlign / 64);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(32), checked((ushort)blockAlign));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(34), 4);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(36), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(38), 64);
        "data"u8.CopyTo(bytes.AsSpan(40));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(44), checked((uint)(dataLength + declaredExtra)));
        for (var block = 0; block < 2; block++)
        {
            var origin = 48 + block * blockAlign;
            for (var channel = 0; channel < channels; channel++)
            {
                var predictor = channel == 0 ? 1000 + block * 1000 : -1000 - block * 2000;
                BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(origin + channel * 4), checked((short)predictor));
                for (var index = 0; index < 32; index++)
                {
                    var target = origin + 4 * channels + index / 4 * (4 * channels) + channel * 4 + index % 4;
                    bytes[target] = channel == 0 ? (byte)0x11 : (byte)0x99;
                }
            }
        }
        bytes.AsSpan(48 + 2 * blockAlign).Fill(255);
        return bytes;
    }

    /// <summary>In-memory fragmented cursor with observable input faults, actual data bounds and retryable closure.</summary>
    private sealed class ProviderTestStream(byte[] bytes, int? dataLength = null, bool readable = true,
        bool seekable = true) : Stream
    {
        private long _position;
        internal bool Closed { get; private set; }
        internal int ReadCalls { get; private set; }
        internal int PayloadReadCalls { get; private set; }
        internal int MaximumReadRequest { get; private set; }
        internal long MaximumReadEnd { get; private set; }
        internal int LengthQueries { get; private set; }
        internal int CloseAttempts { get; private set; }
        internal int CloseFailuresRemaining { get; set; }
        internal long? ReportedLength { get; set; }
        internal Exception? ReadFailure { get; set; }
        internal Exception? PositionFailure { get; set; }
        internal Exception? LengthFailure { get; set; }
        internal Action? AfterRead { get; set; }
        internal Action? AfterLength { get; set; }
        internal IOException CloseFailure { get; } = new("synthetic Xbox cursor close failure");
        public override bool CanRead => !Closed && readable;
        public override bool CanSeek => !Closed && seekable;
        public override bool CanWrite => false;
        public override long Length
        {
            get
            {
                ObjectDisposedException.ThrowIf(Closed, this);
                LengthQueries++;
                if (LengthFailure is { } failure)
                {
                    throw failure;
                }
                AfterLength?.Invoke();
                return ReportedLength ?? bytes.LongLength;
            }
        }
        public override long Position
        {
            get => _position;
            set
            {
                ObjectDisposedException.ThrowIf(Closed, this);
                if (PositionFailure is { } failure)
                {
                    throw failure;
                }
                ArgumentOutOfRangeException.ThrowIfNegative(value);
                _position = value;
            }
        }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(Closed, this);
            if (!readable)
            {
                throw new NotSupportedException();
            }
            if (ReadFailure is { } failure)
            {
                throw failure;
            }
            var dataEnd = 48L + (dataLength ?? Math.Max(0, bytes.Length - 48));
            if (_position >= 48 && buffer.Length > dataEnd - _position)
            {
                throw new IOException("Read escaped the authored data extent.");
            }
            ReadCalls++;
            if (_position >= 48)
            {
                PayloadReadCalls++;
            }
            MaximumReadRequest = Math.Max(MaximumReadRequest, buffer.Length);
            var count = (int)Math.Min(Math.Min(buffer.Length, 5), Math.Max(0L, bytes.LongLength - _position));
            if (count != 0)
            {
                bytes.AsSpan((int)_position, count).CopyTo(buffer);
            }
            _position += count;
            MaximumReadEnd = Math.Max(MaximumReadEnd, _position);
            AfterRead?.Invoke();
            return count;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(Read(buffer.Span));
        }
        public override long Seek(long offset, SeekOrigin origin)
        {
            var start = origin switch
            {
                SeekOrigin.Begin => 0,
                SeekOrigin.Current => Position,
                SeekOrigin.End => Length,
                _ => throw new ArgumentOutOfRangeException(nameof(origin))
            };
            Position = checked(start + offset);
            return Position;
        }
        public override ValueTask DisposeAsync()
        {
            CloseAttempts++;
            if (CloseFailuresRemaining > 0)
            {
                CloseFailuresRemaining--;
                return ValueTask.FromException(CloseFailure);
            }
            Closed = true;
            return base.DisposeAsync();
        }
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Closed = true;
            }
            base.Dispose(disposing);
        }
    }

    private sealed class ObservedOwner : IAsyncDisposable
    {
        internal int Calls { get; private set; }
        public ValueTask DisposeAsync() { Calls++; return ValueTask.CompletedTask; }
    }
}
