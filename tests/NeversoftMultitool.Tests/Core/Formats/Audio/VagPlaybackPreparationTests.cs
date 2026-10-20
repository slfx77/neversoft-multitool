using Slfx77.Multitool.Core.Playback;
using NeversoftMultitool.Core.Formats.Archives;
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Exercises bounded VAG staging and source retirement without codecs, native playback or corpus fixtures.</summary>
public sealed class VagPlaybackPreparationTests
{
    /// <summary>One forward cursor preserves the full encoded extent, including bytes beyond the declared VAG payload.</summary>
    [Fact]
    public async Task ShortForwardReadsStageExactOriginalBytesAndCloseBeforeReturning()
    {
        var bytes = CreateVag(131088, tailLength: 19);
        using var input = new VagTestStream(bytes);
        var source = new VagTestSource(input);
        await using var prepared = await VagPlaybackPreparation.TryPrepareAsync(source, "voices/duplicate.vag",
            bytes.LongLength, TestContext.Current.CancellationToken);

        Assert.NotNull(prepared);
        Assert.Equal(1, source.OpenCount);
        Assert.True(input.IsDisposed);
        Assert.Equal(bytes.Length, input.BytesRead);
        Assert.True(input.PrefixReadCount > 1);
        Assert.InRange(input.MaximumPrefixRequest, 1, 48);
        Assert.InRange(input.MaximumRequest, 1, 65536);
        Assert.Equal(1, input.EofReads);
        Assert.Equal(".vag", Path.GetExtension(prepared.FilePath));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(prepared.FilePath, TestContext.Current.CancellationToken));

