// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;

/// <summary>
///     The parse keeps whether each wibbled face stored its record's base texels as its own coordinates, the ones a
///     game that never runs the wibble shows: every corner the face draws is compared before the base is put on it.
/// </summary>
public sealed class PsxStoredWibbleCoordinatesTests(TestPaths paths)
{
    private const string SpiderManFinal = "Spider-Man (2000-9-1, PSX - Final)";

    /// <summary>The record's four corners: base texels (4,2), (9,2), (4,7) and (9,7), with no motion.</summary>
    private static readonly PsxTextureWibbleVertex[] Record = [new(4, 2, 0, 0), new(9, 2, 0, 0), new(4, 7, 0, 0), new(9, 7, 0, 0)];

    /// <summary>
    ///     A quad matches when its four corners stored the base, and not when one differs; a triangle's fourth corner,
    ///     which it does not draw, is not compared; the v6 ports keep their own coordinates; and a second record cannot
    ///     undo an earlier difference. Each face ends with the base on it.
    /// </summary>
    [Fact]
    public void EachDrawnCornerIsComparedWithItsBase()
    {
        var shiftedQuad = Face(true, Stored(2, 1));
        var port = Face(true, Stored(1, 3), ports: true);

        Assert.True(Face(true, Stored(0, 0)).StoredCoordinatesMatchWibbleBase);
        Assert.False(shiftedQuad.StoredCoordinatesMatchWibbleBase);
        Assert.True(Face(false, Stored(0, 0)).StoredCoordinatesMatchWibbleBase);
        Assert.False(Face(false, Stored(1, 0)).StoredCoordinatesMatchWibbleBase);
        Assert.True(port.StoredCoordinatesMatchWibbleBase);
        Assert.Equal(new PsxTextureCoordinate(5, 5), port.GetTextureCoordinate(0));
        Assert.Equal(new PsxTextureCoordinate(9, 2), shiftedQuad.GetTextureCoordinate(1));
        Assert.True(new PsxFace().StoredCoordinatesMatchWibbleBase);

        shiftedQuad.ApplyTextureWibble(Wibble(false));
        Assert.False(shiftedQuad.StoredCoordinatesMatchWibbleBase);
    }

    /// <summary>
    ///     Every wibbled face of Spider-Man final's ring, firering, firedome, expscorp, expgrnd and items stored its
    ///     record's base texels at every corner it draws, as the reading of 2026-12-08 found, so the two whose wibbles
    ///     the game never runs (expscorp and items) are drawn still at the parsed coordinates.
    /// </summary>
    /// <param name="file">The file in the build's CD folder.</param>
    /// <param name="wibbledFaces">How many faces its wibble records cover.</param>
    [CorpusTheory]
    [InlineData("ring.psx", 54)]
    [InlineData("firering.psx", 54)]
    [InlineData("firedome.psx", 60)]
    [InlineData("expscorp.psx", 18)]
    [InlineData("expgrnd.psx", 72)]
    [InlineData("items.psx", 24)]
    public void SpiderManFinalWibbledFacesStoredTheirBase(string file, int wibbledFaces)
    {
        var path = paths.SampleBuildsDir is null ? null : Path.Combine(paths.SampleBuildsDir, SpiderManFinal, "CD", file);
        Assert.SkipWhen(path is null || !File.Exists(path), $"{SpiderManFinal} CD/{file} is not available.");

        var parsed = PsxMeshFile.Parse(File.ReadAllBytes(path!));

        Assert.NotNull(parsed);
        var faces = parsed.Meshes.SelectMany(static mesh => mesh.Faces).Where(static face => face.TextureWibble is not null)
            .ToArray();
        Assert.Equal(wibbledFaces, faces.Length);
        Assert.All(faces, static face => Assert.True(face.StoredCoordinatesMatchWibbleBase));
    }

    /// <summary>The record's base moved by an offset, as a face's own coordinates.</summary>
    private static PsxTextureCoordinate[] Stored(int u, int v) =>
        [.. Record.Select(corner => new PsxTextureCoordinate(corner.U + u, corner.V + v))];

    private static PsxFace Face(bool quad, PsxTextureCoordinate[] stored, bool ports = false)
    {
        if (!quad)
        {
            // The fourth corner differs from the base whatever the offset; a triangle does not draw it.
            stored[3] = new PsxTextureCoordinate(200, 200);
        }

        var face = new PsxFace { IsQuad = quad, IsTextured = true, TextureCoordinates = stored };
        face.ApplyTextureWibble(Wibble(ports));
        return face;
    }

    private static PsxTextureWibble Wibble(bool ports) => new()
    {
        UVelocity = 0, VVelocity = 0, Frequency = 0, StoredZeroUAmplitudes = false, StoredZeroVAmplitudes = false,
        LargestUAmplitude = 0, LargestVAmplitude = 0, Vertices = Record, UsesFaceTextureCoordinates = ports
    };
}
