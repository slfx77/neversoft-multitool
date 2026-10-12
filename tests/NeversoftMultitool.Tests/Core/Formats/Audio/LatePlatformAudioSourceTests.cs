using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Qualifies strict late-platform metadata against bounded real cursor behavior and independent layout expectations.</summary>
public sealed class LatePlatformAudioSourceTests
{
    private const int Units = 512;
    private const int MpegFrameLength = 417;
    private const int PrefixLength = 13;

    /// <summary>Reads only metadata ranges while normalizing the original cursor's nonzero asset start.</summary>
    /// <param name="kind">Raw MPEG, FSB MPEG, FSB IMA or XMA1 fixture selection.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void SeekableMetadataSkipsBodiesAndPreservesOriginalExtent(int kind)
    {
        var data = BuildValid(kind);
        var original = data.ToArray();
        byte[] prefixed = [.. new byte[PrefixLength], .. data];
        using var cursor = new LatePlatformAudioTestStream(prefixed, allowRead: (offset, count) =>
            IsMetadataRange(kind, data.Length, offset - PrefixLength, count), initialPosition: PrefixLength);
        using var source = new LatePlatformAudioTestSource(FileName(kind), () => cursor);

        var actual = LatePlatformAudio.ProbeSource(source, TestContext.Current.CancellationToken);

        Assert.Equal(Expected(kind), actual);
        Assert.Equal(original, data);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeAttempts);
        Assert.InRange(cursor.BytesRead, 1L, data.Length / 4L);
        Assert.InRange(cursor.MaximumRequestedBytes, 1, 88);
        Assert.Equal(kind switch { 0 => "PS3 MP3", 1 or 2 => "PS3 FSB3", _ => "XMA1" },
            LatePlatformAudio.GetFormatDisplay(actual));
    }

    /// <summary>Prepares unknown-length input through one bounded snapshot and retires only its owned cursor.</summary>
    /// <param name="kind">Raw MPEG, FSB MPEG, FSB IMA or XMA1 fixture selection.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void ForwardOnlyMetadataUsesBoundedSnapshotWithoutSourceMaterialization(int kind)
    {
        var data = BuildValid(kind);
        using var cursor = new LatePlatformAudioTestStream(data, seekable: false);
        using var source = new LatePlatformAudioTestSource(FileName(kind), () => cursor);

        var actual = LatePlatformAudio.ProbeSource(source, TestContext.Current.CancellationToken);

        Assert.Equal(Expected(kind), actual);
        Assert.Equal(data.Length, cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequestedBytes, 1, 64 * 1024);
        Assert.Equal(0, cursor.MetadataReads);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeAttempts);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Rejects malformed layout fields through source, path and byte APIs without relaxing strict codec admission.</summary>
    /// <param name="forwardOnly">Whether source preparation must use a bounded snapshot.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MalformedLayoutsRemainRejectedAcrossOriginalAndSourceRoutes(bool forwardOnly)
    {
        using var directory = new CompressedAudioCancellationDirectory();
        var token = TestContext.Current.CancellationToken;
        foreach (var name in MalformedCases())
        {
            var (fileName, data) = BuildMalformed(name);
            using var cursor = new LatePlatformAudioTestStream(data, seekable: !forwardOnly);
            using var source = new LatePlatformAudioTestSource(fileName, () => cursor);
            var path = Path.Combine(directory.Path, fileName);
            File.WriteAllBytes(path, data);

            Assert.True(LatePlatformAudio.Probe(fileName, data, token) is null, name + " byte route");
            Assert.True(LatePlatformAudio.Probe(path, token) is null, name + " path route");
            Assert.True(LatePlatformAudio.ProbeSource(source, token) is null, name + " source route");
            Assert.True(cursor.Closed);
            Assert.Equal(0, source.Reads);
            Assert.False(source.Disposed);
        }
        Assert.Equal("Unknown", LatePlatformAudio.GetFormatDisplay(null));
    }

    /// <summary>Path-backed probing retains independently known fields through the new bounded file cursor.</summary>
    /// <param name="kind">Raw MPEG, FSB MPEG, FSB IMA or XMA1 fixture selection.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void PathMetadataPreservesFieldsAndOrdinaryMissingFilePolicy(int kind)
    {
        using var directory = new CompressedAudioCancellationDirectory();
        var path = Path.Combine(directory.Path, FileName(kind));
        File.WriteAllBytes(path, BuildValid(kind));
        Assert.Equal(Expected(kind), LatePlatformAudio.Probe(path, TestContext.Current.CancellationToken));
        File.Delete(path);
        Assert.Null(LatePlatformAudio.Probe(path, TestContext.Current.CancellationToken));
    }

    /// <summary>A pre-canceled probe neither opens the source nor substitutes a different cancellation token.</summary>
    /// <returns>Completion after the explicit cancellation and zero-access assertions.</returns>
    [Fact]
    public async Task PreCancellationHasNoSourceAccess()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        using var source = new LatePlatformAudioTestSource("cancel.wav.ps3", () =>
            throw new IOException("Canceled probing must not open a cursor."));

        var actual = Assert.Throws<OperationCanceledException>(() => LatePlatformAudio.ProbeSource(source, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Cancellation during direct metadata or forward preparation preserves the original token and closes the cursor.</summary>
    /// <param name="forwardOnly">Whether cancellation occurs inside snapshot preparation.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadCancellationPreservesTokenAndCursorOwnership(bool forwardOnly)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var cursor = new LatePlatformAudioTestStream(BuildValid(0), seekable: !forwardOnly)
        {
            AfterRead = cancellation.Cancel
        };
        using var source = new LatePlatformAudioTestSource("cancel.wav.ps3", () => cursor);

        var actual = Assert.Throws<OperationCanceledException>(() => LatePlatformAudio.ProbeSource(source, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.True(cursor.Closed);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Actual source failures remain primary over independent failed cursor retirement and retain the same retry owner.</summary>
    /// <returns>Completion after explicit retirement of the failed cursor.</returns>
    [Fact]
    public async Task ReadFailureRetainsOriginalIdentityAndRetryableCleanup()
    {
        var readFailure = new IOException("Original late-platform source failure.");
        var closeFailure = new IOException("Independent late-platform cursor failure.");
        using var cursor = new LatePlatformAudioTestStream(BuildValid(0))
        {
            ReadFailure = readFailure, CloseFailure = closeFailure, CloseFailuresRemaining = 1
        };
        using var source = new LatePlatformAudioTestSource("failure.wav.ps3", () => cursor);

        var actual = Assert.Throws<IOException>(() => LatePlatformAudio.ProbeSource(source, TestContext.Current.CancellationToken));

        Assert.Same(readFailure, actual);
        Assert.Same(closeFailure, actual.Data["AudioSourceInput.InputCleanupFailure"]);
        Assert.False(cursor.Closed);
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        Assert.Same(retirement, AudioSourceInput.GetRetirement(actual));
        await retirement.DisposeAsync().AsTask();
        Assert.True(cursor.Closed);
        Assert.Equal(2, cursor.DisposeAttempts);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Completed metadata with failed cleanup stays retained ahead of the borrowed source lease across retries.</summary>
    /// <returns>Completion after controlled failure and successful ordered retirement.</returns>
    [Fact]
    public async Task CompletedMetadataRetiresCursorBeforeSourceLease()
    {
        var order = new List<string>();
        var cleanup = new IOException("Late-platform cursor is still busy.");
        using var cursor = new LatePlatformAudioTestStream(BuildValid(3))
        {
            CloseFailure = cleanup, CloseFailuresRemaining = 2, BeforeClose = () => order.Add("cursor")
        };
        using var source = new LatePlatformAudioTestSource("retained.wav.xen", () => cursor);
        var lease = new AssetInputRetirementFixture("lease", order);

        var actual = Assert.Throws<IOException>(() => LatePlatformAudio.ProbeSource(source, TestContext.Current.CancellationToken));

        Assert.Same(cleanup, actual);
        Assert.Equal(Expected(3), Assert.IsType<LatePlatformAudioProbeResult>(actual.Data["AudioSourceInput.OperationResult"]));
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        var owner = new MediaInputOwner(retirement, new ExploreArchiveOwner(lease));
        Assert.Same(cleanup, await Assert.ThrowsAsync<IOException>(() => RetireAttemptAsync(owner)));
        Assert.False(cursor.Closed);
        Assert.Equal(0, lease.Attempts);
        await RetireAttemptAsync(owner);
        Assert.True(cursor.Closed);
        Assert.Equal(3, cursor.DisposeAttempts);
        Assert.Equal(1, lease.Attempts);
        Assert.Equal(["cursor", "cursor", "cursor", "lease"], order);
        Assert.False(source.Disposed);
    }

    /// <summary>Awaits one fresh ordered retirement attempt without reusing a consumed ValueTask.</summary>
    /// <param name="owner">The retained cursor-before-source-lease owner whose failed prerequisites are retried.</param>
    /// <returns>Completion after the original attempt settles, preserving its failure identity.</returns>
    private static async Task RetireAttemptAsync(MediaInputOwner owner)
    {
        await owner.DisposeAsync();
    }

    /// <summary>Opening failures preserve their exact identity instead of turning source-backed metadata into unknown content.</summary>
    [Fact]
    public void OpeningFailurePreservesOriginalException()
    {
        var failure = new IOException("Original occurrence could not open.");
        using var source = new LatePlatformAudioTestSource("missing.wav.ps3", () => throw failure);

        var actual = Assert.Throws<IOException>(() => LatePlatformAudio.ProbeSource(source, TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>The existing signed input-size ceiling remains explicit without allocating an oversized payload.</summary>
    [Fact]
    public void OversizedMetadataExtentFailsBeforeReadingPayload()
    {
        using var cursor = new LatePlatformAudioTestStream([]) { DeclaredLength = (long)int.MaxValue + 1 };
        using var source = new LatePlatformAudioTestSource("oversized.wav.ps3", () => cursor);

        Assert.Null(LatePlatformAudio.ProbeSource(source, TestContext.Current.CancellationToken));
        Assert.Equal(0, cursor.BytesRead);
        Assert.True(cursor.Closed);
        Assert.Equal(0, source.Reads);
    }

    /// <summary>Builds one sufficiently large synthetic layout without requiring external corpora.</summary>
    /// <param name="kind">The four supported strict layouts.</param>
    /// <returns>Complete valid bytes.</returns>
    private static byte[] BuildValid(int kind) => kind switch
    {
        0 => LatePlatformAudioTests.BuildMp3(Units),
        1 => LatePlatformAudioTests.BuildPs3FsbMp3(Units),
        2 => LatePlatformAudioTests.BuildPs3FsbIma(Units, 2),
        _ => LatePlatformAudioTests.BuildXma(packetCount: Units)
    };

    /// <summary>Provides independent known metadata rather than comparing two paths through the same implementation.</summary>
    /// <param name="kind">The fixture's authored layout.</param>
    /// <returns>The independently calculated result, including truthful unknown XMA1 duration.</returns>
    private static LatePlatformAudioProbeResult Expected(int kind) => kind switch
    {
        0 => new(LatePlatformAudioKind.Ps3MpegLayer3, 44_100, 1, Units * 1152d / 44_100, Units, Units * 1152L, null, "MPEG Layer III"),
        1 => new(LatePlatformAudioKind.Ps3Fsb3, 44_100, 1, Units * 1152d / 44_100, Units, Units * 1152L, null, "MPEG Layer III"),
        2 => new(LatePlatformAudioKind.Ps3Fsb3, 48_000, 2, Units * 64d / 48_000, Units, Units * 64L, null, "IMA ADPCM"),
        _ => new(LatePlatformAudioKind.Xbox360Xma1, 48_000, 2, null, Units, null, 0, "XMA1")
    };

    /// <summary>Provides the original compound filename used by strict admission.</summary>
    /// <param name="kind">The fixture layout.</param>
    /// <returns>A platform-qualified filename.</returns>
    private static string FileName(int kind) => kind == 3 ? "effect.wav.xen" : "voice.wav.ps3";

    /// <summary>Admits only independently specified header, codec-state and seek-table bytes.</summary>
    /// <param name="kind">The fixture layout.</param>
    /// <param name="length">The complete fixture extent.</param>
    /// <param name="offset">The asset-relative requested position.</param>
    /// <param name="count">The full requested span before deliberately short source reads.</param>
    /// <returns>Whether the complete range contains only metadata or permitted FSB alignment bytes.</returns>
    private static bool IsMetadataRange(int kind, int length, long offset, int count)
    {
        if (offset < 0 || offset > length || count > length - offset)
        {
            return false;
        }
        var headerLength = kind switch { 0 => 0, 1 => 112, 2 => 104, _ => 60 };
        if (offset < headerLength)
        {
            return count <= headerLength - offset;
        }
        if (kind == 3 && offset >= 60 + Units * 2048)
        {
            return true;
        }
        if (kind == 1 && offset >= 112 + Units * MpegFrameLength)
        {
            return true;
        }
        var unitLength = kind switch { 0 or 1 => MpegFrameLength, 2 => 72, _ => 2048 };
        var withinUnit = (offset - headerLength) % unitLength;
        var stateLength = kind == 2 ? 8 : 4;
        return withinUnit < stateLength && count <= stateLength - withinUnit;
    }

    /// <summary>Lists structural, codec and timeline mutations whose rejection is required independently.</summary>
    /// <returns>The bounded synthetic malformed cases.</returns>
    private static string[] MalformedCases() =>
    [
        "mpeg-tag", "mpeg-short", "mpeg-tail", "mpeg-layout", "mpeg-reserved", "mpeg-truncated",
        "fsb-version", "fsb-count", "fsb-size", "fsb-name", "fsb-mode", "fsb-extension", "fsb-rate",
        "fsb-padding", "fsb-ima-state", "fsb-ima-reserved", "fsb-loop",
        "xma-tag", "xma-size", "xma-packet", "xma-seek-unit", "xma-seek-order", "xma-truncated"
    ];

    /// <summary>Mutates exactly one independently specified strict condition in an otherwise supported layout.</summary>
    /// <param name="name">The required malformed condition.</param>
    /// <returns>The matching compound filename and mutated bytes.</returns>
    private static (string FileName, byte[] Data) BuildMalformed(string name)
    {
        var xma = name.StartsWith("xma", StringComparison.Ordinal);
        byte[] data;
        if (xma)
        {
            data = LatePlatformAudioTests.BuildXma(packetCount: 3);
        }
        else if (name.StartsWith("fsb-ima", StringComparison.Ordinal))
        {
            data = LatePlatformAudioTests.BuildPs3FsbIma();
        }
        else if (name.StartsWith("fsb", StringComparison.Ordinal))
        {
            data = LatePlatformAudioTests.BuildPs3FsbMp3();
        }
        else
        {
            data = LatePlatformAudioTests.BuildMp3();
        }
        switch (name)
        {
            case "mpeg-tag": data = [.. "ID3\0\0\0\0\0\0\0"u8, .. data]; break;
            case "mpeg-short": data = data[..(2 * MpegFrameLength)]; break;
            case "mpeg-tail": data = [.. data, 0]; break;
            case "mpeg-layout": data[MpegFrameLength + 3] &= 0x3f; break;
            case "mpeg-reserved": data[1] = (byte)((data[1] & 0xe7) | 0x08); break;
            case "mpeg-truncated": data = data[..^1]; break;
            case "fsb-version": data[16] = 2; break;
            case "fsb-count": data[4] = 2; break;
            case "fsb-size": data[12]++; break;
            case "fsb-name": data[26] = 1; break;
            case "fsb-mode": data[24 + 48] = 0; break;
            case "fsb-extension": data[24 + 80] = 1; break;
            case "fsb-rate": BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(24 + 52), 48_000); break;
            case "fsb-padding": data[^1] = 1; break;
            case "fsb-ima-state": data[104 + 2] = 89; break;
            case "fsb-ima-reserved": data[104 + 3] = 1; break;
            case "fsb-loop": BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(24 + 44), 3456); break;
            case "xma-tag": data[20] = 1; break;
            case "xma-size": BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(56), 2049); break;
            case "xma-packet": data[60 + 2048 + 3] = 1; break;
            case "xma-seek-unit": BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(60 + 3 * 2048 + 20), 513); break;
            case "xma-seek-order": BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(60 + 3 * 2048 + 24), 0); break;
            case "xma-truncated": data = data[..^1]; break;
        }
        return (xma ? "effect.wav.xen" : "voice.wav.ps3", data);
    }
}
