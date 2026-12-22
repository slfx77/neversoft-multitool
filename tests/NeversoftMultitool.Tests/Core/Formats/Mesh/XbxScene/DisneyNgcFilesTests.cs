// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture.Ngc;
using NeversoftMultitool.Core.Formats.Texture.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.XbxScene;

/// <summary>The files of Disney's Extreme Skate Adventure for the GameCube next to those of the Xbox game, which has the same ones.</summary>
public sealed class DisneyNgcFilesTests(TestPaths paths)
{
    [Fact]
    public void Parse_ReadsALevelLikeTheXboxHasIt()
    {
        var (cube, xbox) = Pair("PrideRockScn/Levels/PrideRock/PrideRock.scn");
        var theirs = XbxSceneFile.Parse(xbox).Sectors.ToDictionary(static sector => sector.Checksum);
        var ours = DisneyNgcSceneFile.Parse(cube);

        Assert.Equal(theirs.Keys.Order(), ours.Sectors.Select(static sector => sector.Checksum).Order());
        var (faces, same) = (0, 0);
        foreach (var sector in ours.Sectors)
        {
            var known = Faces(theirs[sector.Checksum]).ToHashSet();
            foreach (var face in Faces(sector))
            {
                faces++;
                same += known.Contains(face) ? 1 : 0;
            }
        }

        // The strips run differently, and a few faces of two triangles are cut along the other diagonal.
        Assert.True(faces > 40_000 && same > faces * 0.98, $"{same} of {faces} faces are the same.");
    }

    [Fact]
    public void Parse_ReadsASkinLikeTheXboxHasIt()
    {
        var (cube, xbox) = Pair("PrideRockPed/Models/Peds/Ped_scar/scar.skin");
        var theirs = Vertices(XbxSceneFile.Parse(xbox)).GroupBy(static vertex => vertex.Position)
            .ToDictionary(static group => group.Key, static group => group.Select(Bones).ToHashSet());
        var ours = Vertices(DisneyNgcSceneFile.Parse(cube)).ToArray();

        Assert.NotEmpty(ours);
        Assert.All(ours, vertex => Assert.Contains(Bones(vertex), theirs[vertex.Position]));
    }

    [Fact]
    public void Parse_ReadsTexturesTheRightWayUp()
    {
        var (cube, xbox) = Pair("PrideRockScn/Levels/PrideRock/PrideRock.tex");
        var theirs = XbxTexFile.Parse(xbox).Textures.ToDictionary(static texture => texture.Checksum);
        var compared = 0;
        foreach (var texture in DisneyNgcTexFile.Parse(cube).Textures)
        {
            if (!theirs.TryGetValue(texture.Checksum, out var other) || other.Width != texture.Width || other.Height != texture.Height)
            {
                continue;
            }

            compared++;
            var difference = Difference(texture.Pixels!, other.Pixels!);
            Assert.True(difference < 12, $"0x{texture.Checksum:X8} differs by {difference}.");
        }

        Assert.True(compared > 40, $"Only {compared} textures were compared.");
    }

    [CorpusFact]
    public void Parse_ReadsPicturesLikeTheXboxHasThem()
    {
        var root = Path.Combine(Root("Disney's Extreme Skate Adventure (2003-9-3, GC - Final)"), "pre");
        var xbox = Path.Combine(Root("Disney's Extreme Skate Adventure (2003-6-19, Xbox - Final)"), "data", "pre");
        var (upright, turned, differing) = (0, 0, new List<string>());
        foreach (var file in Directory.EnumerateFiles(root, "*.img.ngc", SearchOption.AllDirectories))
        {
            var twin = Path.Combine(xbox, Path.GetRelativePath(root, file)[..^4] + ".xbx");

            // The small ones without a palette are scrambled in the files of the Xbox.
            if (!File.Exists(twin) || new FileInfo(twin).Length < 20000 && BitConverter.ToUInt32(File.ReadAllBytes(twin), 28) == 0 || XbxImgFile.Parse(File.ReadAllBytes(twin)) is not { Success: true, Textures: [{ Pixels: { } theirs } other] } ||
                DisneyNgcTexFile.Parse(File.ReadAllBytes(file)) is not { Success: true, Textures: [{ Pixels: { } ours } picture] } ||
                (picture.Width, picture.Height) != (other.Width, other.Height))
            {
                continue;
            }

            var same = Difference(ours, theirs);
            NgcTexFile.FlipRows(ours, picture.Width, picture.Height);
            var flipped = Difference(ours, theirs);
            upright += same < flipped ? 1 : 0;
            turned += flipped < same - 1 ? 1 : 0;
            if (flipped < same - 1 || same > 20)
            {
                differing.Add($"{Path.GetFileName(file)} {same:F1} {flipped:F1}");
            }
        }

        Assert.True(upright > 100 && turned == 0, $"{upright} upright, {turned} turned. " + string.Join(", ", differing.Take(30)));
    }

