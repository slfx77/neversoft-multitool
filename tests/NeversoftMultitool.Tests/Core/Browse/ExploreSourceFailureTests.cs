// SPDX-License-Identifier: 0BSD

using System.Globalization;
using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Settings;
using Slfx77.Multitool.Core.Localization;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>
///     N3c follow-up (c): "Explore could not open the source:" always names a cause on its one line, a missing source
///     by its path and any other failure by its first non-blank line, or its type and HRESULT when it has no text.
/// </summary>
public sealed class ExploreSourceFailureTests
{
    private static readonly IStringCatalog English = ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"));

    /// <summary>Shared's folder source names a missing folder by its path alone; the line says "not found".</summary>
    [Fact]
    public void AMissingFolderIsNamedAsNotFound()
    {
        var folder = Path.Combine(Path.GetTempPath(), "nmt-moved-" + Guid.NewGuid().ToString("N"));
        var (key, arguments) = ExploreSourceFailure.Describe(new DirectoryNotFoundException(folder), null);
        Assert.Equal(ExploreSourceFailure.NotFoundKey, key);
        Assert.Equal([folder], arguments);
        Assert.Equal("Explore could not open the source: " + folder + " was not found.",
            English.Format(key, arguments));
    }

    /// <summary>A missing file is named by the file the failure names, else by the path that was asked for.</summary>
    [Fact]
    public void AMissingFileIsNamedByItsPath()
    {
        var file = Path.Combine(Path.GetTempPath(), "gone.wad");
        var named = ExploreSourceFailure.Describe(new FileNotFoundException("Could not find it.", file), null);
        Assert.Equal(ExploreSourceFailure.NotFoundKey, named.Key);
        Assert.Equal([file], named.Arguments);
        var asked = Path.Combine(Path.GetTempPath(), "asked");
        var standard = new DirectoryNotFoundException("Could not find a part of the path.");
        var requested = ExploreSourceFailure.Describe(standard, asked);
        Assert.Equal(ExploreSourceFailure.NotFoundKey, requested.Key);
        Assert.Equal([asked], requested.Arguments);
        var unknown = ExploreSourceFailure.Describe(standard, null);
        Assert.Equal(ExploreSourceFailure.OpenKey, unknown.Key);
        Assert.Equal(["Could not find a part of the path."], unknown.Arguments);
    }

    /// <summary>A failure without text gives its type name and HRESULT, never an empty line.</summary>
    [Fact]
    public void AFailureWithoutTextGivesItsTypeAndHresult()
    {
        Assert.Equal("IOException (0x80131620)", ExploreSourceFailure.Reason(new IOException(string.Empty)));
        Assert.Equal("IOException (0x80131620)", ExploreSourceFailure.Reason(new IOException(" \r\n ")));
    }

    /// <summary>A message that starts with line breaks, as WinRT text may, gives its first non-blank line.</summary>
    [Fact]
    public void AMessageGivesItsFirstNonBlankLine()
    {
        Assert.Equal("Catastrophic failure",
            ExploreSourceFailure.Reason(new InvalidOperationException("\r\n\r\nCatastrophic failure\r\n")));
        var denied = ExploreSourceFailure.Describe(new UnauthorizedAccessException("Access is denied."), "C:\\x");
        Assert.Equal(ExploreSourceFailure.OpenKey, denied.Key);
        Assert.Equal(["Access is denied."], denied.Arguments);
    }

    /// <summary>An aggregate without text of its own gives its inner reasons joined.</summary>
    [Fact]
    public void ABlankAggregateGivesItsInnerReasons()
    {
        var aggregate = new AggregateException(string.Empty, new IOException("disk full"),
            new InvalidDataException("\r\nbad header"));
        Assert.Equal("disk full; bad header", ExploreSourceFailure.Reason(aggregate));
        var named = new AggregateException("Two parts failed.", new IOException("disk full"));
        Assert.StartsWith("Two parts failed.", ExploreSourceFailure.Reason(named), StringComparison.Ordinal);
    }

    /// <summary>Report sets the status line Describe gives, after tracing the whole failure.</summary>
    [Fact]
    public void ReportSetsTheDescribedStatus()
    {
        List<string> keys = [];
        List<object?[]> values = [];
        ExploreSourceFailure.Report((key, arguments) =>
        {
            keys.Add(key);
            values.Add(arguments);
        }, new InvalidDataException("not a WAD"), "C:\\x.wad");
        Assert.Equal([ExploreSourceFailure.OpenKey], keys);
        Assert.Equal(["not a WAD"], Assert.Single(values));
    }

    /// <summary>Both status lines resolve in the catalog.</summary>
    [Fact]
    public void BothKeysResolve()
    {
        Assert.NotEqual(ExploreSourceFailure.OpenKey, English.GetString(ExploreSourceFailure.OpenKey));
        Assert.NotEqual(ExploreSourceFailure.NotFoundKey, English.GetString(ExploreSourceFailure.NotFoundKey));
    }
}
