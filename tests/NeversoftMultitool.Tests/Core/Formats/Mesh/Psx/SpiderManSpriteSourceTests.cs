// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Formats.Texture.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;

/// <summary>
///     The sprite meshes Spider-Man final ships, read from the top folder of its CD folder: l3a1a_o mesh 4, the 24
///     antenna meshes of l2a1_g and of lda2_g, the census that finds sprite corners in those three files only and
///     stitched vertices only in files with an animation chunk, and the companion libraries that alone carry the
///     sprite textures.
/// </summary>
public sealed class SpiderManSpriteSourceTests(TestPaths paths)
{
    private const string Build = "Spider-Man (2000-9-1, PSX - Final)";

    /// <summary>The antenna meshes of each level, in one run of mesh indexes.</summary>
    private const int AntennaMeshCount = 24;

    private static readonly EnumerationOptions TopFolderOnly = new()
    {
        MatchCasing = MatchCasing.CaseInsensitive,
        RecurseSubdirectories = false
    };

    /// <summary>
    ///     l3a1a_o mesh 4 as the disc stores it, which is the synthetic mesh the layout tests read: four corners
    ///     naming the positions at the two ends of a vertical axis, one textured semi-transparent quad over the
    ///     corners, and object 4 alone placing it, unrotated.
    /// </summary>
    [CorpusFact]
    public void L3a1aOMesh4IsOneSpriteBoard()
    {
        var file = ParseCdFile("l3a1a_o");

        Assert.Equal(6, file.Objects.Count);
        Assert.Equal(6, file.Meshes.Count);
        Assert.Equal(11, file.TextureHashes.Length);
        Assert.Equal(0xEE836543u, file.MeshNameHashes[4]);
        var mesh = file.Meshes[4];
        Assert.Equal(0x0008u, mesh.Flags);
        Assert.Single(mesh.Normals);
        var synthetic = PsxSpriteCornerLayoutTests.L3a1aOMesh4();
        Assert.Equal(synthetic.Vertices.Select(Stored), mesh.Vertices.Select(Stored));
        Assert.True(PsxSpriteCornerLayout.TryRead(mesh, out var layout, out var reason), reason);
        Assert.Equal(4, layout.FirstCornerIndex);
        PsxSpriteCorner[] corners = [new(4, 0, 2, 900), new(5, 1, 2, -898), new(6, 2, 0, -898), new(7, 3, 0, 900)];
        Assert.Equal(corners, layout.Corners);

        var face = Assert.Single(mesh.Faces);
        Assert.Equal((ushort)0x00C3, face.Flags);
        Assert.True(face.IsQuad);
        Assert.True(face.IsTextured);
        Assert.True(face.IsSemiTransparent);
        uint[] drawn = [4, 5, 6, 7];
        Assert.Equal(drawn, CornerIndexes(face));
        Assert.Equal(((byte)74, (byte)75, (byte)57, (byte)0x2C), (face.R, face.G, face.B, face.Mode));
        Assert.Equal(0u, face.NormalIndex);
        Assert.Equal((ushort)0x0001, face.CollisionFlags);
        Assert.Equal(0x69A91874u, face.TextureHash);
        byte[] coordinates = [0, 0, 127, 0, 0, 127, 127, 127];
        byte[] faceCoordinates = [face.U0, face.V0, face.U1, face.V1, face.U2, face.V2, face.U3, face.V3];
        Assert.Equal(coordinates, faceCoordinates);

        var placing = Assert.Single(file.Objects, static item => item.MeshIndex == 4);
        Assert.Same(file.Objects[4], placing);
        Assert.Equal(0u, placing.Flags);
        // 20.12 positions whose whole parts are (-5908, -2064, -10265).
        Assert.Equal((-24199168, -8454144, -42045440), (placing.RawX, placing.RawY, placing.RawZ));
        Assert.Equal(new PsxItemAngles(0, 0, 0), placing.Angles);
    }

