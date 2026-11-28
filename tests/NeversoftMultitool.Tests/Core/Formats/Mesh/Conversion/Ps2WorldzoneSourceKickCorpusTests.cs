using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Rendering;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Ps2WorldzoneSourceKickCorpusTests(TestPaths paths)
{
    [CorpusFact]
    public void OpposingSantaMonicaPierSurfacesRetainTheirVifKickWordsAndGiveOppositeD4Decisions()
    {
        var path = paths.FindSampleFile("Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)", "z_sm.pak.ps2");
        Assert.SkipWhen(path is null, "THAW PS2 Santa Monica source is unavailable.");
        var bytes = File.ReadAllBytes(path);
        var source = new Ps2WorldzoneNativeSource(new BufferedAssetSource(path, "z_sm.pak.ps2", bytes));
        var scene = source.Prepare(bytes, WorldzoneTimeOfDay.Day, 1, token: TestContext.Current.CancellationToken);

        CheckWall(scene, bytes, 155, 0x3C8788, 42, 22, false);
        CheckWall(scene, bytes, 250, 0x3D97C8, 32, 20, true);
    }

    private static void CheckWall(Ps2WorldzonePreparedScene scene, byte[] bytes, int leaf, int unpackOffset,
        int vertexCount, int kickCount, bool rejected)
    {
        var draw = Assert.Single(scene.Draws, item => item.Id.MdlName == "003A11E0" && item.Id.LeafIndex == leaf);
        Assert.True(draw.State.DrawSingleSided);
        Assert.True(draw.IsStaticLevel);
        Assert.Equal(0x3C, draw.DrawDispatch);
        Assert.Null(draw.Billboard);
        Assert.Equal(0x29C17706u, draw.TextureResolution.Checksum);
        Assert.Equal(0x6D008009u | (uint)vertexCount << 16,
            BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(unpackOffset)));
        Assert.Equal(vertexCount, draw.Vertices.Length);
        Assert.Equal(3 * kickCount, draw.Indices.Length);

        // Each wall has one position upload. Its GS kick word belongs to the current
        // input vertex, including when the previous two vertices have ADC set.
        Assert.All(draw.SourceBatchStarts.ToArray(), static start => Assert.Equal(0, start));
        var indices = draw.Indices.Span;
        var clip = new Vector3[vertexCount];
        var triangle = 0;
        var center = new Vector3(-9207.15625f, -409.4375f, 21000f);
        for (var k = 0; k < vertexCount; k++)
        {
            var payload = bytes.AsSpan(unpackOffset + 4 + 8 * k, 8);
            var position = center + new Vector3(BinaryPrimitives.ReadInt16LittleEndian(payload),
                BinaryPrimitives.ReadInt16LittleEndian(payload[2..]),
                BinaryPrimitives.ReadInt16LittleEndian(payload[4..])) / 16;
            var rawW = (uint)BinaryPrimitives.ReadUInt16LittleEndian(payload[6..]);
            var vertex = draw.Vertices.Span[k];
            Assert.Equal(position, vertex.Position);
            Assert.Equal(rawW, vertex.SourcePositionW);
            clip[k] = D4ClipPosition(Vector3.Transform(vertex.Position, draw.Transform));
            if (k < 2 || (rawW & 0x8000) != 0)
            {
                continue;
            }

            var index = triangle * 3;
            Assert.Equal(k - 2, Math.Min(indices[index], indices[index + 1]));
            Assert.Equal(k - 1, Math.Max(indices[index], indices[index + 1]));
            Assert.Equal(k, indices[index + 2]);
            Assert.Equal(rejected, ThawWorldzoneKickCulling.Reject(clip[k - 2], clip[k - 1], clip[k], 1, rawW));
            triangle++;
        }
        Assert.Equal(kickCount, triangle);
    }

    private static Vector3 D4ClipPosition(Vector3 position)
    {
        var eye = new Vector3(-10749.33f, 124.401f, 19323.5f);
        var target = new Vector3(-10111.73565f, -407.58885f, 19880.68959f);
        var forward = Vector3.Normalize(target - eye);
        var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
        var up = Vector3.Cross(right, forward);
        var offset = position - eye;
        var tanY = MathF.Tan(MathF.PI / 8);
        return new Vector3(Vector3.Dot(offset, right) / (tanY * 1686 / 1105),
            Vector3.Dot(offset, up) / tanY, Vector3.Dot(offset, forward));
    }
}
