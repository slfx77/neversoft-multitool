// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Nds;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Nds;

public sealed class NdsGxBonesReplayTests
{
    private const int ListStart = NdsGeometryFile.HeaderSize + sizeof(uint);

    [Fact]
    public void RestoresBonePositionAndNormalMatricesAlongsideGeometryTextureBindings()
    {
        var bones = EncodeList([
            0x1710, 2, // MTX_MODE, MTX_LOAD_4x3
            0, 4096, 0, unchecked((uint)-4096), 0, 0, 0, 0, 4096, 8192, 0, 0,
            0x13, 13 // MTX_STORE
        ]);
        var geometry = EncodeList([
            0x1710, 2, // Same byte offset for the mesh's own matrix load
            4096, 0, 0, 0, 4096, 0, 0, 0, 4096, 0, 4096, 0,
            0x2440212A, 0x04000000, 511, 0, 64, // TEXIMAGE_PARAM, NORMAL, BEGIN, VTX_10
            0x24242114, 13, 511, 64, 64 << 10, // MTX_RESTORE, NORMAL, VTX_10, VTX_10
            0x41 // END
        ], textureSite: ListStart + 15 * sizeof(uint));
        Assert.True(NdsGeometryFile.TryParseValidated(bones, out var boneFile));
        Assert.True(NdsGeometryFile.TryParseValidated(geometry, out var file));

        var replay = NdsGxInterpreter.RunWithBones(geometry, file, bones, boneFile, bindNormals: true);
        var group = Assert.Single(replay.Groups);
        Assert.Equal(37, group.Material.TextureIndex);
        Assert.Equal([0, 1, 2], group.Indices);
        Assert.Equal([new Vector3(1, 1, 0), new(2, 1, 0), new(1, 0, 0)], group.Vertices.Select(v => v.Position));
        const int geometryMatrix = ListStart + 2 * sizeof(uint);
        const int boneMatrix = ~geometryMatrix;
        Assert.Equal([geometryMatrix, boneMatrix, boneMatrix], group.Vertices.Select(v => v.Matrix));
        Assert.Equal(2, replay.UsedMatrices.Count);
        Assert.Equal(Vector3.UnitY, replay.UsedMatrices[geometryMatrix].Translation);
        Assert.Equal(2 * Vector3.UnitX, replay.UsedMatrices[boneMatrix].Translation);

        Assert.NotNull(group.BindNormals);
        Assert.Equal(new NdsAuthoredNormal(511, new Vector3(511 / 512f, 0, 0), geometryMatrix), group.BindNormals[0]);
        Assert.Equal(new NdsAuthoredNormal(511, new Vector3(0, 511 / 512f, 0), boneMatrix), group.BindNormals[1]);

        var standaloneReplay = NdsGxInterpreter.RunInterpreter(geometry, file);
        Assert.Empty(standaloneReplay.BoneMatrices);
        Assert.Empty(standaloneReplay.BoneByDrawProvenance);
        var standalone = Assert.Single(standaloneReplay.Groups);
        Assert.Equal(37, standalone.Material.TextureIndex);
        Assert.Equal(-1, standalone.Vertices[1].Matrix);
        Assert.Null(standalone.BindNormals);
    }

    [Fact]
    public void GeometryInheritsStoredBonesUntilAnAbsoluteOrAmbiguousTransform()
    {
        var bones = EncodeList([
            0x1C1510, 2, 4096, 0, 0, // MTX_MODE, MTX_IDENTITY, MTX_TRANS
            0x13, 13, // MTX_STORE
            0x1C15, 0, 8192, 0, // MTX_IDENTITY, MTX_TRANS
            0x13, 14
        ]);
        var geometry = EncodeList([
            0x1C14, 13, 0, 0, 4096, // MTX_RESTORE, MTX_TRANS
            0x2440, 0, 0, // BEGIN, VTX_10
            0x41
        ]);
        Assert.True(NdsGeometryFile.TryParseValidated(bones, out var boneFile));
        Assert.True(NdsGeometryFile.TryParseValidated(geometry, out var file));

        var replay = NdsGxInterpreter.RunWithBones(geometry, file, bones, boneFile);
        const int draw = ListStart + 2 * sizeof(uint);
        const int firstBone = ~draw;
        const int secondBone = ~(ListStart + 8 * sizeof(uint));
        Assert.Equal(2, replay.BoneMatrices.Count);
        Assert.Equal(Vector3.UnitX, replay.BoneMatrices[firstBone].Translation);
        Assert.Equal(2 * Vector3.UnitY, replay.BoneMatrices[secondBone].Translation);
        Assert.Equal(firstBone, replay.BoneByDrawProvenance[firstBone]);
        Assert.Equal(secondBone, replay.BoneByDrawProvenance[secondBone]);
        var vertex = Assert.Single(Assert.Single(replay.Groups).Vertices);
        Assert.Equal(Vector3.UnitX + Vector3.UnitZ, vertex.Position);
        Assert.Equal(firstBone, replay.BoneByDrawProvenance[vertex.Matrix]);

        replay.Execute(NdsGxCommand.MatrixPush, []);
        replay.Execute(NdsGxCommand.MatrixRestore, [14]);
        replay.Execute(NdsGxCommand.MatrixScale, [4096, 4096, 8192], 400);
        Assert.Equal(secondBone, replay.BoneByDrawProvenance[400]);
        replay.Execute(NdsGxCommand.MatrixPop, [1]);
        replay.Execute(NdsGxCommand.MatrixMultiply3x3, [4096, 0, 0, 0, 4096, 0, 0, 0, 4096], 404);
        Assert.Equal(firstBone, replay.BoneByDrawProvenance[404]);

        replay.Execute(NdsGxCommand.MatrixRestore, [14]);
        replay.Execute(NdsGxCommand.MatrixTranslate, [0, 0, 4096], draw);
        Assert.False(replay.BoneByDrawProvenance.ContainsKey(draw));
        replay.Execute(NdsGxCommand.MatrixRestore, [13]);
        replay.Execute(NdsGxCommand.MatrixTranslate, [0, 0, 4096], draw);
        Assert.False(replay.BoneByDrawProvenance.ContainsKey(draw));

        replay.Execute(NdsGxCommand.MatrixRestore, [13]);
        replay.Execute(NdsGxCommand.MatrixIdentity, [], 408);
        replay.Execute(NdsGxCommand.MatrixTranslate, [0, 0, 4096], 412);
        Assert.False(replay.BoneByDrawProvenance.ContainsKey(408));
        Assert.False(replay.BoneByDrawProvenance.ContainsKey(412));
    }

    private static byte[] EncodeList(ReadOnlySpan<uint> commands, int? textureSite = null)
    {
        var end = ListStart + commands.Length * sizeof(uint);
        var data = new byte[end + (textureSite.HasValue ? 16 : 0)];
        Write(0, 4);
        Write(60, NdsGeometryFile.HeaderSize);
        Write(72, (uint)end);
        Write(76, ListStart - 76);
        if (textureSite is { } site)
        {
            Write(64, 1); // One sub-object with one texture fix-up site
            Write(ListStart - sizeof(uint), (uint)end);
            Write(end + 4, 37);
            Write(end + 8, 1);
            Write(end + 12, unchecked((uint)(site - end)));
        }

        for (var i = 0; i < commands.Length; i++)
        {
            Write(ListStart + i * sizeof(uint), commands[i]);
        }

        return data;

        void Write(int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at), value);
    }
}
