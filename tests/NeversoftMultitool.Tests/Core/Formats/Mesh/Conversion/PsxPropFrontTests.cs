// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks which PlayStation props a still picture looks at from behind.</summary>
public sealed class PsxPropFrontTests(TestPaths paths)
{
    private const string SpiderMan = "Spider-Man (2000-9-1, PSX - Final)";

    /// <summary>
    ///     fire.psx is three one-sided flame cards turned to negative Z, so a picture from the front is empty; a solid
    ///     prop has faces on every side.
    /// </summary>
    /// <param name="stem">The model file's name without extension.</param>
    /// <param name="onlyItsBack">Whether the prop shows from behind alone.</param>
    [Theory]
    [InlineData("fire", true)]
    [InlineData("turret", false)]
    [InlineData("control", false)]
    [InlineData("chopper", false)]
    public void OnlyAPropOfCardsTurnedAwayShowsFromBehind(string stem, bool onlyItsBack)
    {
        var found = paths.FindSampleFile(SpiderMan, $"{stem}.psx");
        Assert.SkipWhen(found is null, $"The original {SpiderMan} disc files are unavailable.");
        var source = new FileSystemAssetSource(found!);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = source.EntryName, OutputStem = stem, SourceKind = ModelSourceKind.Psx,
            CancellationToken = TestContext.Current.CancellationToken
        });

        Assert.Equal(onlyItsBack, PsxPropFront.ShowsOnlyItsBack(document));
    }

    /// <summary>A one-sided card shows from behind only when its corners run clockwise seen from the front.</summary>
    /// <param name="clockwiseFromFront">The winding of the card seen from positive Z.</param>
    /// <param name="doubleSided">Whether the card's material draws both sides.</param>
    /// <param name="onlyItsBack">Whether the card shows from behind alone.</param>
    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    public void ACardShowsFromTheSideItsCornersRunCounterClockwiseOn(bool clockwiseFromFront, bool doubleSided,
        bool onlyItsBack)
    {
        var document = Card(clockwiseFromFront ? [0, 2, 1] : [0, 1, 2], doubleSided);

        Assert.Equal(onlyItsBack, PsxPropFront.ShowsOnlyItsBack(document));
    }

    /// <summary>A model with no triangle that has area has no side to show.</summary>
    [Fact]
    public void AModelWithoutAreaShowsNeitherSide()
    {
        Assert.False(PsxPropFront.ShowsOnlyItsBack(Card([0, 0, 0], doubleSided: false)));
        Assert.False(PsxPropFront.ShowsOnlyItsBack(new ModelDocument { Name = "empty", SourceKind = ModelSourceKind.Psx }));
    }

    /// <summary>One triangle in the XY plane; indices 0, 1, 2 run counter-clockwise seen from positive Z.</summary>
    private static ModelDocument Card(int[] indices, bool doubleSided)
    {
        var document = new ModelDocument { Name = "card", SourceKind = ModelSourceKind.Psx };
        document.Materials.Add(new RenderMaterial { Name = "card", DoubleSided = doubleSided });
        var mesh = new ModelMesh { Name = "card" };
        Vector3[] corners = [new(0, 0, 0), new(1, 0, 0), new(0, 1, 0)];
        mesh.Primitives.Add(new ModelPrimitive
        {
            Name = "card",
            MaterialIndex = 0,
            Vertices = corners.Select(position => new ModelVertex(position, Vector3.UnitZ, Vector4.One, Vector2.Zero))
                .ToArray(),
            Indices = indices
        });
        document.Meshes.Add(mesh);
        return document;
    }
}
