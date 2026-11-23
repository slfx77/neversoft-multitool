// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Models.Sources;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;

public sealed class PsxModelSourceReaderTests
{
    [Fact]
    public async Task AFlatQuadKeepsItsSourcePerimeterAndDrawDiagonal()
    {
        var data = FlatQuad();
        using var input = new MemoryStream(data, writable: false);
        await using var folder = new FolderAssetSource(Path.GetTempPath());
        // The reader identifies the original bytes even when the selected item has no PSX suffix.
        var reference = new AssetReference(folder.Id, "quad");
        var entry = new AssetEntry(reference, data.Length);
        var item = new ModelSourceItem(folder, entry);
        var reader = new PsxModelSourceReader();
        var candidate = new ModelSourceCandidate(entry, data, isComplete: true);
        Assert.Equal(ModelProbeKind.Supported, reader.Probe(candidate).Kind);
        await using var cache = new EmptyCache();
        var context = new ModelReadContext(item, input, cache, ModelNativeDetail.Metadata,
            purpose: ModelReadPurpose.Inspection,
            companionResolver: (_, _, _) => throw new InvalidOperationException("This bank has no external textures."));

        var result = reader.Read(item, context, TestContext.Current.CancellationToken);

        Assert.True(input.CanRead);
        Assert.Equal(reference, result.Coverage.Source);
        var primitive = Assert.Single(Assert.Single(result.Document.Meshes).Primitives);
        var topology = Assert.IsType<SceneFaceList>(primitive.Faces);
        var points = Assert.IsType<ScenePointIndices>(primitive.PointIndices);
        Assert.Equal(4, points.PointCount);
        Assert.Equal([4], topology.FaceSizes);
        Assert.Equal([0, 1, 3, 2], topology.CornerIndices.Select(i => points.Values[i]));
        Assert.Equal([0, 1, 2, 1, 3, 2], primitive.Indices.Select(i => points.Values[i]));
        Assert.Empty(result.Document.Images);
    }

    [Fact]
    public void ARecognizableHeaderCannotDeclareMoreMeshesThanThereArePointers()
    {
        var data = FlatQuad();
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(48), uint.MaxValue);
        Assert.Throws<InvalidDataException>(() =>
            PsxStaticBankLayout.Read(data, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(0x00020003u)]
    [InlineData(0x00020006u)]
    public void UnsupportedVersionsStillRequireAnObjectDirectory(uint version)
    {
        var data = FlatQuad();
        BinaryPrimitives.WriteUInt32LittleEndian(data, version);
        var entry = new AssetEntry(new AssetReference("source", "model"), data.Length);
        var reader = new PsxModelSourceReader();
        Assert.Equal(ModelProbeKind.Unsupported, reader.Probe(new ModelSourceCandidate(entry, data, true)).Kind);

        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 16); // Inside the first object record.
        Assert.Equal(ModelProbeKind.NotAModel, reader.Probe(new ModelSourceCandidate(entry, data, true)).Kind);
    }

    // One v4 object and mesh, four ordinary source points, a face normal and one flat GPU packet.
    internal static byte[] FlatQuad()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0x00020004u);
        writer.Write(140u); // Metadata starts immediately after the face.
        writer.Write(1u);
        writer.Write(new byte[36]);
        writer.Write(1u);
        writer.Write(56u); // First mesh.
        writer.Write((ushort)8);
        writer.Write((ushort)4);
        writer.Write((ushort)1);
        writer.Write((ushort)1);
        writer.Write(new byte[16]); // Bounds.
        writer.Write(short.MaxValue);
        writer.Write(ushort.MaxValue); // End of LOD chain.
        WriteVector(0, 0, 0);
        WriteVector(9, 0, 0);
        WriteVector(0, 9, 0);
        WriteVector(9, 9, 0);
        WriteVector(0, 0, 4096);
        writer.Write((ushort)0); // Opaque untextured quad.
        writer.Write((ushort)16);
        writer.Write(new byte[] { 0, 1, 2, 3, 80, 160, 240, 0x28 });
        writer.Write(0u); // Normal index and collision flags.
        writer.Write(uint.MaxValue); // End of tagged chunks.
        writer.Write(0x12345678u); // Mesh name.
        writer.Write(new byte[16]); // No named textures, CLUTs or images.
        return stream.ToArray();

        void WriteVector(short x, short y, short z)
        {
            writer.Write(x);
            writer.Write(y);
            writer.Write(z);
            writer.Write((ushort)0);
        }
    }

    private sealed class EmptyCache : IModelReadCacheScope
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
