using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using Shared = Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks original BinMesh packets against independently authored triangles and actual native admission.</summary>
public sealed class BinMeshNativePreviewTests
{
    private static readonly RwTriangle[] OneTriangle = [new(0, 1, 2, 0)];
    private static readonly int[] FirstBatch = [0, 1, 2];
    private static readonly int[] SecondBatch = [2, 1, 3];
    private static readonly int[] CyclicCorners = [1, 2, 0];

    /// <summary>Parsing retains original batch/material/index order and owns its values independently from the input bytes.</summary>
    /// <param name="flags">List or strip topology declared by the original payload.</param>
    [Theory]
    [InlineData(0u)]
    [InlineData(1u)]
    public void ParserRetainsOrderedIndependentBatches(uint flags)
    {
        var payload = BinMeshDffFixture.Payload(flags, (1, [0, 1, 2]), (0, [2, 1, 3]));
        Assert.True(RwBinMeshParser.TryParse(payload, out var parsed, out var reason, TestContext.Current.CancellationToken), reason);
        Assert.NotNull(parsed);
        Array.Clear(payload);
        Assert.Equal(flags, parsed.Flags);
        Assert.Equal(6, parsed.TotalIndexCount);
        Assert.Equal(2, parsed.Meshes.Count);
        Assert.Equal(1, parsed.Meshes[0].MaterialIndex);
        Assert.Equal(0, parsed.Meshes[1].MaterialIndex);
        Assert.Equal(FirstBatch, parsed.Meshes[0].Indices);
        Assert.Equal(SecondBatch, parsed.Meshes[1].Indices);
    }

    /// <summary>Malformed declarations cannot publish topology or replace the original compatibility geometry.</summary>
    /// <param name="kind">The independently altered extent, topology or unrepresentable source value.</param>
    [Theory]
    [InlineData("header")]
    [InlineData("mesh-count")]
    [InlineData("total-count")]
    [InlineData("batch-count")]
    [InlineData("truncated-index")]
    [InlineData("trailing-byte")]
    [InlineData("flags")]
    [InlineData("list-remainder")]
    [InlineData("material-overflow")]
    [InlineData("index-overflow")]
    public void MalformedPayloadRetainsCompatibility(string kind)
    {
        var payload = MalformedPayload(kind);
        Assert.False(RwBinMeshParser.TryParse(payload, out var parsed, out var reason, TestContext.Current.CancellationToken));
        Assert.Null(parsed);
        Assert.False(string.IsNullOrWhiteSpace(reason));
        var clump = RwDffFile.Parse(BinMeshDffFixture.Build(OneTriangle, [payload]));
        Assert.Equal(OneTriangle, Assert.Single(clump.Geometries).Triangles);
        AssertRejected(clump);
    }

    /// <summary>A canceled parse reports the original caller token and leaves the borrowed payload unchanged.</summary>
    [Fact]
    public void CanceledParserDoesNotPublishTopology()
    {
        var payload = BinMeshDffFixture.Payload(0, (0, [0, 1, 2]));
        var original = payload.ToArray();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.Cancel();
        var failure = Assert.Throws<OperationCanceledException>(() =>
            RwBinMeshParser.TryParse(payload, out _, out _, cancellation.Token));
        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(original, payload);
    }

    /// <summary>List and strip packets produce the same independently specified oriented triangles.</summary>
    /// <param name="strip">Whether the packet joins the square's two triangles into a strip.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CompleteListAndStripPreserveOrientedCorners(bool strip)
    {
        RwTriangle[] triangles = [new(0, 1, 2, 0), new(2, 1, 3, 0)];
        var payload = strip
            ? BinMeshDffFixture.Payload(1, (0, [0, 1, 2, 3]))
            : BinMeshDffFixture.Payload(0, (0, [0, 1, 2, 2, 1, 3]));
        var clump = RwDffFile.Parse(BinMeshDffFixture.Build(triangles, [payload]));
        var geometry = Assert.Single(clump.Geometries);
        Assert.NotNull(geometry.SourceBinMesh);
        var scene = Adapt(clump);
        Vector3[] expected = [Vector3.Zero, Vector3.UnitX, Vector3.UnitY,
            Vector3.UnitY, Vector3.UnitX, new(1, 1, 0)];
        Assert.Equal(expected, Corners(scene));
        Assert.Equal(triangles, geometry.Triangles);
        Assert.All(Assert.Single(Assert.Single(scene.Meshes).Primitives).Vertices,
            vertex => Assert.Equal(Vector3.UnitZ, vertex.Normal));
    }