    /// <summary>
    ///     Each antenna mesh of the two levels: eight vertices, four positions then four corners in the one layout,
    ///     faces drawn over the corners only, and a single object, of the same index, placing it unrotated with no
    ///     flags. The faces are of three kinds, eight of each.
    /// </summary>
    /// <param name="name">The level file, without its extension.</param>
    /// <param name="meshCount">The file's mesh count, which is also its object count.</param>
    /// <param name="textureCount">The length of the file's texture table.</param>
    /// <param name="firstAntenna">The index of the first antenna mesh.</param>
    [CorpusTheory]
    [InlineData("l2a1_g", 215, 108, 146)]
    [InlineData("lda2_g", 181, 102, 124)]
    public void EachAntennaMeshIsAnUnrotatedSpriteBoard(string name, int meshCount, int textureCount, int firstAntenna)
    {
        var file = ParseCdFile(name);

        Assert.Equal(meshCount, file.Objects.Count);
        Assert.Equal(meshCount, file.Meshes.Count);
        Assert.Equal(textureCount, file.TextureHashes.Length);
        var antennas = Enumerable.Range(0, file.Meshes.Count)
            .Where(index => file.Meshes[index].HasSpriteVertices)
            .ToArray();
        Assert.Equal(Enumerable.Range(firstAntenna, AntennaMeshCount), antennas);
        foreach (var index in antennas)
        {
            var mesh = file.Meshes[index];
            Assert.Equal(0x0008u, mesh.Flags);
            Assert.Equal(8, mesh.Vertices.Count);
            Assert.True(PsxSpriteCornerLayout.TryRead(mesh, out var layout, out var reason), $"Mesh {index}: {reason}");
            Assert.Equal(4, layout.FirstCornerIndex);
            Assert.Equal([0, 1, 2, 3], layout.Corners.Select(static corner => corner.AnchorIndex));
            Assert.Equal([2, 2, 0, 0], layout.Corners.Select(static corner => corner.MateIndex));
            foreach (var face in mesh.Faces)
            {
                foreach (var vertex in CornerIndexes(face))
                {
                    Assert.True(layout.TryGetCorner(vertex, out _), $"Mesh {index} draws position {vertex}.");
                }
            }

            var placing = Assert.Single(file.Objects, item => item.MeshIndex == index);
            Assert.Same(file.Objects[index], placing);
            Assert.Equal(0u, placing.Flags);
            Assert.True(placing.Angles.IsZero, $"Object {index} is rotated.");
        }

        var faces = antennas.SelectMany(index => file.Meshes[index].Faces).ToArray();
        Assert.All(faces, static face => Assert.True(face.IsQuad));
        var kinds = faces
            .GroupBy(static face => (face.Flags, face.TextureHash))
            .Select(static kind => (kind.Key.Flags, kind.Key.TextureHash, Count: kind.Count()))
            .OrderBy(static kind => kind.Flags)
            .ToArray();
        (ushort Flags, uint TextureHash, int Count)[] expected =
        [
            (0x0023, 0x2A9B9A79, 8), (0x0803, 0x00000002, 8), (0x0823, 0x2A9B9A79, 8)
        ];
        Assert.Equal(expected, kinds);
    }

    /// <summary>
    ///     Every model in the top folder of the CD folder: sprite corners in l2a1_g, l3a1a_o and lda2_g only;
    ///     stitch sources and stitched references only in the 40 files with an animation chunk, which leaves six
    ///     animated files without them; and no vertex type other than 0, 1, 2 and 0x10.
    /// </summary>
    [CorpusFact]
    public void OnlyThreeFilesHoldSpriteCorners()
    {
        var models = new List<(string Name, PsxMeshFile File)>();
        var fileCount = 0;
        foreach (var path in Directory.EnumerateFiles(CdFolder(), "*.psx", TopFolderOnly))
        {
            fileCount++;
            if (PsxMeshFile.Parse(path) is { } file)
            {
                models.Add((Path.GetFileNameWithoutExtension(path).ToLowerInvariant(), file));
            }
        }

        Assert.Equal(269, fileCount);
        Assert.Equal(182, models.Count);
        var corners = models
            .Select(static model => (model.Name, Count: model.File.Meshes.Sum(static mesh =>
                mesh.Vertices.Count(static vertex => PsxMeshSemantics.IsSpriteVertex(vertex.Type)))))
            .Where(static model => model.Count > 0)
            .OrderBy(static model => model.Name, StringComparer.Ordinal)
            .ToArray();
        (string Name, int Count)[] expected = [("l2a1_g", 96), ("l3a1a_o", 4), ("lda2_g", 96)];
        Assert.Equal(expected, corners);

        ushort[] types = [0, PsxMeshSemantics.StitchSourceType, PsxMeshSemantics.StitchedReferenceType, 0x0010];
        Assert.All(models, model => Assert.All(model.File.Meshes, mesh =>
            Assert.All(mesh.Vertices, vertex => Assert.Contains(vertex.Type, types))));

        var stitched = models
            .Where(static model => model.File.Meshes.Exists(static mesh => mesh.Vertices.Exists(static vertex =>
                PsxMeshSemantics.IsExactStitchSource(vertex.Type) ||
                PsxMeshSemantics.IsExactStitchedReference(vertex.Type))))
            .ToArray();
        Assert.Equal(40, stitched.Length);
        Assert.All(stitched, static model => Assert.True(model.File.IsSuperModel, model.Name));
        var animated = models.Where(static model => model.File.IsSuperModel).Select(static model => model.Name).ToArray();
        Assert.Equal(46, animated.Length);
        Assert.Equal(
            ["chopper", "fire", "softeyes", "softspot", "sym_base", "turret"],
            animated.Except(stitched.Select(static model => model.Name)).Order(StringComparer.Ordinal));
    }

