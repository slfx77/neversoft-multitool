namespace NeversoftMultitool.Tests.Core.Formats.Rle;

/// <summary>Pins Windows-only ownership wiring; executed cursor and lease retirement live in the producer tests.</summary>
public sealed class BitmapBrowserOwnershipSourceContractTests
{
    /// <summary>The loader owns the decoder before its source lease and before any thumbnail work is admitted.</summary>
    [Fact]
    public void LoaderOwnsProducerAndSourceBeforeStartingContent()
    {
        var source = ReadPresentation();
        var admission = Between(source, "internal async Task ReplaceItemsAsync(",
            "private static ThumbnailContent Produce(");

        AssertBefore(admission, "var producer = new BitmapBrowserThumbnailProducer(_cache)",
            "lease = source.AcquireLease()");
        Assert.Contains("MediaInputLease? lease = null", admission);
        Assert.Contains("decoderOwner: producer, inputOwner: lease", admission);
        AssertBefore(admission, "decoderOwner: producer, inputOwner: lease", "_loader = loader");
        AssertBefore(admission, "_loader = loader", "loader.BeginContentSession(");
    }

    /// <summary>Failed admission retains dependency-ordered cleanup before any release, preserving explicit later retries.</summary>
    [Fact]
    public void FailedAdmissionKeepsBothOwnersAndBothFailuresForExplicitRetirement()
    {
        var source = ReadPresentation();
        var failure = Between(source, "catch (Exception admission)", "_loader = loader");
        Assert.Contains("_retiringLoaders.Own(lease is null ? producer : new MediaInputOwner(producer, lease))", failure);
        AssertBefore(failure, "_retiringLoaders.Own(", "await retiring.DisposeAsync()");
        Assert.Contains("catch (Exception cleanup)", failure);
        Assert.Contains("admission, cleanup)", failure);
        Assert.Contains("throw;", failure);
        Assert.DoesNotContain("await lease.DisposeAsync()", failure);

        var retirement = Between(source, "private async Task ClearCoreAsync()", "public async ValueTask DisposeAsync()");
        AssertBefore(retirement, "_retiringLoaders.Own(loader)", "_loader = null");
        AssertBefore(retirement, "await _retiringLoaders.RetryFailedAsync()", "await retiring.DisposeAsync()");
    }

    /// <summary>Reads only the owning checkout's Windows adapter without initializing WinUI.</summary>
    /// <returns>The source with normalized line endings for the portable source contract.</returns>
    private static string ReadPresentation()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "NeversoftMultitool.slnx")))
            {
                return File.ReadAllText(Path.Combine(directory.FullName, "src", "NeversoftMultitool", "App", "Tabs",
                    "BitmapBrowserPresentation.cs")).Replace("\r\n", "\n", StringComparison.Ordinal);
            }
        }
        throw new DirectoryNotFoundException("Source checkout root was not found.");
    }

    /// <summary>Restricts each assertion to the intended owning method or catch block.</summary>
    /// <param name="source">The adapter source.</param>
    /// <param name="first">The inclusive opening marker.</param>
    /// <param name="second">The exclusive following marker.</param>
    /// <returns>The uniquely ordered region relevant to the ownership assertion.</returns>
    private static string Between(string source, string first, string second)
    {
        var start = source.IndexOf(first, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Missing section: {first}");
        var end = source.IndexOf(second, start + first.Length, StringComparison.Ordinal);
        Assert.True(end > start, $"Missing section end: {second}");
        return source[start..end];
    }

    /// <summary>Requires ownership transfer to precede the operation that could lose or use that owner.</summary>
    /// <param name="source">The already restricted source region.</param>
    /// <param name="first">The prerequisite operation.</param>
    /// <param name="second">The dependent operation.</param>
    private static void AssertBefore(string source, string first, string second)
    {
        var start = source.IndexOf(first, StringComparison.Ordinal);
        var end = source.IndexOf(second, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, $"Expected '{first}' before '{second}'.");
    }
}
