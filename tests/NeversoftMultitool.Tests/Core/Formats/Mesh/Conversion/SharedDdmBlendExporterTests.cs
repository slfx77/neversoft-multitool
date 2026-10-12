using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Tests.Core.Formats.Video;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Models.Export;
using ModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Exercises static-DDM admission and the real Shared writer boundary without starting Blender.</summary>
public sealed class SharedDdmBlendExporterTests
{
    /// <summary>Specialized source behavior is refused before dependency discovery or any writer activity.</summary>
    /// <param name="capability">The native feature that needs the retained legacy exporter.</param>
    [Theory]
    [InlineData("animation")]
    [InlineData("skin")]
    [InlineData("lit")]
    [InlineData("alpha")]
    [InlineData("blend")]
    [InlineData("material")]
    [InlineData("reflection")]
    public void NativeCapabilitiesNeverStartSharedWriter(string capability)
    {
        using var directory = new VideoConversionTestDirectory();
        var document = CreateDocument();
        switch (capability)
        {
            case "animation":
                document.Animations.Add(new ModelAnimation { Name = "native" });
                break;
            case "skin":
                document.Skeletons.Add(new ModelSkeleton { Name = "native" });
                break;
            case "lit":
                document.Materials[0].Unlit = false;
                break;
            case "alpha":
                document.Materials[0].AlphaMode = ModelAlphaMode.Blend;
                break;
            case "blend":
                document.Materials[0].NativeMetadata.Add(new DdmBlendRenderMetadata(1, 0, "pixel", 255, 255, 255, 255));
                break;
            case "material":
                document.Meshes[0].Primitives[0] = CopyPrimitive(document, materialIndex: 9);
                break;
            case "reflection":
                document.Nodes[0] = new ModelNode
                {
                    Name = "triangle", MeshIndex = 0, Transform = Matrix4x4.CreateScale(-1, 1, 1)
                };
                break;
        }
        var writer = new SharedDdmBlendWriterProbe();
        var exporter = new SharedDdmBlendExporter(writer, writer);

        Assert.False(exporter.TryExport(document, Request(directory.Path, TestContext.Current.CancellationToken), Helper(directory.Path), out var result));

        Assert.Null(result);
        Assert.Empty(writer.Calls);
        Assert.DoesNotContain(Directory.EnumerateFiles(directory.Path),
            static path => Path.GetExtension(path).Equals(".blend", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Malformed admitted triangle data propagates instead of silently selecting the legacy writer.</summary>
    /// <param name="incomplete">Whether the index list is incomplete rather than out of range.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MalformedTrianglesPropagateBeforeWriterActivity(bool incomplete)
    {
        using var directory = new VideoConversionTestDirectory();
        var document = CreateDocument();
        document.Meshes[0].Primitives[0] = CopyPrimitive(document, indices: incomplete ? [0, 1] : [0, 1, 9]);
        var writer = new SharedDdmBlendWriterProbe();

        Assert.Throws<InvalidDataException>(() => new SharedDdmBlendExporter(writer, writer).TryExport(
            document, Request(directory.Path, TestContext.Current.CancellationToken), Helper(directory.Path), out _));

        Assert.Empty(writer.Calls);
        Assert.DoesNotContain(Directory.EnumerateFiles(directory.Path),
            static path => Path.GetExtension(path).Equals(".blend", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Processing faults retain their original identity and cannot cause a second exporter to run.</summary>
    /// <param name="phase">The Shared processing phase that fails.</param>
    [Theory]
    [InlineData("preflight")]
    [InlineData("plan")]
    [InlineData("resolve")]
    [InlineData("write")]
    public void ProcessingFailureDoesNotBecomeProfileFallback(string phase)
    {
        using var directory = new VideoConversionTestDirectory();
        var original = new IOException("original writer failure");
        var writer = new SharedDdmBlendWriterProbe { FailurePhase = phase, Failure = original };

        var failure = Assert.Throws<IOException>(() => new SharedDdmBlendExporter(writer, writer).TryExport(
            CreateDocument(), Request(directory.Path, TestContext.Current.CancellationToken), Helper(directory.Path), out _));

        Assert.Same(original, failure);
        Assert.Equal(phase, writer.Calls[^1].Phase);
        Assert.Null(writer.WriteRequest);
    }

    /// <summary>Pre-cancellation does no writer work, and a writer's own cancellation retains the original token.</summary>
    [Fact]
    public async Task CancellationPreservesTokenAndDoesNotFallback()
    {
        using var directory = new VideoConversionTestDirectory();
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();
        var idle = new SharedDdmBlendWriterProbe();
        var failure = Assert.Throws<OperationCanceledException>(() => new SharedDdmBlendExporter(idle, idle).TryExport(
            CreateDocument(), Request(directory.Path, canceled.Token), Helper(directory.Path), out _));
        Assert.Equal(canceled.Token, failure.CancellationToken);
        Assert.Empty(idle.Calls);

        using var active = new CancellationTokenSource();
        var original = new OperationCanceledException("writer canceled", active.Token);
        var writer = new SharedDdmBlendWriterProbe { FailurePhase = "write", Failure = original };
        var propagated = Assert.Throws<OperationCanceledException>(() => new SharedDdmBlendExporter(writer, writer).TryExport(
            CreateDocument(), Request(directory.Path, active.Token), Helper(directory.Path), out _));
        Assert.Same(original, propagated);
        Assert.All(writer.Calls, call => Assert.Equal(active.Token, call.Token));
    }

    /// <summary>Complete fidelity refusal performs no write and leaves the legacy fallback decision explicit.</summary>
    /// <param name="outcome">The completed unsupported classification.</param>
    [Theory]
    [InlineData(ModelFidelityOutcome.Degraded)]
    [InlineData(ModelFidelityOutcome.Dropped)]
    public void UnsupportedResolvedFidelityRefusesBeforePublication(ModelFidelityOutcome outcome)
    {
        using var directory = new VideoConversionTestDirectory();
        var writer = new SharedDdmBlendWriterProbe
        {
            Fidelity = new ModelFidelityReport([new ModelFidelityRow(new SceneElementRef(SceneElementKind.Document),
                "fixture", outcome, "unsupported-fixture", "This source requires the compatibility writer.")])
        };

        Assert.False(new SharedDdmBlendExporter(writer, writer).TryExport(
            CreateDocument(), Request(directory.Path, TestContext.Current.CancellationToken), Helper(directory.Path), out var result));

        Assert.Null(result);
        Assert.Null(writer.WriteRequest);
        Assert.DoesNotContain(writer.Calls, static call => call.Phase == "write");
    }

    /// <summary>Publication preserves output naming, helper selection, accounting, tokens and reported numerical losses.</summary>
    [Fact]
    public void AdmittedWritePreservesOptionsAccountingBoundsAndSourceNormals()
    {
        using var directory = new VideoConversionTestDirectory();
        using var cancellation = new CancellationTokenSource();
        var document = CreateDocument();
        var originalVertices = document.Meshes[0].Primitives[0].Vertices.ToArray();
        var originalImage = document.Textures[0].PngBytes!.ToArray();
        var writer = new SharedDdmBlendWriterProbe
        {
            Fidelity = new ModelFidelityReport([new ModelFidelityRow(new SceneElementRef(SceneElementKind.Document),
                "stored-normal", ModelFidelityOutcome.Approximated, "normal-rounding", "Stored float normals are bounded.",
                new ModelFidelityBounds("normal direction", "degrees", 0.1, 0.025))])
        };
        var request = Request(directory.Path, cancellation.Token);
        var helper = Helper(directory.Path);

        Assert.True(new SharedDdmBlendExporter(writer, writer).TryExport(document, request, helper, out var result));

        Assert.NotNull(result);
        Assert.Equal(Path.Combine(directory.Path, "selected.blend"), Assert.Single(result.OutputPaths));
        Assert.Equal(1, result.Triangles);
        Assert.Equal(document.Materials.Count, result.MaterialCount);
        Assert.Equal(document.Textures.Count, result.TextureCount);
        Assert.NotNull(writer.PreflightOptions);
        Assert.Equal(helper, writer.PreflightOptions["blender"]);
        Assert.NotNull(writer.ConvertOptions);
        Assert.Equal("blend", writer.ConvertOptions.Format);
        Assert.Equal(1, writer.ConvertOptions.Scale);
        Assert.True(writer.ConvertOptions.Overwrite);
        Assert.All(writer.Calls, call => Assert.Equal(cancellation.Token, call.Token));
        Assert.NotNull(writer.WriteRequest);
        Assert.Equal(result.OutputPaths[0], writer.WriteRequest.OutputPath);
        Assert.NotSame(document, writer.Document);
        Assert.Equal(originalVertices, document.Meshes[0].Primitives[0].Vertices);
        Assert.Equal(originalImage, document.Textures[0].PngBytes);
        var warning = Assert.Single(result.Warnings);
        Assert.Contains("normal-rounding", warning, StringComparison.Ordinal);
        Assert.Contains("0.025", warning, StringComparison.Ordinal);
        Assert.Contains("0.1", warning, StringComparison.Ordinal);
        Assert.Contains("degrees", warning, StringComparison.Ordinal);
    }

    /// <summary>Creates one complete static source with nontrivial stored normals, UVs, colors and one opaque PNG.</summary>
    /// <returns>The independently authored DDM presentation document.</returns>
    internal static ModelDocument CreateDocument()
    {
        var document = new ModelDocument { Name = "ordinary", SourceKind = ModelSourceKind.Ddm, TriangleCount = 1, PreserveVertexNormals = true };
        var mesh = new ModelMesh { Name = "triangle" };
        mesh.Primitives.Add(new ModelPrimitive
        {
            Name = "surface", MaterialIndex = 0, Indices = [0, 1, 2],
            Vertices =
            [
                new ModelVertex(Vector3.Zero, Vector3.Normalize(new Vector3(0.1f, 0.2f, 1)), new Vector4(0.25f, 0.5f, 0.75f, 1), Vector2.Zero),
                new ModelVertex(Vector3.UnitX, Vector3.UnitZ, Vector4.One, Vector2.UnitX),
                new ModelVertex(Vector3.UnitY, Vector3.UnitZ, Vector4.One, Vector2.UnitY)
            ]
        });
        document.Meshes.Add(mesh);
        document.Nodes.Add(new ModelNode { Name = "triangle", MeshIndex = 0 });
        var scene = new ModelScene { Name = "ordinary" };
        scene.RootNodeIndices.Add(0);
        document.Scenes.Add(scene);
        document.Materials.Add(new RenderMaterial { Name = "opaque", TextureIndex = 0 });
        using var image = new Image<Rgba32>(1, 1, new Rgba32(64, 128, 192, 255));
        using var output = new MemoryStream();
        image.SaveAsPng(output);
        document.Textures.Add(new ModelTexture { Name = "pixel", PngBytes = output.ToArray() });
        return document;
    }

    /// <summary>Copies one primitive while changing only the boundary under test.</summary>
    /// <param name="document">The synthetic source containing one primitive.</param>
    /// <param name="materialIndex">An optional unsupported material index.</param>
    /// <param name="indices">Optional malformed triangle indices.</param>
    /// <returns>A primitive retaining the original vertices and all other ordinary semantics.</returns>
    private static ModelPrimitive CopyPrimitive(ModelDocument document, int? materialIndex = null, int[]? indices = null)
    {
        var source = document.Meshes[0].Primitives[0];
        return new ModelPrimitive
        {
            Name = source.Name, MaterialIndex = materialIndex ?? source.MaterialIndex,
            Vertices = source.Vertices, Indices = indices ?? source.Indices
        };
    }

    /// <summary>Creates the original application output policy with the owning test's token.</summary>
    /// <param name="directory">The exact selected output directory.</param>
    /// <param name="cancellationToken">The original processing token.</param>
    /// <returns>The unchanged NMT export request.</returns>
    private static MeshExportRequest Request(string directory, CancellationToken cancellationToken) => new()
    {
        OutputDirectory = directory, OutputStem = "selected", Format = MeshOutputFormat.Blend,
        BlenderHelperPath = "unused-request-path", CancellationToken = cancellationToken
    };

    /// <summary>Supplies an existing metadata-only helper fixture without starting a process.</summary>
    /// <param name="directory">The isolated output directory.</param>
    /// <returns>The exact caller-selected helper path recorded by the probe.</returns>
    private static string Helper(string directory)
    {
        var path = Path.Combine(directory, "explicit-blender");
        File.WriteAllBytes(path, [0]);
        return path;
    }
}