    // The color of a pixel counts as far as the pixel shows.
    private static double Difference(byte[] ours, byte[] theirs) => Enumerable.Range(0, ours.Length)
        .Average(at => (at & 3) == 3
            ? Math.Abs(ours[at] - theirs[at])
            : Math.Abs(ours[at] * ours[at | 3] - theirs[at] * theirs[at | 3]) / 255.0);

    [CorpusFact]
    public void Parse_ReadsEveryFileOfTheDisc()
    {
        var root = Root("Disney's Extreme Skate Adventure (2003-9-3, GC - Final)");
        var xbox = Path.Combine(Root("Disney's Extreme Skate Adventure (2003-6-19, Xbox - Final)"), "data");
        var (scenes, textures, pictures, clips, same) = (0, 0, 0, 0, 0);
        var failures = new List<string>();
        foreach (var file in Directory.EnumerateFiles(root, "*.ngc", SearchOption.AllDirectories))
        {
            var name = file[..^4];
            var data = File.ReadAllBytes(file);
            try
            {
                switch (Path.GetExtension(name))
                {
                    case ".scn" or ".mdl" or ".skin":
                        DisneyNgcSceneFile.Parse(data);
                        scenes++;
                        break;
                    case ".tex" or ".img":
                        var result = DisneyNgcTexFile.Parse(data);
                        Assert.True(result.Success, result.ErrorMessage);
                        textures += result.Textures.Count;
                        pictures += name.EndsWith(".img", StringComparison.Ordinal) ? 1 : 0;
                        break;
                    case ".ska":
                        Assert.True(SkaDisneyNgc.IsAnimation(data), "not an animation");
                        clips++;
                        var twin = Path.Combine(xbox, Path.GetRelativePath(root, name) + ".xbx");
                        same += File.Exists(twin) && File.ReadAllBytes(twin).AsSpan().SequenceEqual(SkaDisneyNgc.ToXbox(data)) ? 1 : 0;
                        break;
                }
            }
            catch (Exception error)
            {
                failures.Add($"{Path.GetRelativePath(root, file)}: {error.Message}");
            }
        }

        Assert.True(failures.Count == 0, $"{failures.Count} failed. " + string.Join(Environment.NewLine, failures.Take(20)));
        Assert.True(scenes == 407 && pictures == 727 && clips == 2489 && same > 2300, $"{scenes} {textures} {pictures} {clips} {same}");
    }

    private static IEnumerable<XbxVertex> Vertices(NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene scene) =>
        scene.Sectors.SelectMany(static sector => sector.Meshes).SelectMany(static mesh => mesh.Vertices);

    private static string Bones(XbxVertex vertex) => string.Join(' ', new (int Bone, float Weight)[]
    {
        (vertex.BoneIndex0, vertex.BoneWeight0), (vertex.BoneIndex1, vertex.BoneWeight1),
        (vertex.BoneIndex2, vertex.BoneWeight2), (vertex.BoneIndex3, vertex.BoneWeight3)
    }.Where(static bone => bone.Weight > 0.001f).GroupBy(static bone => bone.Bone, static bone => bone.Weight).OrderBy(static bone => bone.Key)
        .Select(static bone => $"{bone.Key}:{bone.Sum():F2}"));

    // A face by its material and corners, turned so that the lowest corner is the first one.
    private static IEnumerable<(uint Material, Vector3 A, Vector3 B, Vector3 C)> Faces(XbxSector sector)
    {
        foreach (var mesh in sector.Meshes)
        {
            foreach (var (i, j, k) in XbxGeometryWriter.EnumerateTriangleIndices(mesh))
            {
                Vector3[] corners = [mesh.Vertices[i].Position, mesh.Vertices[j].Position, mesh.Vertices[k].Position];
                var first = Enumerable.Range(0, 3).MinBy(corner => (corners[corner].X, corners[corner].Y, corners[corner].Z));
                yield return (mesh.MaterialChecksum, corners[first], corners[(first + 1) % 3], corners[(first + 2) % 3]);
            }
        }
    }

    private (byte[] Cube, byte[] Xbox) Pair(string file)
    {
        var cube = Path.Combine(Root("Disney's Extreme Skate Adventure (2003-9-3, GC - Final)"), "pre", file + ".ngc");
        var xbox = Path.Combine(Root("Disney's Extreme Skate Adventure (2003-6-19, Xbox - Final)"), "data", "pre", file + ".xbx");
        Assert.SkipWhen(!File.Exists(cube) || !File.Exists(xbox), "One of the two games is unavailable.");
        return (File.ReadAllBytes(cube), File.ReadAllBytes(xbox));
    }

    private string Root(string build)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The sample builds are unavailable.");
        return Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(build));
    }
}
