// SPDX-License-Identifier: 0BSD

using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.ArchiveFs;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Checks bounded LZSS decoded staging, exact digests, and unchanged borrowed-input failure ownership.</summary>
public sealed class PakLzssSnapshotTests
{
    /// <summary>Independent literal wrappers produce exact read-only file coordinates and an incremental digest without owning their input.</summary>
    /// <param name="length">The complete independently authored decoded extent, including a valid empty prefix.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(131103)]
    public void LiteralPayloadUsesBoundedPrivateFileCoordinatesAndExactHash(int length)
    {
        var expected = Payload(length);
        var encoded = Literals(expected);
        using var input = new NestedPkrCapturedInputStream(encoded);
        using var snapshot = PakLzssSnapshot.Create(input, TestContext.Current.CancellationToken);

        Assert.Equal(length, snapshot.Length);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(expected)).ToLowerInvariant(), snapshot.Sha256);
        Assert.IsNotType<MemoryStream>(snapshot.Stream);
        Assert.True(snapshot.Stream.CanRead);
        Assert.True(snapshot.Stream.CanSeek);
        Assert.False(snapshot.Stream.CanWrite);
        Assert.Equal(0, snapshot.Stream.Position);
        var actual = new byte[length];
        snapshot.Stream.ReadExactly(actual);
        Assert.Equal(expected, actual);
        Assert.Equal(-1, snapshot.Stream.ReadByte());
        Assert.Equal(encoded.Length, input.BytesRead);
        Assert.InRange(input.MaximumRequest, length == 0 ? 0 : 1, 64 * 1024);
        Assert.Equal(0, input.ReleaseAttempts);

        snapshot.Dispose();

        Assert.False(snapshot.Stream.CanRead);
        Assert.True(input.CanRead);
        Assert.Equal(0, input.ReleaseAttempts);
    }

    /// <summary>A small decoded-output cap rejects amplification without publishing coordinates or closing the borrowed encoded input.</summary>
    [Fact]
    public void DecodedLimitRejectsOutputWithoutOwningTheEncodedSource()
    {
        using var input = new NestedPkrCapturedInputStream(Literals(Payload(131103)));

        var failure = Assert.Throws<NotSupportedException>(() =>
        {
            using var unexpected = PakLzssSnapshot.Create(input, 31, TestContext.Current.CancellationToken);
        });

        Assert.NotEmpty(failure.Message);
        Assert.True(input.CanRead);
        Assert.Equal(0, input.ReleaseAttempts);
        Assert.InRange(input.MaximumRequest, 1, 64 * 1024);
    }

    /// <summary>Original I/O failures before or during bounded decoding retain their exact exception and leave the original cursor borrowed.</summary>
    /// <param name="afterProgress">Whether some encoded fragments are admitted before the independent I/O failure.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OriginalInputFailuresRemainPrimary(bool afterProgress)
    {
        var expected = new IOException("Original LZSS bytes are unavailable.");
        using var input = new NestedPkrCapturedInputStream(Literals(Payload(131103)))
        {
            ReadFailure = expected,
            FailureOffset = afterProgress ? 10000 : 0
        };

        var actual = Assert.Throws<IOException>(() =>
        {
            using var unexpected = PakLzssSnapshot.Create(input, TestContext.Current.CancellationToken);
        });

        Assert.Same(expected, actual);
        Assert.True(input.CanRead);
        Assert.Equal(0, input.ReleaseAttempts);
        Assert.Equal(afterProgress, input.BytesRead > 0);
        Assert.InRange(input.MaximumRequest, 1, 64 * 1024);
    }

    /// <summary>Pre-cancellation and cancellation immediately after an original read preserve the exact token and never close the borrowed source.</summary>
    /// <param name="before">Whether cancellation precedes all original access.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancellationRetainsTheCallerTokenAndBorrowedInput(bool before)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var input = new NestedPkrCapturedInputStream(Literals(Payload(131103)))
        {
            AfterRead = cancellation.Cancel
        };
        if (before)
        {
            cancellation.Cancel();
        }

        var failure = Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            using var unexpected = PakLzssSnapshot.Create(input, cancellation.Token);
        });

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(before, input.BytesRead == 0);
        Assert.True(input.CanRead);
        Assert.Equal(0, input.ReleaseAttempts);
    }

    /// <summary>An original failure's outstanding owner remains reachable for an explicit retry rather than being normalized into codec rejection.</summary>
    /// <param name="snapshotMarker">Whether the original pending owner uses Shared snapshot or generic input retirement metadata.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OriginalMarkedFailureRetainsItsExactPendingOwner(bool snapshotMarker)
    {
        using var pending = new MemoryStream();
        var expected = new NotSupportedException("Original input retains a pending owner.");
        var key = snapshotMarker ? "SeekableInputSnapshot.InputRetirement" : StreamingMediaProcess.RetirementDataKey;
        expected.Data[key] = pending;
        using var input = new NestedPkrCapturedInputStream(Literals(Payload(17)))
        {
            ReadFailure = expected,
            FailureOffset = 0
        };

        var actual = Assert.Throws<NotSupportedException>(() =>
        {
            using var unexpected = PakLzssSnapshot.Create(input, TestContext.Current.CancellationToken);
        });

        Assert.Same(expected, actual);
        Assert.NotNull(actual.Data[key]);
        Assert.True(pending.CanRead);
        Assert.True(input.CanRead);
        Assert.Equal(0, input.ReleaseAttempts);
        var retirement = AssetInputRetirement.GetRetirement(actual, "PakLzssSnapshotTests.Pending",
            [[StreamingMediaProcess.RetirementDataKey], ["SeekableInputSnapshot.InputRetirement"]], []);
        Assert.NotNull(retirement);
        AssetInputRetirement.RetireOwner(new MediaInputOwner(retirement));
        Assert.False(pending.CanRead);
        Assert.True(input.CanRead);
    }

    /// <summary>Authors deterministic decoded bytes independently of archive parsers and compression implementations.</summary>
    /// <param name="length">The exact bounded decoded extent.</param>
    /// <returns>Owned expected bytes.</returns>
    private static byte[] Payload(int length)
    {
        var bytes = new byte[length];
        new Random(953).NextBytes(bytes);
        return bytes;
    }

    /// <summary>Writes literal flag groups directly without invoking the production LZSS encoder or decoder.</summary>
    /// <param name="bytes">The independent complete decoded payload.</param>
    /// <returns>The small original all-literal Okumura wrapper.</returns>
    private static byte[] Literals(byte[] bytes)
    {
        using var output = new MemoryStream();
        for (var offset = 0; offset < bytes.Length; offset += 8)
        {
            output.WriteByte(byte.MaxValue);
            output.Write(bytes, offset, Math.Min(8, bytes.Length - offset));
        }
        return output.ToArray();
    }
}