        var secondBytes = CreateVag(16);
        using var secondInput = new VagTestStream(secondBytes);
        await using var second = await VagPlaybackPreparation.TryPrepareAsync(new VagTestSource(secondInput),
            "duplicate.vag", secondBytes.LongLength, TestContext.Current.CancellationToken);
        Assert.NotNull(second);
        Assert.NotEqual(prepared.FilePath, second.FilePath);
        await prepared.DisposeAsync();
        Assert.False(File.Exists(prepared.FilePath));
        Assert.True(File.Exists(second.FilePath));
    }

    /// <summary>Admitted content uses a private VAG suffix even when the original filename has an arbitrary or absent extension.</summary>
    /// <param name="originalFileName">The original source name retained independently of private staging format detection.</param>
    [Theory]
    [InlineData("voice.vag_variant")]
    [InlineData("voice")]
    public async Task OriginalFilenameDoesNotRestrictEligiblePrivateVagStaging(string originalFileName)
    {
        var bytes = CreateVag(16);
        using var input = new VagTestStream(bytes);

        await using var prepared = await VagPlaybackPreparation.TryPrepareAsync(new VagTestSource(input),
            originalFileName, bytes.LongLength, TestContext.Current.CancellationToken);

        Assert.NotNull(prepared);
        Assert.Equal(".vag", Path.GetExtension(prepared.FilePath));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(prepared.FilePath, TestContext.Current.CancellationToken));
        Assert.True(input.IsDisposed);
    }

    /// <summary>Unsupported formats and sub-block payloads decline only after closing their single bounded probe cursor.</summary>
    /// <param name="kind">An independently unsupported encoded shape.</param>
    [Theory]
    [InlineData("raw")]
    [InlineData("kvag")]
    [InlineData("undersized")]
    public async Task UnsupportedInputDeclinesAfterCleanBoundedRetirement(string kind)
    {
        var bytes = kind == "undersized" ? CreateVag(15) : CreatePattern(96);
        if (kind == "kvag")
        {
            "KVAG"u8.CopyTo(bytes);
        }
        using var input = new VagTestStream(bytes);
        var source = new VagTestSource(input);

        var prepared = await VagPlaybackPreparation.TryPrepareAsync(source, "unsupported.vag", bytes.LongLength,
            TestContext.Current.CancellationToken);

        Assert.Null(prepared);
        Assert.Equal(1, source.OpenCount);
        Assert.True(input.IsDisposed);
        Assert.Equal(48, input.BytesRead);
        Assert.InRange(input.MaximumRequest, 1, 48);
        Assert.Equal(0, input.EofReads);
    }

    /// <summary>A recognized header declaring bytes beyond the retained extent fails instead of falling back as unsupported.</summary>
    [Fact]
    public async Task RecognizedTruncatedExtentThrowsAndRetiresTheProbe()
    {
        var bytes = CreateVag(16);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(12, 4), 32);
        using var input = new VagTestStream(bytes);
        var source = new VagTestSource(input);

        var failure = await Assert.ThrowsAsync<InvalidDataException>(() => VagPlaybackPreparation.TryPrepareAsync(
            source, "truncated.vag", bytes.LongLength, TestContext.Current.CancellationToken));

        Assert.Equal(1, source.OpenCount);
        Assert.True(input.IsDisposed);
        Assert.Equal(48, input.BytesRead);
        Assert.False(failure.Data.Contains(AudioPlaybackPreparation.RetirementDataKey));
    }

    /// <summary>Exact encoded length and EOF remain required even when the declared audio payload has already ended.</summary>
    /// <param name="lengthDelta">A retained encoded length one byte shorter or longer than the original stream.</param>
    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public async Task EncodedTailLengthMismatchNeverTransfersPartialOutput(int lengthDelta)
    {
        var bytes = CreateVag(16, tailLength: 65);
        using var input = new VagTestStream(bytes);
        var source = new VagTestSource(input);

        var failure = await Record.ExceptionAsync(() => VagPlaybackPreparation.TryPrepareAsync(source,
            "tail.vag", bytes.LongLength + lengthDelta, TestContext.Current.CancellationToken));

        Assert.NotNull(failure);
        if (lengthDelta < 0)
        {
            Assert.IsType<InvalidDataException>(failure);
        }
        else
        {
            Assert.IsType<EndOfStreamException>(failure);
        }
        Assert.Equal(1, source.OpenCount);
        Assert.True(input.IsDisposed);
        Assert.False(failure.Data.Contains(AudioPlaybackPreparation.RetirementDataKey));
    }

    /// <summary>A canceled request never opens its original source.</summary>
    [Fact]
    public async Task PreCanceledRequestDoesNotAcquireACursor()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        using var input = new VagTestStream(CreateVag(16));
        var source = new VagTestSource(input);

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => VagPlaybackPreparation.TryPrepareAsync(
            source, "obsolete.vag", 64, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(0, source.OpenCount);
        Assert.False(input.IsDisposed);
        Assert.Equal(0, input.BytesRead);
    }

    /// <summary>Cancellation raised after admission and a body read retires the cursor without adopting a file.</summary>
    [Fact]
    public async Task CancellationDuringBodyStagingRetiresTheOriginalCursor()
    {
        var bytes = CreateVag(65568);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var input = new VagTestStream(bytes);
        input.AfterRead = () =>
        {
            if (input.BytesRead > 48)
            {
                cancellation.Cancel();
            }
        };
        var source = new VagTestSource(input);

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => VagPlaybackPreparation.TryPrepareAsync(
            source, "obsolete.vag", bytes.LongLength, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(1, source.OpenCount);
        Assert.InRange(input.BytesRead, 49, 48 + 8191);
        Assert.True(input.IsDisposed);
        Assert.False(failure.Data.Contains(AudioPlaybackPreparation.RetirementDataKey));
    }

    /// <summary>A failure reading the original tail remains primary when source cleanup also fails.</summary>
    [Fact]
    public async Task OriginalTailReadFailureRemainsPrimaryWhenCursorCleanupFails()
    {
        var bytes = CreateVag(16, tailLength: 33);
        var primary = new IOException("Original encoded tail read failed.");
        using var input = new VagTestStream(bytes)
        {
            ReadFailure = primary,
            FailureOffset = 64,
            DisposeFailures = 1
        };

        var failure = await Assert.ThrowsAsync<IOException>(() => VagPlaybackPreparation.TryPrepareAsync(
            new VagTestSource(input), "tail.vag", bytes.LongLength, TestContext.Current.CancellationToken));

        Assert.Same(primary, failure);
        Assert.IsType<IOException>(failure.Data[AudioPlaybackPreparation.CleanupFailureDataKey]);
        Assert.False(input.IsDisposed);
        var retirement = Assert.IsAssignableFrom<IAsyncDisposable>(failure.Data[AudioPlaybackPreparation.RetirementDataKey]);
        await retirement.DisposeAsync();
        Assert.True(input.IsDisposed);
    }

    /// <summary>A completed file remains reachable behind failed cursor retirement and protects the dependent source lease.</summary>
    [Fact]
    public async Task FailedEligibleRetirementRetainsFileAndLeaseUntilExplicitRetry()
    {
        var bytes = CreateVag(16, tailLength: 17);
        using var input = new VagTestStream(bytes) { DisposeFailures = 2 };

        var failure = await Assert.ThrowsAsync<IOException>(() => VagPlaybackPreparation.TryPrepareAsync(
            new VagTestSource(input), "retained.vag", bytes.LongLength, TestContext.Current.CancellationToken));

        var retirement = Assert.IsAssignableFrom<IAsyncDisposable>(failure.Data[AudioPlaybackPreparation.RetirementDataKey]);
        var path = Assert.IsType<string>(failure.Data[AudioPlaybackPreparation.PreparedFilePathDataKey]);
        using var sourceLease = new AudioPlaybackTestStream(0);
        await using var owner = new MediaInputOwner(retirement, sourceLease);
        Assert.Equal(1, input.DisposeAttempts);
        Assert.True(File.Exists(path));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<IOException>(async () => await owner.DisposeAsync());
        Assert.True(File.Exists(path));
        Assert.False(sourceLease.IsDisposed);
        await owner.DisposeAsync();
        Assert.True(input.IsDisposed);
        Assert.True(sourceLease.IsDisposed);
        Assert.False(File.Exists(path));
    }

    /// <summary>Unsupported content cannot hide a failed close behind a null result or fabricate a prepared-file receipt.</summary>
    [Fact]
    public async Task FailedUnsupportedRetirementPropagatesAndCanBeRetried()
    {
        var bytes = CreatePattern(96);
        using var input = new VagTestStream(bytes) { DisposeFailures = 1 };

        var failure = await Assert.ThrowsAsync<IOException>(() => VagPlaybackPreparation.TryPrepareAsync(
            new VagTestSource(input), "raw.vag", bytes.LongLength, TestContext.Current.CancellationToken));

        Assert.Equal(1, input.DisposeAttempts);
        Assert.False(input.IsDisposed);
        Assert.False(failure.Data.Contains(AudioPlaybackPreparation.PreparedFilePathDataKey));
        var retirement = Assert.IsAssignableFrom<IAsyncDisposable>(failure.Data[AudioPlaybackPreparation.RetirementDataKey]);
        await retirement.DisposeAsync();
        Assert.True(input.IsDisposed);
        Assert.Equal(2, input.DisposeAttempts);
    }

    /// <summary>The conservative PCM array limit declines a huge declaration using only its literal header.</summary>
    [Fact]
    public async Task ConservativePcmLimitDeclinesWithoutReadingOrAllocatingDeclaredBody()
    {
        const int declaredPayload = 1000000000;
        var header = CreateHeader(declaredPayload);
        using var input = new VagTestStream(header);
        var source = new VagTestSource(input);

        var prepared = await VagPlaybackPreparation.TryPrepareAsync(source, "oversized.vag", 48L + declaredPayload,
            TestContext.Current.CancellationToken);

        Assert.Null(prepared);
        Assert.Equal(1, source.OpenCount);
        Assert.Equal(48, input.BytesRead);
        Assert.InRange(input.MaximumRequest, 1, 48);
        Assert.True(input.IsDisposed);
    }

    /// <summary>Creates independent encoded bytes with a literal header and deterministic original payload and tail.</summary>
    /// <param name="dataSize">The declared VAG payload length, including deliberately unsupported short payloads.</param>
    /// <param name="tailLength">Extra original bytes whose retention is independent of codec payload length.</param>
    /// <returns>A complete synthetic VAG-shaped encoded extent.</returns>
    private static byte[] CreateVag(int dataSize, int tailLength = 0)
    {
        var bytes = CreatePattern(48 + dataSize + tailLength);
        CreateHeader(dataSize).CopyTo(bytes, 0);
        return bytes;
    }

    /// <summary>Builds a literal standard VAGp header using the original decoder's documented big-endian fields.</summary>
    /// <param name="dataSize">The original encoded payload length at offset twelve.</param>
    /// <returns>Exactly forty-eight bytes, without allocating the declared payload.</returns>
    private static byte[] CreateHeader(int dataSize)
    {
        var header = new byte[48];
        "VAGp"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(12, 4), dataSize);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(16, 4), 22050);
        "literal-source"u8.CopyTo(header.AsSpan(32));
        return header;
    }

    /// <summary>Creates a deterministic byte oracle independently of the preparation implementation.</summary>
    /// <param name="length">The bounded fixture extent.</param>
    /// <returns>Fresh mutable original bytes, never generated by a codec or staging helper.</returns>
    private static byte[] CreatePattern(int length)
    {
        return Enumerable.Range(0, length).Select(static index => (byte)((index * 17 + 3) % 251)).ToArray();
    }

    /// <summary>Exposes one observed cursor and refuses any whole-payload source compatibility read.</summary>
    /// <param name="stream">The independently observed synthetic encoded cursor.</param>
    private sealed class VagTestSource(Stream stream) : AssetSource
    {
        /// <summary>Counts original cursor acquisitions by the preparation request.</summary>
        internal int OpenCount { get; private set; }

        /// <inheritdoc />
        public override string DisplayName => "test-archive::original.vag";

        /// <inheritdoc />
        public override string EntryName => "original.vag";

        /// <summary>Fails if preparation attempts to materialize the source through its compatibility API.</summary>
        public override byte[] ReadBytes() => throw new InvalidOperationException("Whole-payload reads are forbidden.");

        /// <summary>Returns only the exact observed cursor, checking cancellation before acquisition.</summary>
        /// <param name="cancellationToken">The owning playback request token.</param>
        /// <returns>The original forward-only test cursor.</returns>
        public override Stream OpenRead(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            OpenCount++;
            return stream;
        }

        /// <summary>The encoded test asset has no companion inputs.</summary>
        public override bool CompanionExists(string nameWithExtension) => false;

        /// <summary>No companion payload is available by exact name.</summary>
        public override byte[]? TryReadCompanion(string nameWithExtension) => null;

        /// <summary>No companion payload is available through extension lookup.</summary>
        public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
            IReadOnlyList<string>? subdirs = null) => null;
    }

    /// <summary>Observes short forward reads and deterministic read, cancellation and retryable retirement boundaries.</summary>
    /// <param name="bytes">Literal original encoded bytes retained by the fixture.</param>
    private sealed class VagTestStream(byte[] bytes) : Stream
    {
        private int _position;

        /// <summary>The number of original encoded bytes consumed by this cursor.</summary>
        internal int BytesRead => _position;

        /// <summary>The largest destination requested across all original reads.</summary>
        internal int MaximumRequest { get; private set; }

        /// <summary>The largest destination requested before the complete header was consumed.</summary>
        internal int MaximumPrefixRequest { get; private set; }

        /// <summary>Counts the short reads used to consume the bounded header.</summary>
        internal int PrefixReadCount { get; private set; }

        /// <summary>Counts nonempty read requests that observe exact original EOF.</summary>
        internal int EofReads { get; private set; }

        /// <summary>Counts explicit retirement attempts before successful cursor release.</summary>
        internal int DisposeAttempts { get; private set; }

        /// <summary>The remaining synthetic failures to raise before cursor retirement succeeds.</summary>
        internal int DisposeFailures { get; set; }

        /// <summary>Whether the original cursor completed retirement successfully.</summary>
        internal bool IsDisposed { get; private set; }

        /// <summary>The original I/O failure raised when a read reaches the configured offset.</summary>
        internal IOException? ReadFailure { get; init; }

        /// <summary>The first encoded offset at which the configured read failure is raised.</summary>
        internal int FailureOffset { get; init; } = int.MaxValue;

        /// <summary>An observation invoked after each original read, used for deterministic request cancellation.</summary>
        internal Action? AfterRead { get; set; }

        /// <inheritdoc />
        public override bool CanRead => !IsDisposed;

        /// <inheritdoc />
        public override bool CanSeek => false;

        /// <inheritdoc />
        public override bool CanWrite => false;

        /// <inheritdoc />
        public override long Length => throw new NotSupportedException();

        /// <inheritdoc />
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        /// <summary>Returns at most three prefix bytes or one bounded body window from the same original cursor.</summary>
        /// <param name="buffer">The destination borrowed for this read.</param>
        /// <returns>A short original read, or zero at exact EOF.</returns>
        public override int Read(Span<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            MaximumRequest = Math.Max(MaximumRequest, buffer.Length);
            var prefix = _position < 48;
            if (prefix)
            {
                PrefixReadCount++;
                MaximumPrefixRequest = Math.Max(MaximumPrefixRequest, buffer.Length);
            }
            if (ReadFailure is not null && _position >= FailureOffset)
            {
                throw ReadFailure;
            }
            var count = Math.Min(Math.Min(buffer.Length, prefix ? 3 : 8191), bytes.Length - _position);
            if (ReadFailure is not null)
            {
                count = Math.Min(count, FailureOffset - _position);
            }
            bytes.AsSpan(_position, count).CopyTo(buffer);
            _position += count;
            if (count == 0 && !buffer.IsEmpty)
            {
                EofReads++;
            }
            AfterRead?.Invoke();
            return count;
        }

        /// <summary>Routes array reads through the same observed forward cursor.</summary>
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        /// <summary>Checks the caller token before each observed asynchronous read.</summary>
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(Read(buffer.Span));
        }

        /// <summary>Retains a failed cursor until its disposal owner makes an explicit later attempt.</summary>
        /// <param name="disposing">Whether explicit retirement was requested.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing && !IsDisposed)
            {
                DisposeAttempts++;
                if (DisposeFailures > 0)
                {
                    DisposeFailures--;
                    throw new IOException("Observed VAG cursor retirement failed.");
                }
                IsDisposed = true;
            }
            base.Dispose(disposing);
        }

        /// <summary>The fixture never accepts output writes.</summary>
        public override void Flush() => throw new NotSupportedException();

        /// <summary>Rejects seeking so admission and staging must share forward reads.</summary>
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        /// <summary>The original encoded source is immutable to consumers.</summary>
        public override void SetLength(long value) => throw new NotSupportedException();

        /// <summary>The original encoded source is not a staging destination.</summary>
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
    /// <summary>Declared failed Shared storage gates the original encoded cursor and source for IO and requested cancellation.</summary>
    /// <param name="cancel">Whether the exact original read failure is requested-token cancellation.</param>
    /// <returns>Completion after storage, failed cursor retry and original source retire in that order.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeclaredPreparedFailureRetainsCursorAndSourceUntilExplicitRetry(bool cancel)
    {
        var token = TestContext.Current.CancellationToken;
        await using var storage = await PreparedPlaybackRetirementFixture.CreateAsync(token);
        using var requested = CancellationTokenSource.CreateLinkedTokenSource(token);
        Exception primary = cancel ? new OperationCanceledException("The original encoded read was canceled.", requested.Token)
            : new IOException("The original encoded read failed.");
        storage.Attach(primary);
        Task? cancellation = null;
        var bytes = CreateVag(16, tailLength: 17);
        using var input = new VagTestStream(bytes) { DisposeFailures = 1 };
        input.AfterRead = () =>
        {
            if (input.BytesRead <= 48)
            {
                return;
            }
            if (cancel)
            {
                cancellation = requested.CancelAsync();
            }
            throw primary;
        };
        using var source = new WavePassThroughTestSource("original.vag", () => input);
        var actual = await Record.ExceptionAsync(() => VagPlaybackPreparation.TryPrepareAsync(source, "original.vag", bytes.LongLength, requested.Token));
        if (cancellation is not null)
        {
            await cancellation;
        }
        Assert.Same(primary, actual);
        if (cancel)
        {
            Assert.Equal(requested.Token, Assert.IsType<OperationCanceledException>(actual).CancellationToken);
            Assert.True(requested.IsCancellationRequested);
        }
        Assert.Same(storage.Failure, actual!.Data[PreparedMediaFile.CleanupFailureDataKey]);
        Assert.False(actual.Data.Contains(AudioPlaybackPreparation.CleanupFailureDataKey));
        Assert.False(actual.Data.Contains(AudioPlaybackPreparation.PreparedFilePathDataKey));
        Assert.Equal(0, input.DisposeAttempts);
        Assert.False(input.IsDisposed);
        Assert.False(source.Disposed);
        var retirement = Assert.IsAssignableFrom<IAsyncDisposable>(actual.Data[AudioPlaybackPreparation.RetirementDataKey]);
        await using var owner = new MediaInputOwner(retirement, new ExploreArchiveOwner(source));
        Assert.IsAssignableFrom<IOException>(await Record.ExceptionAsync(() => PreparedPlaybackRetirementFixture.RetireOnceAsync(owner)));
        Assert.Equal(0, input.DisposeAttempts);
        Assert.True(File.Exists(storage.ChildPath));
        Assert.False(source.Disposed);
        storage.Unblock();
        Assert.IsType<IOException>(await Record.ExceptionAsync(() => PreparedPlaybackRetirementFixture.RetireOnceAsync(owner)));
        Assert.False(Directory.Exists(storage.DirectoryPath));
        Assert.Equal(1, input.DisposeAttempts);
        Assert.False(source.Disposed);
        await owner.DisposeAsync();
        Assert.True(input.IsDisposed);
        Assert.Equal(2, input.DisposeAttempts);
        Assert.True(source.Disposed);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        await owner.DisposeAsync();
        Assert.Equal(2, input.DisposeAttempts);
        Assert.Same(primary, actual);
    }

}
