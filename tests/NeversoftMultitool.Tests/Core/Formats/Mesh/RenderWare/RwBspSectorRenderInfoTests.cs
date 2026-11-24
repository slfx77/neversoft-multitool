using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.RenderWare;

public sealed class RwBspSectorRenderInfoTests
{
    [Theory]
    [InlineData(1, 8, true)]
    [InlineData(0, 0, false)]
    [InlineData(0, 9, false)]
    public void SequenceAndStartingKeyRemainIndependent(byte first, byte second, bool hasAssignments)
    {
        byte[] tail = [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, first, second, 4, 2];
        var result = Assert.IsType<RwBspSectorRenderInfo>(RwBspSectorRenderInfo.Read(tail, 2));
        Assert.Equal(hasAssignments, result.HasVertexColorSequenceAssignments);
        Assert.Equal(new[] { first, second }, result.VertexColorSequenceIndices.ToArray());
        Assert.Equal(new byte[] { 4, 2 }, result.VertexColorStartKeyIndices.ToArray());
        Assert.Null(RwBspSectorRenderInfo.Read(tail.AsSpan(0, tail.Length - 1), 2));
        Assert.Null(RwBspSectorRenderInfo.Read(tail, int.MaxValue));
    }
}