    /// <summary>
    ///     The three files carry no texture record of their own, so a sprite face can only be textured from a
    ///     companion library: the first candidate of the file's name that the folder holds. That library carries the
    ///     texture, and every record of it there has the palette size and image size given here.
    /// </summary>
    /// <param name="name">The model file, without its extension.</param>
    /// <param name="library">The companion library the file's name leads to.</param>
    /// <param name="hash">A texture checksum the file's sprite faces name.</param>
    /// <param name="paletteSize">The palette size of the checksum's records: 16 for 4-bit texels, 256 for 8-bit.</param>
    /// <param name="width">The width of the checksum's records in texels.</param>
    /// <param name="height">The height of the checksum's records in texels.</param>
    [CorpusTheory]
    [InlineData("l2a1_g", "l2a1_l", 0x00000002u, 16u, 32, 32)]
    [InlineData("l2a1_g", "l2a1_l", 0x2A9B9A79u, 16u, 16, 32)]
    [InlineData("lda2_g", "lda2_l", 0x00000002u, 16u, 32, 32)]
    [InlineData("lda2_g", "lda2_l", 0x2A9B9A79u, 16u, 16, 32)]
    [InlineData("l3a1a_o", "l3a1a_l", 0x69A91874u, 256u, 128, 128)]
    public void ASpriteTextureComesOnlyFromTheCompanionLibrary(string name, string library, uint hash,
        uint paletteSize, int width, int height)
    {
        var file = ParseCdFile(name);
        var folder = CdFolder();
        var named = file.Meshes
            .Where(static mesh => mesh.HasSpriteVertices)
            .SelectMany(static mesh => mesh.Faces)
            .Where(static face => face.IsTextured)
            .Select(static face => face.TextureHash)
            .Distinct();
        Assert.Contains(hash, named);

        Assert.Empty(PsxLibrary.EnumerateTextures(Path.Combine(folder, name + ".psx")));
        var companion = PsxTextureProviderFactory.GetCompanionLibraryStems(name)
            .FirstOrDefault(stem => File.Exists(Path.Combine(folder, stem + ".psx")));
        Assert.Equal(library, companion);

        var records = PsxLibrary.EnumerateTextures(Path.Combine(folder, library + ".psx"))
            .Where(record => record.NameHash == hash)
            .Select(static record => (record.Header.PalSize, record.Header.Width, record.Header.Height))
            .Distinct()
            .ToArray();
        (uint PalSize, int Width, int Height)[] expected = [(paletteSize, width, height)];
        Assert.Equal(expected, records);
    }

    /// <summary>The vertex indexes a face draws.</summary>
    /// <param name="face">The face.</param>
    /// <returns>Four indexes for a quad, three for a triangle.</returns>
    private static uint[] CornerIndexes(PsxFace face) => face.IsQuad
        ? [face.Index0, face.Index1, face.Index2, face.Index3]
        : [face.Index0, face.Index1, face.Index2];

    /// <summary>A vertex's stored fields.</summary>
    /// <param name="vertex">The vertex.</param>
    /// <returns>Its raw X, Y and Z and its type.</returns>
    private static (short X, short Y, short Z, ushort Type) Stored(PsxVertex vertex) =>
        (vertex.RawX, vertex.RawY, vertex.RawZ, vertex.Type);

    /// <summary>The CD folder of the build, or a skip when it is not on hand.</summary>
    /// <returns>The folder's path.</returns>
    private string CdFolder()
    {
        var folder = paths.SampleBuildsDir is null ? null : Path.Combine(paths.SampleBuildsDir, Build, "CD");
        Assert.SkipWhen(folder is null || !Directory.Exists(folder), $"{Build} CD folder is not available.");
        return folder!;
    }

    /// <summary>Parses a model in the CD folder.</summary>
    /// <param name="name">The file name without its extension.</param>
    /// <returns>The parsed file.</returns>
    private PsxMeshFile ParseCdFile(string name)
    {
        var path = Path.Combine(CdFolder(), name + ".psx");
        Assert.SkipWhen(!File.Exists(path), $"{Build} {name}.psx is not available.");
        var file = PsxMeshFile.Parse(path);
        Assert.NotNull(file);
        return file;
    }
}
