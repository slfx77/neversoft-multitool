using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using Slfx77.Multitool.Core.Models;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Original Foundry WORLD draws, with the complete GS material program retained alongside each scene material.</summary>
internal sealed class RwBspNativeScene
{
    private static readonly SceneAlphaTest WorldAlphaTest = new(SceneCompareFunction.Greater, 0, rawReference: 0);
    private static readonly SceneDrawOrder WorldDrawOrder = new(0, SceneDrawSort.Authored);

    private RwBspNativeScene(SharedDocument scene, List<RwBspDrawBatch> batches,
        IReadOnlyList<RwBspMaterialProgram> materials)
    {
        Scene = scene;
        Batches = batches.AsReadOnly();
        Materials = materials;
    }

    internal SharedDocument Scene { get; }
    /// <summary>One sector/BinMesh command per primitive in the sole scene mesh, in original source submission order.</summary>
    internal IReadOnlyList<RwBspDrawBatch> Batches { get; }
    /// <summary>Exact AF01 state in material index order, with every program qualified for the WORLD pipeline.</summary>
    internal IReadOnlyList<RwBspMaterialProgram> Materials { get; }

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
        try
        {
            var buckets = source.LoadedDraws ?? source.PrepareDrawGeometry(token)
                .OrderVisibleSectors(Enumerable.Range(0, visibility.SectorCount), token);
            var programs = RwBspMaterialProgram.Prepare(source, token);
            var textures = new RwBspSceneTextures();
            var materials = new SceneMaterial[programs.Count];
            for (var i = 0; i < programs.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                materials[i] = MakeMaterial(programs[i], textures, token);
            }
            var batches = new List<RwBspDrawBatch>();
            var primitives = new List<ScenePrimitive>();
            foreach (var bucket in buckets)
            {
                foreach (var batch in bucket.Batches)
                {
                    if (batch.TriangleCorners.IsEmpty)
                        throw new InvalidDataException($"Foundry sector {batch.SectorIndex}, batch {batch.BatchIndex} has no drawable triangles.");
                    primitives.Add(RwBspScenePrimitive.Create(batch, token));
                    batches.Add(batch);
                }
            }
            var scene = new SharedDocument("BSP", document.Name, [new SceneDefinition(level.DisplayName, [0])],
                [new SceneNode(level.DisplayName, Matrix4x4.Identity, meshIndex: 0)],
                [new SceneMesh(level.DisplayName, primitives)], materials, textures.Images, textures.Samplers,
                sourceIdentity: sourceIdentity);
            SceneValidation.ValidateStructure(scene, token);
            prepared = new RwBspNativeScene(scene, batches, programs);
            reason = null;
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
        {
            reason = ex.Message;
            return false;
        }
    }

    private static SceneMaterial MakeMaterial(RwBspMaterialProgram program, RwBspSceneTextures textures, CancellationToken token)
    {
        if (program.UnsupportedReason is not null || program.Queue is not { } queue)
        {
            throw new InvalidDataException(program.UnsupportedReason ?? $"Missing WORLD draw state at material {program.MaterialIndex}.");
        }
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
