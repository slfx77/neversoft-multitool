using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Vid1;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Checks bounded hashing and snapshot correspondence without allocating large source payloads.</summary>
public sealed class Vid1PosterContentHashTests
{
    /// <summary>Checks short reads copy exactly the hashed bytes and both borrowed streams remain usable.</summary>
    [Fact]
    public async Task ShortReadsProduceExactDigestAndRewoundSnapshot()
    {
        var data = new byte[Vid1PosterContentHash.BufferBytes + 19];
        for (var index = 0; index < data.Length; index++) data[index] = (byte)index;
        using var input = new Vid1PosterTestStream(data) { MaximumRead = 101 };
        using var snapshot = new MemoryStream();

        var digest = await Vid1PosterContentHash.ReadAsync(input, snapshot, TestContext.Current.CancellationToken);

        Assert.Equal(SHA256.HashData(data), digest);
        Assert.Equal(data, snapshot.ToArray());
        Assert.Equal(0, input.Position);
        Assert.Equal(0, snapshot.Position);
        Assert.False(input.WasDisposed);
        Assert.True(snapshot.CanRead);
    }

    /// <summary>Checks cancellation triggered by a source read is observed before snapshot copying or success.</summary>
    [Fact]
    public async Task CancellationAfterReadDoesNotPublishDigestOrCopy()
    {
        using var cancellation = new CancellationTokenSource();
        using var input = new Vid1PosterTestStream(new byte[1024]) { BeforeRead = cancellation.Cancel };
        using var snapshot = new MemoryStream();

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Vid1PosterContentHash.ReadAsync(input, snapshot, cancellation.Token).AsTask());

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(0, snapshot.Length);
        Assert.False(input.WasDisposed);
    }

    /// <summary>Checks oversize portable snapshots are declined before the first payload read or write.</summary>
    [Fact]
    public async Task SnapshotBoundRejectsBeforeReadingSparseTail()
    {
        using var input = new Vid1PosterTestStream([], Vid1PosterContentHash.MaximumSnapshotBytes + 1) { ReadLimit = 0 };
        using var snapshot = new MemoryStream();

        await Assert.ThrowsAsync<NotSupportedException>(() =>
            Vid1PosterContentHash.ReadAsync(input, snapshot, TestContext.Current.CancellationToken).AsTask());

        Assert.Equal(0, input.BytesRead);
        Assert.Equal(0, snapshot.Length);
    }

    /// <summary>Checks truncated source bytes fail instead of creating a hash for an incomplete advertised payload.</summary>
    [Fact]
    public async Task PrematureEofDoesNotReturnPartialDigest()
    {
        using var input = new Vid1PosterTestStream(new byte[8], 100) { EofAt = 8 };

        await Assert.ThrowsAsync<EndOfStreamException>(() =>
            Vid1PosterContentHash.ReadAsync(input, null, TestContext.Current.CancellationToken).AsTask());

        Assert.False(input.WasDisposed);
    }
}
