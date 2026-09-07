using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Nds;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Nds;

public sealed class NdsLocalVertexTests
{
    [Theory]
    [InlineData(NdsGxCommand.Vertex16)]
    [InlineData(NdsGxCommand.Vertex10)]
    [InlineData(NdsGxCommand.VertexXy)]
    [InlineData(NdsGxCommand.VertexXz)]
    [InlineData(NdsGxCommand.VertexYz)]
    [InlineData(NdsGxCommand.VertexDiff)]
    public void EveryVertexEncodingRetainsCoordinatesLostBySingularMatrix(byte opcode)
    {
        var interpreter = new NdsGxInterpreter();
        interpreter.Execute(NdsGxCommand.MatrixMode, [1u]);
        interpreter.Execute(NdsGxCommand.MatrixLoad4x3,
            [8192u, 0u, 0u, 0u, 0u, 0u, 0u, 0u, 12288u, 16384u, 20480u, 24576u], 172);
        interpreter.Execute(NdsGxCommand.BeginVertices, [0u]);
        interpreter.Execute(NdsGxCommand.Vertex16, [0x20001000u, 0x3000u]);

        Vector3 expected;
        switch (opcode)
        {
            case NdsGxCommand.Vertex16:
                interpreter.Execute(opcode, [0x2000F000u, 0xD000u]);
                expected = new Vector3(-1, 2, -3);
                break;
            case NdsGxCommand.Vertex10:
                interpreter.Execute(opcode, [960u | (128u << 10) | (832u << 20)]);
                expected = new Vector3(-1, 2, -3);
                break;
            case NdsGxCommand.VertexXy:
                interpreter.Execute(opcode, [0xE000F000u]);
                expected = new Vector3(-1, -2, 3);
                break;
            case NdsGxCommand.VertexXz:
                interpreter.Execute(opcode, [0xD000F000u]);
                expected = new Vector3(-1, 2, -3);
                break;
            case NdsGxCommand.VertexYz:
                interpreter.Execute(opcode, [0xD000E000u]);
                expected = new Vector3(1, -2, -3);
                break;
            default:
                interpreter.Execute(opcode, [16u | (1023u << 10) | (2u << 20)]);
                expected = new Vector3(1 + 16 / 4096f, 2 - 1 / 4096f, 3 + 2 / 4096f);
                break;
        }

        var vertices = Assert.Single(interpreter.Groups).Vertices;
        Assert.Equal(new Vector3(1, 2, 3), vertices[0].LocalPosition);
        var vertex = vertices[1];
        Assert.Equal(expected, vertex.LocalPosition);
        Assert.Equal(new Vector3(expected.X * 2 + 4, 5, expected.Z * 3 + 6), vertex.Position);
        Assert.Equal(172, vertex.Matrix);
        Assert.Equal(Vector4.One, vertex.Color);
        Assert.Equal(Vector2.Zero, vertex.TexCoord);
        Assert.False(Matrix4x4.Invert(interpreter.UsedMatrices[172], out _));
    }

    [Fact]
    public void ManuallyConstructedVertexDefaultsToItsSuppliedCoordinates()
    {
        var position = new Vector3(1, 2, 3);
        var vertex = new NdsVertex(position, Vector4.One, Vector2.Zero);
        Assert.Equal(position, vertex.Position);
        Assert.Equal(position, vertex.LocalPosition);
    }
}
