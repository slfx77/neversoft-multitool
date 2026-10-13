using Xunit.Sdk;

namespace NeversoftMultitool.Tests.Helpers;

/// <summary>Protects per-package oracle completeness independently of corpus availability or generated reference files.</summary>
public sealed class PackageGoldensTests
{
    private static readonly byte[] PackageReference =
        """{"package-a":"hash-a","package-b":"hash-b"}"""u8.ToArray();
    private static readonly byte[] OutputReference =
        """{"package-a/0/1":"slope-one","package-a/0/2":"slope-two"}"""u8.ToArray();

    /// <summary>Unavailable packages do not weaken the exact comparison for a separately selected available package.</summary>
    [Fact]
    public void ComparesSelectedPackagesWithoutRequiringUnavailablePackages()
    {
        PackageGoldens.AssertMatches("packages", PackageReference,
            new Dictionary<string, string> { ["package-a"] = "hash-a" }, ["package-a"]);
    }

    /// <summary>A selected package that produces no package record fails instead of disappearing from comparison scope.</summary>
    [Fact]
    public void MissingSelectedPackageOutputFails()
    {
        var failure = Assert.ThrowsAny<XunitException>(() =>
            PackageGoldens.AssertMatches("packages", PackageReference,
                new Dictionary<string, string>(), ["package-a"]));
        Assert.Contains("missing expected output package-a", failure.Message, StringComparison.Ordinal);
    }

    /// <summary>Both partial and complete disappearance of a selected package's expected slopes are regressions.</summary>
    /// <param name="keepOneSlope">Whether the decoder still produces one of the two expected slope images.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingExpectedSlopeFailsEvenWhenNoSlopeRemains(bool keepOneSlope)
    {
        var actual = new Dictionary<string, string>();
        if (keepOneSlope)
        {
            actual.Add("package-a/0/1", "slope-one");
        }
        var failure = Assert.ThrowsAny<XunitException>(() =>
            PackageGoldens.AssertMatches("slopes", OutputReference, actual,
                ["package-a"], PackageReference));
        Assert.Contains("missing expected output package-a/", failure.Message, StringComparison.Ordinal);
    }

    /// <summary>The separate package oracle permits a selected known package whose correct output set is empty.</summary>
    [Fact]
    public void KnownPackageWithZeroSlopesAcceptsEmptyOutput()
    {
        PackageGoldens.AssertMatches("slopes", OutputReference, new Dictionary<string, string>(),
            ["package-b"], PackageReference);
    }

    /// <summary>An absent package oracle cannot be mistaken for a known package with zero generated images.</summary>
    [Fact]
    public void UnknownSelectedPackageFailsEvenWithEmptyOutput()
    {
        var failure = Assert.ThrowsAny<XunitException>(() =>
            PackageGoldens.AssertMatches("slopes", OutputReference, new Dictionary<string, string>(),
                ["package-c"], PackageReference));
        Assert.Contains("no package reference for package-c", failure.Message, StringComparison.Ordinal);
    }

    /// <summary>Unexpected output is rejected whether its package is unknown, unselected or correctly selected.</summary>
    /// <param name="key">An output key absent from the selected expected set.</param>
    [Theory]
    [InlineData("package-c/0/1")]
    [InlineData("package-b/0/1")]
    [InlineData("package-a/0/3")]
    public void UnexpectedOutputFails(string key)
    {
        var actual = new Dictionary<string, string>
        {
            ["package-a/0/1"] = "slope-one",
            ["package-a/0/2"] = "slope-two",
            [key] = "unexpected"
        };
        Assert.ThrowsAny<XunitException>(() =>
            PackageGoldens.AssertMatches("slopes", OutputReference, actual,
                ["package-a"], PackageReference));
    }

    /// <summary>Duplicate JSON properties must fail even when the last value would make the comparison pass.</summary>
    /// <param name="duplicatePackageReference">Whether the duplicate occurs in the separate package oracle.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DuplicateGoldenPropertiesCannotOverwriteEvidence(bool duplicatePackageReference)
    {
        var duplicate = """{"package-a":"wrong","package-a":"hash-a"}"""u8.ToArray();
        var reference = duplicatePackageReference ? PackageReference : duplicate;
        ReadOnlyMemory<byte> packageReference = duplicatePackageReference ? duplicate : ReadOnlyMemory<byte>.Empty;
        var failure = Assert.ThrowsAny<XunitException>(() =>
            PackageGoldens.AssertMatches("packages", reference,
                new Dictionary<string, string> { ["package-a"] = "hash-a" },
                ["package-a"], packageReference));
        Assert.Contains("duplicate reference key package-a", failure.Message, StringComparison.Ordinal);
    }

    /// <summary>Reference entries outside the independently established package set are invalid even when unselected.</summary>
    [Fact]
    public void UnknownPackageInSlopeReferenceFails()
    {
        var unknown = """{"package-c/0/1":"slope-one"}"""u8.ToArray();
        var failure = Assert.ThrowsAny<XunitException>(() =>
            PackageGoldens.AssertMatches("slopes", unknown, new Dictionary<string, string>(),
                ["package-b"], PackageReference));
        Assert.Contains("reference key belongs to an unknown package", failure.Message, StringComparison.Ordinal);
    }

    /// <summary>Package identity duplication in selection remains an error rather than silently collapsing census entries.</summary>
    [Fact]
    public void DuplicateSelectedPackageFails()
    {
        var failure = Assert.ThrowsAny<XunitException>(() =>
            PackageGoldens.AssertMatches("packages", PackageReference,
                new Dictionary<string, string> { ["package-a"] = "hash-a" }, ["package-a", "package-a"]));
        Assert.Contains("duplicate selected package package-a", failure.Message, StringComparison.Ordinal);
    }

    /// <summary>Matching keys never excuse changed canonical output bytes.</summary>
    [Fact]
    public void ChangedCanonicalHashFails()
    {
        Assert.ThrowsAny<XunitException>(() =>
            PackageGoldens.AssertMatches("packages", PackageReference,
                new Dictionary<string, string> { ["package-a"] = "changed" }, ["package-a"]));
    }
}
