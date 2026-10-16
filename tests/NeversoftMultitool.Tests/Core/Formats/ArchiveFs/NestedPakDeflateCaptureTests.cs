// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Media.Processes;
using PakFixture = NeversoftMultitool.Tests.Core.Formats.Archives.PakRetainedArchiveFixture;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Requires bounded complete Deflate PAK/PAB captures, exact companions and independently retained members.</summary>
public sealed class NestedPakDeflateCaptureTests
{
    private static readonly string[] EntryNames = ["assets/first.bin", "assets/second.bin"];

    /// <summary>Both original containers close once, without array fallback, and every requested member retains decoded coordinates.</summary>
    /// <returns>Completion after original mutation, source retirement and independent member reads.</returns>
    [Fact]
    public async Task CapturesOriginalOccurrencesAndRetainsMembersAfterRetirement()
    {
        var token = TestContext.Current.CancellationToken;
        var first = new byte[180_001];
        var second = new byte[240_003];
        new Random(29).NextBytes(first);
        new Random(31).NextBytes(second);
        var pair = PakFixture.Pair(4, first, second);
        var companionBytes = Assert.IsType<byte[]>(pair.Companion);
        var selected = new ArchiveEntry { Name = pair.Name, Directory = "packages", Size = pair.Primary.Length };
        var companion = new ArchiveEntry
        {
            Name = Path.GetFileName(PakArchive.GetPabPath(pair.Name)), Directory = selected.Directory,
            Size = companionBytes.Length
        };
        var wrongDirectory = new ArchiveEntry { Name = companion.Name, Directory = "other", Size = companion.Size };
        var duplicate = new ArchiveEntry { Name = companion.Name, Directory = selected.Directory, Size = companion.Size };
        using var primaryInput = new NestedPkrCapturedInputStream(pair.Primary);
        using var companionInput = new NestedPkrCapturedInputStream(companionBytes);
        using var parent = new NestedMobileParentFileSystem([wrongDirectory, selected, companion, duplicate], entry =>
        {
            if (ReferenceEquals(entry, selected))
            {
                return primaryInput;
            }
            if (ReferenceEquals(entry, companion))
            {
                return companionInput;
            }
            throw new InvalidOperationException("A different companion occurrence was opened.");
        });

        using var child = Assert.IsType<CapturedArchiveFileSystem>(parent.TryOpenNested(selected, token));

        Assert.Equal(2, parent.OpenCalls);
        Assert.Equal(pair.Primary.Length, primaryInput.BytesRead);
        Assert.Equal(companionBytes.Length, companionInput.BytesRead);
        Assert.InRange(primaryInput.MaximumRequest, 1, 64 * 1024);
        Assert.InRange(companionInput.MaximumRequest, 1, 64 * 1024);
        Assert.Equal(1, primaryInput.ReleaseAttempts);
        Assert.Equal(1, companionInput.ReleaseAttempts);
        Assert.Equal(ArchiveAssetType.Pak, child.Type);
        Assert.Equal(parent.DisplayPath + "::" + selected.FullName, child.DisplayPath);
        Assert.Equal(parent.ContainerPath, child.ContainerPath);
        Assert.Same(parent, child.Parent);
        Assert.Equal(parent.NestingDepth + 1, child.NestingDepth);
        Assert.Equal(EntryNames, child.Entries.Select(entry => entry.FullName));
        Assert.Equal(first, child.ReadEntry(child.Entries[0]));
        Assert.Equal(second, child.ReadEntry(child.Entries[1]));
        await using var member = child.OpenRead(child.Entries[1], token);
        pair.Primary.AsSpan().Clear();
        companionBytes.AsSpan().Clear();
        child.Dispose();
        parent.Dispose();

        var actual = new byte[second.Length];
        await member.ReadExactlyAsync(actual, token);
        Assert.Equal(second, actual);
        member.Position = 11;
        Assert.Equal(second[11], member.ReadByte());
        Assert.Throws<ObjectDisposedException>(() => child.OpenRead(child.Entries[0], token));
    }

    /// <summary>Malformed wrapped PAB input is rejected without publishing partly decoded primary coordinates.</summary>
    [Fact]
    public void MalformedCompanionClosesBothOriginalsWithoutArrayFallback()
    {
        var pair = PakFixture.Pair(4, [1, 3, 5], [7, 11, 13]);
        var primaryEntry = new ArchiveEntry { Name = pair.Name, Size = pair.Primary.Length };
        var companionEntry = new ArchiveEntry { Name = Path.GetFileName(PakArchive.GetPabPath(pair.Name)), Size = 80 };
        using var primary = new NestedPkrCapturedInputStream(pair.Primary);
        using var companion = new NestedPkrCapturedInputStream(Enumerable.Repeat((byte)255, 80).ToArray());
        using var parent = new NestedMobileParentFileSystem([primaryEntry, companionEntry], entry =>
            ReferenceEquals(entry, primaryEntry) ? primary : companion);

        Assert.Null(parent.TryOpenNested(primaryEntry, TestContext.Current.CancellationToken));
        Assert.Equal(1, primary.ReleaseAttempts);
        Assert.Equal(1, companion.ReleaseAttempts);
        Assert.Equal(80, companion.BytesRead);
    }

    /// <summary>Cancellation during original capture propagates its token and closes the source before any companion is opened.</summary>
    [Fact]
    public void CancellationRetiresOriginalWithoutStartingCompanion()
    {
        var pair = PakFixture.Pair(4, [1, 3, 5], [7, 11, 13]);
        var entry = new ArchiveEntry { Name = pair.Name, Size = pair.Primary.Length };
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var input = new NestedPkrCapturedInputStream(pair.Primary) { AfterRead = cancellation.Cancel };
        using var parent = new NestedMobileParentFileSystem([entry], _ => input);

        var failure = Assert.Throws<OperationCanceledException>(() => parent.TryOpenNested(entry, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(1, input.ReleaseAttempts);
        Assert.Equal(1, parent.OpenCalls);
    }

    /// <summary>A failed original close stays marked and is retried only through the retained prerequisite.</summary>
    /// <returns>Completion after one explicit retry retires the original cursor.</returns>
    [Fact]
    public async Task FailedOriginalCloseKeepsExplicitRetryOwner()
    {
        var pair = PakFixture.Pair(4, [1, 3, 5], [7, 11, 13]);
        var entry = new ArchiveEntry { Name = pair.Name, Size = pair.Primary.Length };
        using var input = new NestedPkrCapturedInputStream(pair.Primary) { CloseFailures = 1 };
        using var parent = new NestedMobileParentFileSystem([entry], _ => input);

        var failure = Assert.Throws<IOException>(() => parent.TryOpenNested(entry, TestContext.Current.CancellationToken));

        Assert.Same(input.CloseFailure, failure);
        Assert.Equal(1, input.ReleaseAttempts);
        var retirement = Assert.IsAssignableFrom<IAsyncDisposable>(failure.Data[StreamingMediaProcess.RetirementDataKey]);
        await retirement.DisposeAsync();
        Assert.Equal(2, input.ReleaseAttempts);
    }
}