    /// <summary>Degenerate strip indices still advance parity and never invent or remove a nondegenerate triangle.</summary>
    [Fact]
    public void DegenerateStripPreservesParityAcrossJoins()
    {
        RwTriangle[] triangles = [new(0, 1, 2, 0), new(3, 2, 0, 0), new(3, 0, 1, 0)];
        var payload = BinMeshDffFixture.Payload(1, (0, [0, 1, 2, 2, 3, 0, 1]));
        var clump = RwDffFile.Parse(BinMeshDffFixture.Build(triangles, [payload]));
        var scene = Adapt(clump);
        Vector3[] expected = [Vector3.Zero, Vector3.UnitX, Vector3.UnitY,
            new(1, 1, 0), Vector3.UnitY, Vector3.Zero,
            new(1, 1, 0), Vector3.Zero, Vector3.UnitX];
        Assert.Equal(expected, Corners(scene));
        Assert.Equal(triangles, clump.Geometries[0].Triangles);
    }

    /// <summary>Native draw order follows the source batches and cyclic corners while retaining each original material identity.</summary>
    [Fact]
    public void BatchOrderAndCyclicWindingRetainMaterialIdentity()
    {
        RwTriangle[] triangles = [new(0, 1, 2, 0), new(2, 1, 3, 1)];
        var payload = BinMeshDffFixture.Payload(0, (1, [2, 1, 3]), (0, [1, 2, 0]));
        var clump = RwDffFile.Parse(BinMeshDffFixture.Build(triangles, [payload]));
        var scene = Adapt(clump);
        var primitives = Assert.Single(scene.Meshes).Primitives;
        Assert.Equal(2, primitives.Count);
        Assert.Equal(new Vector4(64 / 255f, 80 / 255f, 96 / 255f, 1),
            scene.Materials[Assert.IsType<int>(primitives[0].MaterialIndex)].BaseColor);
        Assert.Equal(new Vector4(16 / 255f, 32 / 255f, 48 / 255f, 1),
            scene.Materials[Assert.IsType<int>(primitives[1].MaterialIndex)].BaseColor);
        Vector3[] expected = [Vector3.UnitY, Vector3.UnitX, new(1, 1, 0),
            Vector3.UnitX, Vector3.UnitY, Vector3.Zero];
        Assert.Equal(expected, Corners(scene));
        Assert.Equal(triangles, clump.Geometries[0].Triangles);
    }

