using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Checks retained JAR batch identity, independent job leases and ordered cleanup retry.</summary>
public sealed class RetainedJarInputTests
{
    private static readonly byte[] FirstPayload = [11, 22, 33, 44];
    private static readonly byte[] LaterPayload = [55, 66, 77];
    private static readonly byte[] ReplacementPayload = [101, 102, 103];

    /// <summary>The physical factory retains original bytes; platform sharing either prevents replacement or isolates it.</summary>
    [Fact]
    public async Task PhysicalInputKeepsOriginalListingAndExtraction()
    {
        using var fixture = new RetainedJarFixture();
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(fixture.Root, "selected.jar");
        var replaced = Path.Combine(fixture.Root, "old.jar");
        var replacement = Path.Combine(fixture.Root, "replacement.jar");
        await File.WriteAllBytesAsync(path, JarArchiveTests.Package(("original.bin", FirstPayload)), token);
        await File.WriteAllBytesAsync(replacement, JarArchiveTests.Package(("replacement.bin", ReplacementPayload)), token);
        await using var input = RetainedArchiveInput.Open(path, ArchiveExtractionFormat.Jar, token);
        Assert.True(input.TryLoadListing(token));
        var entries = input.Entries;
        if (OperatingSystem.IsWindows())
        {
            // File.OpenRead retains the existing independent-pane no-delete sharing policy on Windows.
            Assert.Throws<IOException>(() => File.Move(path, replaced));
        }
        else
        {
            File.Move(path, replaced);
            File.Move(replacement, path);
            File.Delete(replaced);
            Assert.Contains(JarArchive.GetFileList(path), entry => entry.Name == "replacement.bin");
        }
        Assert.True(input.TryLoadListing(token));
        Assert.Same(entries, input.Entries);
        await using var lease = input.AcquireExtractionLease();
        var output = Path.Combine(fixture.Root, "output");

        var result = ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(path, output,
            ArchiveExtractionFormat.Jar, entries.Count, RetainedInput: lease), token);

