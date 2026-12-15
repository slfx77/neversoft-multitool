// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Replay;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skin;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.Replay;

/// <summary>Checks the joints and weights a compiled skin carries.</summary>
public sealed class ReplayJointsTests(TestPaths paths)
{
    private const string Wasteland = "Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)";
    private const string WastelandPc = "Tony Hawk's American Wasteland (2006-3-1, PC - Final)";
    private const string Project8 = "Tony Hawk's Project 8 (2006-9-22, PS2 - Final)";
    private const string ProvingGround = "Tony Hawk's Proving Ground (2007-9-2, PS2 - Final)";

    private static readonly Vu1Qword End = new(1, 0, 0, 0);
    private static readonly Vu1Qword Last = new(0, 0, 0, 0);

    /// <summary>Runs are stored from the last corner to the first, and the third joint takes what the first two leave.</summary>
    [Fact]
    public void RunsCoverTheCornersFromTheLastOne()
    {
        var joints = new ReplayJoints().Read([Write(new(3, 10, 13, 16), new(6, 13, 10, 0), new(3, 16, 0, 0), End, Load(10, 5), Load(13, 7), Load(16, 51), Last)],
            Rows((0, 0), (20, 12), (8, 24), (16, 12)));

        Assert.Equal([
            new ReplayInfluences(51, 0, 0, 1, 0, 0),
            new ReplayInfluences(7, 5, 0, 20 / 32f, 12 / 32f, 0),
            new ReplayInfluences(7, 5, 0, 8 / 32f, 24 / 32f, 0),
            new ReplayInfluences(5, 7, 51, 16 / 32f, 12 / 32f, 4 / 32f)
        ], joints);
    }

    /// <summary>A batch loads only the matrices that the batches before it did not.</summary>
    [Fact]
    public void AMatrixStaysLoadedForLaterBatches()
    {
        var joints = new ReplayJoints();
        joints.Read([Write(new(3, 10, 0, 0), End, Load(10, 5), Last)], Rows((0, 0)));

        Assert.Equal([new ReplayInfluences(5, 0, 0, 1, 0, 0)], joints.Read([Write(new(3, 10, 0, 0), End, Last)], Rows((0, 0))));
    }

    /// <summary>A batch that breaks the rule gives no joints, so that no corner is bound to the wrong one.</summary>
    [Theory]
    [InlineData(6u, 10u, 0u, 16u, 0, 0)] // More corners than the batch has.
    [InlineData(3u, 11u, 0u, 16u, 0, 0)] // A slot nothing was loaded to.
    [InlineData(3u, 10u, 11u, 16u, 16, 16)]
    [InlineData(3u, 10u, 0u, 17u, 0, 0)] // Not the start of a matrix.
    [InlineData(3u, 10u, 0u, 16u, 16, 16)] // Weights of two joints on a corner with one.
    public void ABatchThatBreaksTheRuleGivesNone(uint corners, uint first, uint second, uint matrix, int one, int two) =>
        Assert.Empty(new ReplayJoints().Read([Write(new(corners, first, second, 0), End, new(10, matrix, 0, 0), Last)], Rows((one, two))));

    /// <summary>Every corner of every compiled skin names its joints, and none needs more than the 52 of the games' skeleton.</summary>
    [CorpusTheory]
    [InlineData(Wasteland, 332, 312791)]
    [InlineData(Project8, 547, 614792)]
    [InlineData(ProvingGround, 547, 926117)]
    public void EverySkinNamesItsJoints(string build, int skins, int corners)
    {
        var files = Skins(build).ToArray();
        Assert.SkipWhen(files.Length == 0, "The game is not here.");

        var counted = 0;
        foreach (var file in files)
        {
            foreach (var corner in Corners(ThawPs2SkinFile.Parse(File.ReadAllBytes(file))))
            {
                counted++;
                Assert.True(corner.HasSkinData, Path.GetFileName(file));
                Assert.InRange(Math.Max(corner.BoneIndex0, Math.Max(corner.BoneIndex1, corner.BoneIndex2)), 0, 51);
                Assert.Equal(1, corner.BoneWeight0 + corner.BoneWeight1 + corner.BoneWeight2);
            }
        }

        Assert.Equal((skins, corners), (files.Length, counted));
    }

