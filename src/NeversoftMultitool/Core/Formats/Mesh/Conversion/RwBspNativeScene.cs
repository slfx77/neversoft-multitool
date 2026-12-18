using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Original Foundry WORLD draws and GS material programs in source order.</summary>
internal sealed class RwBspNativeScene
{
    private static readonly SceneAlphaTest WorldAlphaTest = new(SceneCompareFunction.Greater, 0, rawReference: 0);
    private static readonly SceneDrawOrder WorldDrawOrder = new(0, SceneDrawSort.Authored);
    private readonly RwBspStaticVisibility _visibility;
    private readonly (string Name, string DisplayName, string SourceIdentity) _identity;

    private RwBspNativeScene((string Name, string DisplayName, string SourceIdentity) identity, List<RwBspDrawBatch> batches,
        IReadOnlyList<RwBspMaterialProgram> materials, RwBspStaticVisibility visibility, RwBspGsDepth depth,
        IReadOnlyList<RwBspStartupDraw> startupDraws)
    {
        _identity = identity;
        Batches = batches.AsReadOnly();
        Materials = materials;
        StartupDraws = startupDraws;
        _visibility = visibility;
        Depth = depth;
    }

    /// <summary>One sector/BinMesh command per draw, in original source submission order.</summary>
    internal IReadOnlyList<RwBspDrawBatch> Batches { get; }
    /// <summary>Exact AF01 state in material index order, with every program qualified for the WORLD pipeline.</summary>
    internal IReadOnlyList<RwBspMaterialProgram> Materials { get; }
    internal IReadOnlyList<RwBspStartupDraw> StartupDraws { get; }
    internal RwBspGsDepth Depth { get; }

    /// <summary>Indices into the prepared mesh for one camera in the original WORLD coordinates.</summary>
    internal IReadOnlyList<int> VisiblePrimitiveIndices(CameraFrame camera, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(camera);
        return VisiblePrimitiveIndices(camera.ViewProjection, token);
    }

    internal IReadOnlyList<int> VisiblePrimitiveIndices(Matrix4x4 viewProjection, CancellationToken token)
    {
        var visibleSectors = _visibility.VisibleSectors(viewProjection, token).ToHashSet();
        var indices = new List<int>();
        // The chain always calls its visible leaves in source order. Filtering the full material flush
        // therefore preserves both material phases and sector FIFO without rebuilding the uploaded mesh.
        for (var index = 0; index < Batches.Count; index++)
        {
            if (visibleSectors.Contains(Batches[index].SectorIndex))
                indices.Add(index);
        }

        return indices.AsReadOnly();
    }

    internal static bool TryPrepare(ModelDocument document, string sourceIdentity,
        [NotNullWhen(true)] out RwBspNativeScene? prepared, out string? reason, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceIdentity);
        token.ThrowIfCancellationRequested();
        prepared = null;
        var level = document.NativeMetadata.OfType<Thps3Ps2LevelCompositionMetadata>().FirstOrDefault();
        if (document.NativeSource is not RenderWareBspNativeSource { Sky: null } source ||
            level is null || !RenderWareBspNativeSource.IsFoundryLoad(level.LevelAssetPath, level.SkyAssetPath))
        {
            reason = "WORLD draw preparation requires the original Foundry level selected by its THPS3 PS2 load script.";
            return false;
        }
        if (source.World.StaticVisibility is not { } visibility)
        {
            reason = "The original Foundry sector callback order is unavailable.";
            return false;
        }

        if (RwBspGsDepth.FromFoundryClipDistances(level.ClipDistances) is not { } depth)
        {
            reason = "The original Foundry camera's 16-bit depth projection requires the scripted clipping distances.";
            return false;
        }

