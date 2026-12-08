// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Caching;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks that a tile's key records the existence questions its loader asks, with their answers.</summary>
/// <remarks>
///     The PlayStation Tony Hawk loaders ask whether a skater's companions exist; before December 8, 2026 the identity
///     source refused that question, so those skaters got no tile.
/// </remarks>
public sealed class MeshThumbnailIdentityExistenceTests
{
    /// <summary>An existence question is answered from the original source and its answer changes the key.</summary>
    [Fact]
    public void AnExistenceAnswerJoinsTheKey()
    {
        var present = Key(exists: true);
        var absent = Key(exists: false);

        Assert.NotNull(present);
        Assert.NotNull(absent);
        Assert.NotEqual(present, absent);
        Assert.Equal(present, Key(exists: true));
    }

    /// <summary>Reads the primary, asks one existence question, and completes the key.</summary>
    /// <param name="exists">Whether the source holds the asked companion.</param>
    /// <returns>The completed key.</returns>
    private static ThumbnailCacheKey? Key(bool exists)
    {
        var source = new DdmObservedParserFixtureSource();
        if (exists)
        {
            source.Companions["sample.psh"] = [1, 2, 3];
        }

        using var observed = new MeshThumbnailIdentitySource(source, TestContext.Current.CancellationToken);
        observed.ReadBytes();
        Assert.Equal(exists, observed.CompanionExists("sample.psh"));
        return observed.Complete(new AssetReference("source", "sample.ddm"), "recipe", 96);
    }
}
