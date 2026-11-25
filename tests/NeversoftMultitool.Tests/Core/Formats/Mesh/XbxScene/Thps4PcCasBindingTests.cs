using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.XbxScene;

public sealed class Thps4PcCasBindingTests
{
    [Fact]
    public void RemovesAdjacentOddAndEvenFacesWithoutChangingTheirNeighborsWinding()
    {
        // The mesh's used sector vertices rank as 10, 20, 30, 40, 50, 60.
        ushort[] strip = [40, 10, 30, 30, 20, 50, 60, 40, 10];
        var binding = new Thps4PcCasBinding([new(3, 2, 1, 4), new(3, 1, 4, 5)]);
        Assert.Same(strip, binding.Apply(2, strip, default));
        var result = binding.Apply(3, strip, default);
        binding.Complete();

        var visible = new List<(int, int, int)>();
        for (var i = 2; i < result.Length; i++)
        {
            var (a, b, c) = (result[i - 2], result[i - 1], result[i]);
            if (a != b && b != c && c != a)
                visible.Add((i % 2 == 0 ? a : b, i % 2 == 0 ? b : a, c));
        }
        Assert.Equal([(40, 10, 30), (60, 50, 40), (60, 40, 10)], visible);
    }

    [Fact]
    public void RejectsActiveFaceWhoseVertexOrderDoesNotOccurInTheMesh()
    {
        var binding = new Thps4PcCasBinding([new(0, 0, 2, 1)]);
        ushort[] strip = [10, 20, 30];
        Assert.Same(strip, binding.Apply(0, strip, default));
        Assert.Throws<InvalidDataException>(binding.Complete);
    }
}