        Assert.Equal(2, result.ProcessedEntryCount);
        Assert.Equal(FirstPayload, await File.ReadAllBytesAsync(Path.Combine(output, "selected", "original.bin"), token));
        Assert.False(File.Exists(Path.Combine(output, "selected", "replacement.bin")));
        Assert.Equal("JAR", input.FormatLabel);
    }

    /// <summary>An admitted job survives root retirement and listing-token cancellation without reopening its naming path.</summary>
    [Fact]
    public async Task RetiredRootKeepsAdmittedOriginalJobAlive()
    {
        using var fixture = new RetainedJarFixture();
        var source = new RetainedZipRetirementStream(JarArchiveTests.Package(("data.bin", FirstPayload)));
        var path = Path.Combine(fixture.Root, "never-created.jar");
        await using var input = new RetainedArchiveInput(source, path, ArchiveExtractionFormat.Jar);
        using var listing = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Assert.Throws<InvalidOperationException>(() => input.AcquireExtractionLease());
        Assert.True(input.TryLoadListing(listing.Token));
        await using var lease = input.AcquireExtractionLease();
        await listing.CancelAsync();
        await RetireAsync(input);
        Assert.Throws<ObjectDisposedException>(() => input.AcquireExtractionLease());
        Assert.Equal(0, source.ReleaseAttempts);
        var callbacks = 0;

        var result = ArchiveExtractionOperation.Execute(new ArchiveExtractionRequest(path, fixture.Root,
            ArchiveExtractionFormat.Jar, 2, (_, _) =>
            {
                Assert.True(source.CanRead);
                Assert.Equal(0, source.ReleaseAttempts);
                callbacks++;
            }, lease), TestContext.Current.CancellationToken);

        Assert.Equal(2, callbacks);
        Assert.Equal(2, result.ProcessedEntryCount);
        Assert.False(File.Exists(path));
        Assert.Equal(FirstPayload, await File.ReadAllBytesAsync(
            Path.Combine(fixture.Root, "never-created", "data.bin"), TestContext.Current.CancellationToken));
        await RetireAsync(lease);
        Assert.Equal(1, source.ReleaseAttempts);
        Assert.False(source.CanRead);
    }

    /// <summary>One retained batch preserves preflight, complete outputs and the legacy final-callback cancellation boundary.</summary>
    /// <param name="cancelAfter">Zero cancels before dispatch; a positive value cancels from that completed member's callback.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public async Task CancellationPreservesBatchPublicationBoundary(int cancelAfter)
    {
        using var fixture = new RetainedJarFixture();
        var source = new RetainedZipRetirementStream(JarArchiveTests.Package(
            ("first.bin", FirstPayload), ("later.bin", LaterPayload)));
        await using var input = new RetainedArchiveInput(source, "original.jar", ArchiveExtractionFormat.Jar);
        Assert.True(input.TryLoadListing(TestContext.Current.CancellationToken));
        await using var lease = input.AcquireExtractionLease();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        if (cancelAfter == 0)
        {
            await cancellation.CancelAsync();
        }
        var callbacks = 0;
        var request = new ArchiveExtractionRequest(input.InputPath, fixture.Root, ArchiveExtractionFormat.Jar, 3,
            (current, total) =>
            {
                Assert.Equal(3, total);
                callbacks++;
                if (current == cancelAfter)
                {
                    cancellation.Cancel();
                }
            }, lease);

        if (cancelAfter < 3)
        {
            var failure = Assert.Throws<OperationCanceledException>(() =>
                ArchiveExtractionOperation.Execute(request, cancellation.Token));
            Assert.Equal(cancellation.Token, failure.CancellationToken);
        }
        else
        {
            Assert.Equal(3, ArchiveExtractionOperation.Execute(request, cancellation.Token).ProcessedEntryCount);
        }

        Assert.Equal(cancelAfter, callbacks);
        Assert.Equal(cancelAfter > 0, File.Exists(Path.Combine(fixture.Root, "original", "META-INF", "MANIFEST.MF")));
        Assert.Equal(cancelAfter == 3, File.Exists(Path.Combine(fixture.Root, "original", "first.bin")));
        Assert.Equal(cancelAfter == 3, File.Exists(Path.Combine(fixture.Root, "original", "later.bin")));
        Assert.Equal(0, source.ReleaseAttempts);
        await RetireAsync(input);
        await RetireAsync(lease);
        Assert.Equal(1, source.ReleaseAttempts);
    }

    /// <summary>A marked batch failure retains its prerequisite ahead of the source, retrying only unfinished cleanup.</summary>
    /// <param name="canceled">Whether the exact marked primary is cooperative cancellation instead of an I/O failure.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MarkedCallbackFailureRetiresPrerequisiteBeforeSource(bool canceled)
    {
        using var fixture = new RetainedJarFixture();
        List<string> order = [];
        var prerequisite = new AssetInputRetirementFixture("member snapshot", order, failures: 1);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Exception primary = new IOException("Original batch callback failed.");
        if (canceled)
        {
            primary = new OperationCanceledException("Original batch callback canceled.", cancellation.Token);
        }
        primary.Data["SeekableInputSnapshot.InputRetirement"] = prerequisite;
        var source = new RetainedZipRetirementStream(JarArchiveTests.Package(("later.bin", LaterPayload)), failures: 1);
        await using var input = new RetainedArchiveInput(source, "original.jar", ArchiveExtractionFormat.Jar);
        Assert.True(input.TryLoadListing(TestContext.Current.CancellationToken));
        await using var lease = input.AcquireExtractionLease();
        await RetireAsync(input);
        var request = new ArchiveExtractionRequest(input.InputPath, fixture.Root, ArchiveExtractionFormat.Jar, 2,
            (_, _) =>
            {
                if (canceled)
                {
                    cancellation.Cancel();
                }
                throw primary;
            }, lease);

        Assert.Same(primary, Record.Exception(() => ArchiveExtractionOperation.Execute(request, cancellation.Token)));
        Assert.Same(prerequisite, primary.Data["SeekableInputSnapshot.InputRetirement"]);
        Assert.True(File.Exists(Path.Combine(fixture.Root, "original", "META-INF", "MANIFEST.MF")));
        Assert.False(File.Exists(Path.Combine(fixture.Root, "original", "later.bin")));
        Assert.Equal(0, prerequisite.Attempts);

        Assert.Same(prerequisite.Failure, await Assert.ThrowsAsync<IOException>(() => RetireAsync(lease)));
        Assert.Equal(1, prerequisite.Attempts);
        Assert.Equal(0, source.ReleaseAttempts);
        Assert.Same(source.Failure, await Assert.ThrowsAsync<IOException>(() => RetireAsync(lease)));
        Assert.Equal(2, prerequisite.Attempts);
        Assert.Equal(1, prerequisite.SuccessfulDisposals);
        Assert.Equal(1, source.ReleaseAttempts);
        await RetireAsync(lease);
        Assert.Equal(2, prerequisite.Attempts);
        Assert.Equal(2, source.ReleaseAttempts);
        Assert.False(source.CanRead);
    }

    /// <summary>A marked listing failure is retained before any job can exist and cannot silently release its source first.</summary>
    [Fact]
    public async Task FailedListingRetainsOriginalMarkerAndRetryOwner()
    {
        List<string> order = [];
        var prerequisite = new AssetInputRetirementFixture("listing input", order, failures: 1);
        var failure = new IOException("Original JAR metadata read failed.");
        failure.Data["SeekableInputSnapshot.InputRetirement"] = prerequisite;
        var source = new NestedJarCapturedInputTests.ObservedInput(JarArchiveTests.Package(("data.bin", FirstPayload)))
        {
            ReadFailure = failure
        };
        await using var input = new RetainedArchiveInput(source, "original.jar", ArchiveExtractionFormat.Jar);

        var listingFailure = Assert.Throws<InvalidDataException>(() => input.TryLoadListing(TestContext.Current.CancellationToken));
        Assert.Same(failure, listingFailure.InnerException);
        Assert.Throws<InvalidOperationException>(() => input.AcquireExtractionLease());
        Assert.Same(prerequisite, failure.Data["SeekableInputSnapshot.InputRetirement"]);
        Assert.Same(prerequisite.Failure, await Assert.ThrowsAsync<IOException>(() => RetireAsync(input)));
        Assert.Equal(0, source.ReleaseAttempts);
        await RetireAsync(input);
        Assert.Equal(2, prerequisite.Attempts);
        Assert.Equal(1, prerequisite.SuccessfulDisposals);
        Assert.Equal(1, source.ReleaseAttempts);
        Assert.False(source.CanRead);
    }

    /// <summary>Awaits one fresh cleanup attempt, leaving the same owner available for an explicit retry on failure.</summary>
    /// <param name="owner">The retained root or extraction lease whose cleanup is under test.</param>
    /// <returns>Completion of exactly this retirement attempt.</returns>
    private static async Task RetireAsync(IAsyncDisposable owner) => await owner.DisposeAsync();
}