        try
        {
            var buckets = source.LoadedDraws ?? source.PrepareDrawGeometry(token)
                .OrderVisibleSectors(source.PresentSectors(visibility.SectorCount), token);
            var programs = RwBspMaterialProgram.Prepare(source, token);
            foreach (var program in programs)
            {
                token.ThrowIfCancellationRequested();
                if (program.UnsupportedReason is not null || program.Queue is null)
                    throw new InvalidDataException(program.UnsupportedReason ?? $"Missing WORLD draw state at material {program.MaterialIndex}.");
            }
            var batches = new List<RwBspDrawBatch>();
            var validatedSectors = new HashSet<int>();
            foreach (var bucket in buckets)
            {
                foreach (var batch in bucket.Batches)
                {
                    token.ThrowIfCancellationRequested();
                    if (batch.TriangleCorners.IsEmpty)
                        throw new InvalidDataException($"Foundry sector {batch.SectorIndex}, batch {batch.BatchIndex} has no drawable triangles.");
                    if (validatedSectors.Add(batch.SectorIndex))
                    {
                        if (!batch.Sector.UsesDefaultMaterialPipeline || batch.Sector.MatListWindowBase != 0)
                            throw new InvalidDataException($"Foundry sector {batch.SectorIndex} uses an unsupported material pipeline.");
                        RwBspScenePrimitive.ValidateChannels(batch);
                    }
                    batches.Add(batch);
                }
            }
            if (batches.Count == 0)
                throw new InvalidDataException("The selected Foundry WORLD has no drawable batches.");

            prepared = new RwBspNativeScene((document.Name, level.DisplayName, sourceIdentity), batches, programs,
                visibility, depth, RwBspStartupDraw.Prepare(source, token));
            reason = null;
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
        {
            reason = ex.Message;
            return false;
        }
    }

    /// <summary>Copies the original vertex streams into a Shared inspection document on request.</summary>
    internal SharedDocument BuildInspectionScene(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var textures = new RwBspSceneTextures();
        var materials = Materials.Select(program => MakeMaterial(program, textures, token)).ToArray();
        var primitives = Batches.Select(batch => RwBspScenePrimitive.Create(batch, token)).ToArray();
        var (name, display, identity) = _identity;
        var scene = new SharedDocument("BSP", name, [new SceneDefinition(display, [0])],
            [new SceneNode(display, Matrix4x4.Identity, meshIndex: 0)],
            [new SceneMesh(display, primitives)], materials, textures.Images, textures.Samplers,
            sourceIdentity: identity);
        SceneValidation.ValidateStructure(scene, token);
        return scene;
    }

    private static SceneMaterial MakeMaterial(RwBspMaterialProgram program, RwBspSceneTextures textures, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var queue = program.Queue!;
        var original = program.Material;
        // The portable alpha classification cannot represent the original integer GS blend equation.
        var alpha = program.Rgb switch
        {
            RwBspColorEquation.SourceColor => SceneAlphaMode.Mask,
            RwBspColorEquation.SourceOver or RwBspColorEquation.SubtractFixed => SceneAlphaMode.Blend,
            RwBspColorEquation.AddFixed => SceneAlphaMode.Additive,
            _ => throw new InvalidDataException(program.UnsupportedReason ?? $"Missing WORLD blend equation at material {program.MaterialIndex}.")
        };
        SceneTextureBinding? binding = null;
        if (original.TextureName is { Length: > 0 })
        {
            if (program.Raster is null || program.Sampler is null)
                throw new InvalidDataException(program.UnsupportedReason ?? $"Missing WORLD raster for '{original.TextureName}'.");
            binding = textures.Bind(program.Raster, program.Sampler, token);
        }
        return new SceneMaterial(original.TextureName ?? $"material_{program.MaterialIndex}",
            new Vector4(original.R, original.G, original.B, original.A) / 255f, binding,
            alpha, alphaCutoff: 0.5f / 255f, unlit: true)
        {
            RenderState = new SceneRenderState(
                alphaTest: WorldAlphaTest,
                depth: new SceneDepthState(test: true, write: !queue.MasksDepthWrites,
                    compare: SceneCompareFunction.GreaterEqual),
                drawOrder: WorldDrawOrder)
        };
    }
}