    /// <summary>The PC game stores the same joints, with finer weights.</summary>
    [CorpusFact]
    public void TheWeightsAreThoseOfThePcGame()
    {
        var compared = 0;
        var same = 0;
        foreach (var file in Skins(Wasteland))
        {
            if (paths.FindSampleFile(WastelandPc, Path.GetFileName(file).Replace(".ps2", ".wpc", StringComparison.OrdinalIgnoreCase)) is not { } twin)
            {
                continue;
            }

            var other = ThawSceneFile.Parse(twin).Sectors.SelectMany(static sector => sector.Meshes).SelectMany(static mesh => mesh.Vertices)
                .Where(static vertex => vertex.HasSkinData).ToLookup(static vertex => vertex.Position);
            foreach (var corner in Corners(ThawPs2SkinFile.Parse(File.ReadAllBytes(file))))
            {
                if (other[corner.Position].ToArray() is { Length: > 0 } candidates)
                {
                    compared++;
                    same += Array.Exists(candidates, candidate => Distance(corner, candidate) <= 2 / 32f) ? 1 : 0;
                }
            }
        }

        Assert.SkipWhen(compared == 0, "The games are not here.");
        Assert.Equal((311503, 310965), (compared, same));
    }

    private static float Distance(Ps2Vertex corner, XbxVertex other)
    {
        var weights = new float[256];
        weights[corner.BoneIndex0] += corner.BoneWeight0;
        weights[corner.BoneIndex1] += corner.BoneWeight1;
        weights[corner.BoneIndex2] += corner.BoneWeight2;
        weights[other.BoneIndex0] -= other.BoneWeight0;
        weights[other.BoneIndex1] -= other.BoneWeight1;
        weights[other.BoneIndex2] -= other.BoneWeight2;
        weights[other.BoneIndex3] -= other.BoneWeight3;
        return weights.Max(MathF.Abs);
    }

    private static IEnumerable<Ps2Vertex> Corners(NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene.Ps2Scene skin) =>
        skin.MeshGroups.SelectMany(static group => group.Meshes).SelectMany(static mesh => mesh.Vertices);

    private static Vu1Qword Load(uint slot, uint joint) => new(slot, 3 * joint + 1, 0, 0);

    private static ReplayContextWrite Write(params Vu1Qword[] words) => new()
    {
        Unpack = new VifUnpackCommand
        {
            CommandOffset = 0,
            DataOffset = 0,
            Vn = 3,
            Vl = 2,
            Num = words.Length,
            Address = 0,
            Flg = false,
            Usn = true,
            CycleCl = 1,
            CycleWl = 1,
            EffectiveAddress = 0,
            EndAddress = words.Length,
            WriteAddresses = []
        },
        WriteAddresses = [],
        Words = words
    };

    private static byte[] Rows(params (int One, int Two)[] weights)
    {
        var rows = new byte[weights.Length * ReplayJoints.RowBytes];
        for (var i = 0; i < weights.Length; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(rows.AsSpan(i * ReplayJoints.RowBytes + 4), (ushort)(0x8000 | weights[i].One << 10 | 0x3FF));
            BinaryPrimitives.WriteUInt16LittleEndian(rows.AsSpan(i * ReplayJoints.RowBytes + 6), (ushort)(weights[i].Two << 10 | 0x155));
        }

        return rows;
    }

    private IEnumerable<string> Skins(string build) => paths.FindSampleFiles(build, "*.skin.ps2")
        .Where(static file => ThawPs2SkinFile.IsThawPs2Skin(File.ReadAllBytes(file)));
}
