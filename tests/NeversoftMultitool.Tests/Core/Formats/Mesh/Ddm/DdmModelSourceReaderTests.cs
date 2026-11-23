using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Ddm;
using NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Models.Sources;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ddm;

public sealed class DdmModelSourceReaderTests
{
    [Theory]
    [InlineData(ModelNativeDetail.Metadata)]
    [InlineData(ModelNativeDetail.Full)]
    public async Task InspectionReadsTheBorrowedSourceAndPreservesAuthoredTriangleAttributes(ModelNativeDetail detail)
    {
        var data = DdmObservedParserFixtureSource.CreateDdm("triangle", [0, 1, 2, 0, 0, 1, 2]);
        // Object table and header, one material, then a 36-byte vertex with D3DCOLOR at +24 and UV at +28.
        const int firstVertex = 20 + 136 + 152;
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(firstVertex + 24), 0x7F402010u);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(firstVertex + 28), -0.5f);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(firstVertex + 32), 1.75f);
        using var input = new MemoryStream(data, writable: false);
        await using var source = new FolderAssetSource(Path.GetTempPath());
        var reference = new AssetReference(source.Id, "borrowed/triangle.ddm");
        var item = new ModelSourceItem(source, new AssetEntry(reference, data.Length));
        await using var cache = new EmptyCache();
        var context = new ModelReadContext(item, input, cache, detail, purpose: ModelReadPurpose.Inspection,
            companionResolver: (_, _, _) => throw new InvalidOperationException("No_Texture_Map has no DDX dependency."));
        var reader = new DdmModelSourceReader();

        Assert.True(reader.SupportsInspectionWithoutPixelDecoding);
        var result = reader.Read(item, context, TestContext.Current.CancellationToken);
        Assert.True(input.CanRead);
        Assert.Equal(reference, result.Coverage.Source);
        string[] declaredKinds = ["ddm.file-header", "ddm.file-layout", "ddm.object", "ddm.vertices",
            "ddm.indices", "ddm.material", "ddm.split"];
        Assert.Equal(declaredKinds.Order(StringComparer.Ordinal),
            result.Coverage.Elements.Select(element => element.Kind).Order(StringComparer.Ordinal));
        var layout = Assert.Single(result.Document.NativeStates, state => state.Kind == "nmt.ddm.file");
        Assert.Equal(detail == ModelNativeDetail.Full, layout.HasRawContent);
        if (detail == ModelNativeDetail.Full) Assert.Equal(data, layout.CopyRawContent());
        var mesh = Assert.Single(result.Document.Meshes);
        var node = Assert.Single(result.Document.Nodes);
        Assert.Equal(0, node.MeshIndex);
        var primitive = Assert.Single(mesh.Primitives);
        Assert.Equal([0, 1, 2, 2, 1, 0, 0, 1, 2], primitive.Indices);
        Assert.Equal(["opaque"], result.Document.Materials.Select(material => material.Name));
        Assert.Equal(0, primitive.MaterialIndex);
        Assert.Equal([Vector3.Zero, new(2, 0, 0), new(0, 2, 0)], primitive.Vertices.Select(v => v.Position));
        Assert.Equal(new Vector2(-0.5f, 1.75f), primitive.Vertices[0].TexCoord);
        var sourceColor = new Vector4(64, 32, 16, 127) / 255f;
        Assert.InRange(Vector4.Distance(sourceColor, primitive.Vertices[0].Color), 0f, 1e-6f);
    }

    private sealed class EmptyCache : IModelReadCacheScope
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
