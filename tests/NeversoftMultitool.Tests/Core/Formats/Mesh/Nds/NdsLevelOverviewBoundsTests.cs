// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Nds;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Nds;

public sealed class NdsLevelOverviewBoundsTests(TestPaths paths)
{
    [CorpusFact]
    public void AlcatrazUsesThePlayableSurfaceInViewerCoordinates()
    {
        var path = paths.FindSampleFile("Tony Hawk's American Sk8land (2005-10-1, DS - Final)",
            "Tony Hawk's American Sk8land (USA).nds");
        Assert.SkipWhen(path is null, "The American Sk8land cartridge is unavailable.");
        using var cart = ArchiveFileSystem.TryOpen(path);
        Assert.NotNull(cart);
        var gobEntry = cart.FindByPath("vvobj/generated/gob/main.gob");
        Assert.NotNull(gobEntry);
        using var gob = cart.TryOpenNested(gobEntry);
        Assert.NotNull(gob);
        var entry = gob.FindByPath("Level_Alcatraz_Collision.lwc");
        Assert.NotNull(entry);
        Assert.True(NdsCollisionFile.TryParse(gob.ReadEntry(entry), out var collision));

        var bounds = NdsCollisionWriter.MeasureSurfaceBounds(collision, TestContext.Current.CancellationToken);
        Assert.NotNull(bounds);
        Assert.Equal(new Vector3(-69.3125f, -45.34375f, -141.96875f), bounds.Minimum);
        Assert.Equal(new Vector3(143.125f, 17.25f, 159.78125f), bounds.Maximum);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnlyNondegenerateSolidFacesContributeToFraming(bool includeSurface)
    {
        var collision = CreateCollision(includeSurface);
        var bounds = NdsCollisionWriter.MeasureSurfaceBounds(collision, TestContext.Current.CancellationToken);
        if (includeSurface)
        {
            Assert.NotNull(bounds);
            Assert.Equal(new Vector3(0, 0, -3), bounds.Minimum);
            Assert.Equal(new Vector3(2, 1, 0), bounds.Maximum);
        }
        else
        {
            Assert.Null(bounds);
        }
    }

    private static NdsCollisionFile CreateCollision(bool includeSurface)
    {
        (short X, short Y, short Z)[] vertices =
        [
            (0, 0, 0), (64, 0, 0), (0, 96, 32),
            (-512, 0, 0), (0, -512, 0), (0, 0, -512), // Volume vertices.
            (256, 256, 256), (512, 512, 512),             // Collinear with vertex 0.
            (32000, 32000, 32000)                         // Unreferenced.
        ];
        var faceCount = includeSurface ? 3 : 2;
        const int vertexOffset = 28;
        var faceOffset = (vertexOffset + vertices.Length * 6 + 3) & ~3;
        var edgeOffset = (faceOffset + faceCount * 10 + 3) & ~3;
        var data = new byte[edgeOffset];
        using var stream = new MemoryStream(data);
        using var writer = new BinaryWriter(stream);
        writer.Write("LWC"u8);
        writer.Write((byte)1);
        writer.Write(vertices.Length);
        writer.Write(vertexOffset);
        writer.Write(faceCount);
        writer.Write(faceOffset);
        writer.Write(0);
        writer.Write(edgeOffset);
        foreach (var (x, y, z) in vertices)
        {
            writer.Write(x);
            writer.Write(y);
            writer.Write(z);
        }
        stream.Position = faceOffset;
        WriteFace(3, 4, 5, 1);
        WriteFace(0, 6, 7, 0);
        if (includeSurface) WriteFace(0, 1, 2, 0);
        Assert.True(NdsCollisionFile.TryParse(data, out var collision));
        return collision;

        void WriteFace(ushort a, ushort b, ushort c, ushort tag)
        {
            writer.Write(a);
            writer.Write(b);
            writer.Write(c);
            writer.Write(tag);
            writer.Write((ushort)0);
        }
    }
}