    /// <summary>Orientation, geometry domain, material identity and triangle multiplicity remain source obligations.</summary>
    /// <param name="kind">The independently authored mismatch between geometry and draw packets.</param>
    [Theory]
    [InlineData("reverse")]
    [InlineData("material")]
    [InlineData("vertex")]
    [InlineData("missing")]
    [InlineData("multiplicity")]
    public void TopologyMismatchRetainsOriginalGeometry(string kind)
    {
        RwTriangle[] triangles = kind is "missing" or "multiplicity"
            ? [new(0, 1, 2, 0), new(2, 1, 3, 0)] : OneTriangle;
        var payload = kind switch
        {
            "reverse" => BinMeshDffFixture.Payload(0, (0, [0, 2, 1])),
            "material" => BinMeshDffFixture.Payload(0, (1, [0, 1, 2])),
            "vertex" => BinMeshDffFixture.Payload(0, (0, [0, 1, 4])),
            "missing" => BinMeshDffFixture.Payload(0, (0, [0, 1, 2])),
            "multiplicity" => BinMeshDffFixture.Payload(0, (0, [0, 1, 2, 0, 1, 2])),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        var clump = RwDffFile.Parse(BinMeshDffFixture.Build(triangles, [payload]));
        Assert.Equal(triangles, Assert.Single(clump.Geometries).Triangles);
        AssertRejected(clump, parsedRefusal: false);
    }

    /// <summary>Duplicate declarations cannot disappear merely because they are byte-identical or occupy separate extensions.</summary>
    /// <param name="separateExtensions">Whether the duplicate is in a second geometry extension.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DuplicatePluginsRetainCompatibility(bool separateExtensions)
    {
        var payload = BinMeshDffFixture.Payload(0, (0, [0, 1, 2]));
        var clump = RwDffFile.Parse(BinMeshDffFixture.Build(OneTriangle, [payload, payload], separateExtensions));
        Assert.Equal(OneTriangle, Assert.Single(clump.Geometries).Triangles);
        AssertRejected(clump);
    }

    /// <summary>Cancellation at the exposed topology boundary leaves the parsed original evidence and geometry available for retry.</summary>
    [Fact]
    public void CanceledTopologyCanRetryOriginalEvidence()
    {
        var payload = BinMeshDffFixture.Payload(0, (0, [0, 1, 2]));
        var clump = RwDffFile.Parse(BinMeshDffFixture.Build(OneTriangle, [payload]));
        var geometry = Assert.Single(clump.Geometries);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.Cancel();
        var failure = Assert.Throws<OperationCanceledException>(() =>
            RwBinMeshTopology.TryMap(geometry, out _, out _, cancellation.Token));
        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(OneTriangle, geometry.Triangles);
        Assert.Equal(FirstBatch, Assert.Single(geometry.SourceBinMesh!.Meshes).Indices);
        Assert.Equal(3, Corners(Adapt(clump)).Length);
    }

    /// <summary>Skinned draw ordering changes only indices, retaining the source vertex/influence correspondence and compatibility document.</summary>
    /// <param name="strip">Whether the original cyclic triangle is a strip or list batch.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SkinnedSourceOrderKeepsOriginalInfluences(bool strip)
    {
        var original = SkinnedDffFixture.Build();
        var baselineSource = SkinnedDffFixture.Prepare(original);
        Assert.True(DffSkinnedSceneAdapter.TryAdaptForNativePreview(baselineSource, "synthetic/skin.dff",
            out var baseline, out var baselineReason, TestContext.Current.CancellationToken), baselineReason);
        Assert.NotNull(baseline);
        var payload = BinMeshDffFixture.Payload(strip ? 1u : 0u, (0, [1, 2, 0]));
        var source = SkinnedDffFixture.Prepare(BinMeshDffFixture.AddToGeometry(original, payload));
        var originalIndices = source.Meshes[0].Primitives[0].Indices.ToArray();
        var originalVertices = source.Meshes[0].Primitives[0].Vertices.ToArray();

        Assert.True(DffSkinnedSceneAdapter.TryAdaptForNativePreview(source, "synthetic/skin.dff",
            out var scene, out var reason, TestContext.Current.CancellationToken), reason);

        Assert.NotNull(scene);
        var expected = Assert.Single(Assert.Single(baseline.Meshes).Primitives);
        var actual = Assert.Single(Assert.Single(scene.Meshes).Primitives);
        Assert.Equal(CyclicCorners, actual.Indices);
        Assert.Equal(expected.Vertices, actual.Vertices);
        Assert.NotNull(expected.SkinInfluences);
        Assert.NotNull(actual.SkinInfluences);
        Assert.Equal(expected.SkinInfluences.JointIndices, actual.SkinInfluences.JointIndices);
        Assert.Equal(expected.SkinInfluences.Weights, actual.SkinInfluences.Weights);
        Assert.Equal(originalIndices, source.Meshes[0].Primitives[0].Indices);
        Assert.Equal(originalVertices, source.Meshes[0].Primitives[0].Vertices);
    }

    /// <summary>Repeated source material batches are not silently merged into one native draw.</summary>
    [Fact]
    public void RepeatedMaterialBatchesKeepCompatibility()
    {
        RwTriangle[] triangles = [new(0, 1, 2, 0), new(2, 1, 3, 0)];
        var payload = BinMeshDffFixture.Payload(0, (0, [0, 1, 2]), (0, [2, 1, 3]));
        var clump = RwDffFile.Parse(BinMeshDffFixture.Build(triangles, [payload]));
        Assert.True(RwBinMeshTopology.TryMap(clump.Geometries[0], out _, out var reason, TestContext.Current.CancellationToken), reason);
        Assert.Equal(2, clump.Geometries[0].SourceBinMesh!.Meshes.Count);
        AssertRejected(clump, parsedRefusal: false);
    }

    /// <summary>Original alpha blocks reordered multiple draws, but one draw and unused blended materials remain admissible.</summary>
    /// <param name="kind">An active blended draw, unused blended material, or multiple used draws including blending.</param>
    [Theory]
    [InlineData("single")]
    [InlineData("unused")]
    [InlineData("multiple")]
    public void BlendedSourceRespectsActualDrawBoundary(string kind)
    {
        RwTriangle[] triangles = kind == "multiple" ? [new(0, 1, 2, 0), new(2, 1, 3, 1)] : OneTriangle;
        var blendedMaterial = kind == "single" ? 0 : 1;
        var baseline = RwDffFile.Parse(BinMeshDffFixture.Build(triangles, [], blendedMaterial: blendedMaterial));
        Assert.Contains(Adapt(baseline).Materials, material => material.AlphaMode == Shared.SceneAlphaMode.Blend);
        var payload = kind == "multiple"
            ? BinMeshDffFixture.Payload(0, (0, [0, 1, 2]), (1, [2, 1, 3]))
            : BinMeshDffFixture.Payload(0, (0, [0, 1, 2]));
        var clump = RwDffFile.Parse(BinMeshDffFixture.Build(triangles, [payload], blendedMaterial: blendedMaterial));
        if (kind == "multiple")
        {
            AssertRejected(clump, parsedRefusal: false);
        }
        else
        {
            var scene = Adapt(clump);
            var primitive = Assert.Single(Assert.Single(scene.Meshes).Primitives);
            Assert.Equal(kind == "single" ? Shared.SceneAlphaMode.Blend : Shared.SceneAlphaMode.Opaque,
                scene.Materials[Assert.IsType<int>(primitive.MaterialIndex)].AlphaMode);
        }
    }

    /// <summary>Creates malformed packets by editing source declarations independently from the parser.</summary>
    /// <param name="kind">The one malformed declaration to encode.</param><returns>The original malformed bytes.</returns>
    private static byte[] MalformedPayload(string kind)
    {
        var payload = BinMeshDffFixture.Payload(0, (0, [0, 1, 2]));
        switch (kind)
        {
            case "header": return payload[..11];
            case "truncated-index": return payload[..^1];
            case "trailing-byte": return [.. payload, 0];
            case "list-remainder": return BinMeshDffFixture.Payload(0, (0, [0, 1]));
            case "mesh-count": BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), uint.MaxValue); break;
            case "total-count": BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(8), 4); break;
            case "batch-count": BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(12), uint.MaxValue); break;
            case "flags": BinaryPrimitives.WriteUInt32LittleEndian(payload, 2); break;
            case "material-overflow": BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(16), uint.MaxValue); break;
            case "index-overflow": BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(20), uint.MaxValue); break;
            default: throw new ArgumentOutOfRangeException(nameof(kind));
        }
        return payload;
    }

    /// <summary>Requires the actual prepared-source adapter to preserve compatibility for unsupported evidence.</summary>
    /// <param name="clump">The original parsed declaration whose geometry remains usable by the compatibility writer.</param>
    /// <param name="parsedRefusal">Whether syntax alone rejects the declaration before native topology validation.</param>
    private static void AssertRejected(RwDffClump clump, bool parsedRefusal = true)
    {
        if (parsedRefusal)
        {
            Assert.False(string.IsNullOrWhiteSpace(clump.NativePreviewUnsupportedReason));
        }
        else
        {
            Assert.Null(clump.NativePreviewUnsupportedReason);
            Assert.NotNull(Assert.Single(clump.Geometries).SourceBinMesh);
        }
        var source = BinMeshDffFixture.Prepare(clump);
        Assert.False(DdmNeutralSceneAdapter.TryAdaptStaticDffForNativePreview(source, "synthetic/binmesh.dff",
            out var scene, out var reason, TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    /// <summary>Requires successful native admission from the application's actual normalized source document.</summary>
    /// <param name="clump">The complete original source with independently checked BinMesh evidence.</param>
    /// <returns>The immutable native scene.</returns>
    private static Shared.ModelDocument Adapt(RwDffClump clump)
    {
        Assert.Null(clump.NativePreviewUnsupportedReason);
        Assert.True(DdmNeutralSceneAdapter.TryAdaptStaticDffForNativePreview(BinMeshDffFixture.Prepare(clump),
            "synthetic/binmesh.dff", out var scene, out var reason, TestContext.Current.CancellationToken), reason);
        Assert.NotNull(scene);
        return scene;
    }

    /// <summary>Reads emitted corner positions in primitive/index order without reconstructing triangle topology.</summary>
    /// <param name="scene">The admitted immutable scene.</param><returns>Its actual ordered draw corners.</returns>
    private static Vector3[] Corners(Shared.ModelDocument scene)
        => scene.Meshes.SelectMany(mesh => mesh.Primitives)
            .SelectMany(primitive => primitive.Indices.Select(index => primitive.Vertices[index].Position)).ToArray();
}
