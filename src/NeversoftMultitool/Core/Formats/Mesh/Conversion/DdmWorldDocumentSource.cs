using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using Slfx77.Multitool.Core.Maps;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Models.Composition;
using Slfx77.Multitool.Core.Presentation;
using Slfx77.Multitool.Core.Worlds;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Adapts an admitted placed-DDM document to Shared's native world catalog and reusable model content.</summary>
/// <remarks>
/// Geometry and hierarchy are copied once from the parser; instances retain original node indices and composed
/// transforms. Coordinates remain the parser's Y-up preview coordinates, with unknown physical units. Returned
/// presentations borrow this source's input lifetime. The caller must drain their host/presenter before disposing
/// this source; source cancellation invalidates admission without releasing the retained input.
/// </remarks>
internal sealed class DdmWorldDocumentSource : IWorldDocumentSource, IWorldSceneContentProvider, IAsyncDisposable
{
    private const string GroupId = "ddm-scenes";
    private readonly WorldCatalog _catalog;
    private readonly Dictionary<string, SharedModelDocument> _models;
    private readonly Dictionary<WorldEntry, WorldScenePresentation> _presentations = [];
    private readonly Dictionary<WorldEntry, HashSet<int>> _sceneNodes = [];
    private readonly Dictionary<WorldEntry, int> _sceneIndices = [];
    private readonly MediaInputOwner _owner;
    private readonly CancellationToken _sourceCancellation;
    private readonly long _sourceGeneration;
    private int _closed;

    /// <summary>Builds immutable presentation descriptors before accepting the caller's input ownership.</summary>
    /// <param name="scene">The fully validated copied hierarchy and shared mesh definitions.</param>
    /// <param name="sourceGeneration">The original source generation, with its successor reserved for invalidation.</param>
    /// <param name="inputOwner">The exact input lease, accepted only after every descriptor has been constructed.</param>
    /// <param name="placements">Per-scene original node identities and complete world transforms.</param>
    /// <param name="bounds">Finite indexed geometry bounds for every original scene.</param>
    /// <param name="sourceNative">Whether materials retain the original Xbox base/detail program.</param>
    /// <param name="sourceCancellation">The source lifetime token; cancellation never relinquishes ownership.</param>
    /// <param name="cancellationToken">Cancels descriptor construction before ownership transfers.</param>
    private DdmWorldDocumentSource(SharedModelDocument scene, long sourceGeneration, IAsyncDisposable inputOwner,
        WorldSceneInstance[][] placements, Bounds3[] bounds, bool sourceNative, CancellationToken sourceCancellation,
        CancellationToken cancellationToken)
    {
        Scene = scene;
        _sourceGeneration = sourceGeneration;
        _sourceCancellation = sourceCancellation;
        _models = CreateModels(scene, sourceNative, cancellationToken);
        var coordinates = new MapCoordinateSpace(scene.SourceIdentity!, null, "DDM preview coordinates");
        var entries = new WorldEntry[scene.Scenes.Count];
        for (var index = 0; index < entries.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = new WorldEntry(string.Create(CultureInfo.InvariantCulture, $"scene:{index}"),
                scene.Scenes[index].Name, WorldEntryKind.Level, GroupId, WorldCapabilities.Scene3D, sourceGeneration)
            {
                ContentCount = placements[index].Length,
                Coordinates = coordinates,
                Detail = scene.SourceIdentity
            };
            entries[index] = entry;
            _sceneIndices.Add(entry, index);
            _sceneNodes.Add(entry, placements[index].Select(static placement => checked((int)(placement.Id - 1))).ToHashSet());
            var world = new WorldSceneDocument(coordinates, Vector3.UnitY, SceneUnits.Unknown, bounds[index])
            {
                Instances = placements[index],
                Content = this
            };
            _presentations.Add(entry, new WorldScenePresentation(entry, world)
            {
                DescribeElement = identity => DescribeElement(entry, identity)
            });
        }
        _catalog = new WorldCatalog(sourceGeneration, [new WorldCatalogGroup(GroupId, scene.Name)], entries);
        DefaultEntry = entries[scene.DefaultSceneIndex];
        cancellationToken.ThrowIfCancellationRequested();
        sourceCancellation.ThrowIfCancellationRequested();
        _owner = new MediaInputOwner(inputOwner);
    }

    /// <summary>The immutable original neutral hierarchy; node/mesh indices keep their source order and identities.</summary>
    internal SharedModelDocument Scene { get; }

    /// <summary>The original default scene's exact catalog entry, suitable for initial 3D selection.</summary>
    internal WorldEntry DefaultEntry { get; }

    /// <summary>The source generation, or its reserved successor once cancellation or retirement makes all entries stale.</summary>
    public long CurrentGeneration => Volatile.Read(ref _closed) != 0 || _sourceCancellation.IsCancellationRequested
        ? _sourceGeneration + 1 : _sourceGeneration;

    /// <summary>Admits and copies a complete placed-DDM world without reopening input paths or changing compatibility policy.</summary>
    /// <param name="document">The caller's fully parsed document, stable until this synchronous preparation returns.</param>
    /// <param name="sourceIdentity">The exact retained loose/archive occurrence identity, independent of its display name.</param>
    /// <param name="sourceGeneration">The nonnegative source generation; long.MaxValue is reserved for invalidation.</param>
    /// <param name="inputOwner">The source lease, transferred only when this method returns true.</param>
    /// <param name="source">The source owning all admitted immutable presentations and their input lifetime.</param>
    /// <param name="unsupportedReason">A positive capability-admission reason to keep the compatibility viewer.</param>
    /// <param name="sourceCancellation">The source generation's cancellation token, retained for stale-call rejection.</param>
    /// <param name="cancellationToken">Cancels only preparation, preserving caller ownership on failure.</param>
    /// <returns>True only when every original scene can be presented completely within Shared's placement limits.</returns>
    /// <remarks>Preparation performs CPU work; application callers should use their existing background preparation owner.</remarks>
    internal static bool TryCreate(ModelDocument document, string sourceIdentity, long sourceGeneration,
        IAsyncDisposable inputOwner, [NotNullWhen(true)] out DdmWorldDocumentSource? source,
        out string? unsupportedReason, CancellationToken sourceCancellation = default,
        CancellationToken cancellationToken = default) =>
        TryCreateCore(document, sourceIdentity, sourceGeneration, inputOwner, out source, out unsupportedReason,
            false, sourceCancellation, cancellationToken);

    /// <summary>Uses original Xbox texture stages while retaining the same world and source-lifetime composition.</summary>
    internal static bool TryCreateSourceNative(ModelDocument document, string sourceIdentity, long sourceGeneration,
        IAsyncDisposable inputOwner, [NotNullWhen(true)] out DdmWorldDocumentSource? source,
        out string? unsupportedReason, CancellationToken sourceCancellation = default,
        CancellationToken cancellationToken = default) =>
        TryCreateCore(document, sourceIdentity, sourceGeneration, inputOwner, out source, out unsupportedReason,
            true, sourceCancellation, cancellationToken);

    private static bool TryCreateCore(ModelDocument document, string sourceIdentity, long sourceGeneration,
        IAsyncDisposable inputOwner, [NotNullWhen(true)] out DdmWorldDocumentSource? source,
        out string? unsupportedReason, bool sourceNative, CancellationToken sourceCancellation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceIdentity);
        ArgumentNullException.ThrowIfNull(inputOwner);
        ArgumentOutOfRangeException.ThrowIfNegative(sourceGeneration);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(sourceGeneration, long.MaxValue);
        cancellationToken.ThrowIfCancellationRequested();
        sourceCancellation.ThrowIfCancellationRequested();
        source = null;
        using var preparation = CancellationTokenSource.CreateLinkedTokenSource(sourceCancellation, cancellationToken);
        try
        {
            var admitted = sourceNative
                ? DdmNativeSceneAdapter.TryAdapt(document, sourceIdentity, out var scene, out unsupportedReason, preparation.Token)
                : DdmNeutralSceneAdapter.TryAdaptForNativeWorld(document, sourceIdentity, out scene, out unsupportedReason, preparation.Token);
            if (!admitted || scene is null)
            {
                return false;
            }
            var placements = new WorldSceneInstance[scene.Scenes.Count][];
            var bounds = new Bounds3[scene.Scenes.Count];
            var evaluator = ScenePoseEvaluator.CreateRetainingSourceMaterials(scene, preparation.Token);
            for (var sceneIndex = 0; sceneIndex < scene.Scenes.Count; sceneIndex++)
            {
                preparation.Token.ThrowIfCancellationRequested();
                var nodes = GetPlacedNodes(scene, sceneIndex, preparation.Token);
                if (nodes.Count == 0 || nodes.Count > WorldSceneCompositionPlan.DefaultMaximumPlacements)
                {
                    unsupportedReason = nodes.Count == 0
                        ? "An empty DDM scene retains the compatibility viewer."
                        : "The placed DDM exceeds the shared native world placement limit.";
                    return false;
                }
                var pose = evaluator.CreateWorkspace(sceneIndex, preparation.Token);
                evaluator.EvaluateRest(pose, preparation.Token);
                bounds[sceneIndex] = MeasurePresentedBounds(pose, preparation.Token);
                placements[sceneIndex] = new WorldSceneInstance[nodes.Count];
                for (var index = 0; index < nodes.Count; index++)
                {
                    preparation.Token.ThrowIfCancellationRequested();
                    var nodeIndex = nodes[index];
                    placements[sceneIndex][index] = new WorldSceneInstance((ulong)nodeIndex + 1,
                        ModelKey(scene.Nodes[nodeIndex].MeshIndex!.Value), pose.WorldMatrices.Span[nodeIndex]);
                }
            }
            preparation.Token.ThrowIfCancellationRequested();
            source = new DdmWorldDocumentSource(scene, sourceGeneration, inputOwner, placements, bounds, sourceNative,
                sourceCancellation, preparation.Token);
            unsupportedReason = null;
            return true;
        }
        catch (OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            sourceCancellation.ThrowIfCancellationRequested();
            throw;
        }
    }

    /// <summary>Returns the cached catalog without I/O, after validating caller and source admission.</summary>
    /// <param name="cancellationToken">Cancels this read without retiring the source.</param>
    /// <returns>The same immutable catalog instance for this source lifetime.</returns>
    public ValueTask<WorldCatalog> LoadCatalogAsync(CancellationToken cancellationToken = default)
    {
        RequireCurrent(cancellationToken);
        return ValueTask.FromResult(_catalog);
    }

    /// <summary>Reports that this bounded 3D adapter does not replace the application's existing 2D level routes.</summary>
    /// <param name="entry">The exact current entry instance published by this source.</param>
    /// <param name="cancellationToken">Cancels the request before accepting the entry.</param>
    /// <returns>Null; the catalog advertises only Scene3D.</returns>
    public ValueTask<WorldMapPresentation?> LoadMapAsync(WorldEntry entry, CancellationToken cancellationToken = default)
    {
        RequireEntry(entry, cancellationToken);
        return ValueTask.FromResult<WorldMapPresentation?>(null);
    }

    /// <summary>Returns the cached presentation borrowing this source's retained input lifetime.</summary>
    /// <param name="entry">The exact current entry instance; equal labels or identifiers confer no authority.</param>
    /// <param name="cancellationToken">Cancels the request before accepting the entry.</param>
    /// <returns>The original scene's shared-geometry placement presentation.</returns>
    public ValueTask<WorldScenePresentation?> LoadSceneAsync(WorldEntry entry, CancellationToken cancellationToken = default)
    {
        RequireEntry(entry, cancellationToken);
        return ValueTask.FromResult<WorldScenePresentation?>(_presentations[entry]);
    }

    /// <summary>Resolves an adapter-generated model key without copying geometry per placement or reading source bytes.</summary>
    /// <param name="modelKey">The exact key from one of this source's world instances.</param>
    /// <param name="cancellationToken">Cancels the request before publishing model content.</param>
    /// <returns>The reusable immutable mesh document, or null for an unknown key.</returns>
    public ValueTask<SharedModelDocument?> LoadModelAsync(string modelKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(modelKey);
        RequireCurrent(cancellationToken);
        _models.TryGetValue(modelKey, out var model);
        return ValueTask.FromResult(model);
    }

    /// <summary>Composes the default world presentation for capture without baking or duplicating placed geometry.</summary>
    /// <param name="cancellationToken">Cancels model resolution and composition without retiring the source.</param>
    /// <returns>The complete default presentation, retaining source coordinates, materials and shared mesh buffers.</returns>
    /// <exception cref="OperationCanceledException">The request or source generation was canceled.</exception>
    /// <exception cref="ObjectDisposedException">The source was retired before composition could be published.</exception>
    /// <exception cref="InvalidDataException">The admitted default presentation cannot resolve its complete content.</exception>
    /// <remarks>
    ///     The caller retains this source through composition and its underlying inputs through capture retirement.
    ///     The returned immutable document remains usable after this source's API is closed. Each distinct cached
    ///     model is resolved once. Its content root is identity and its authored world placement is unchanged. Shared's existing
    ///     composer owns graph remapping and bounded admission, so repeated placements share immutable geometry.
    /// </remarks>
    internal async ValueTask<SharedModelDocument> ComposeDefaultSceneAsync(CancellationToken cancellationToken = default)
    {
        RequireCurrent(cancellationToken);
        using var preparation = CancellationTokenSource.CreateLinkedTokenSource(_sourceCancellation, cancellationToken);
        try
        {
            var presentation = await LoadSceneAsync(DefaultEntry, preparation.Token).ConfigureAwait(false)
                ?? throw new InvalidDataException("The default DDM presentation is unavailable.");
            var plan = WorldSceneCompositionPlan.Create(presentation.Document, cancellationToken: preparation.Token);
            if (plan.IsRefused)
            {
                throw new InvalidDataException("The default DDM presentation cannot be composed completely.");
            }
            var models = new SharedModelDocument[plan.ModelKeys.Count];
            for (var index = 0; index < models.Length; index++)
            {
                models[index] = await LoadModelAsync(plan.ModelKeys[index], preparation.Token).ConfigureAwait(false)
                    ?? throw new InvalidDataException("The default DDM presentation refers to unavailable model content.");
            }
            var placements = new ModelScenePlacement[plan.PlacementCount];
            for (var index = 0; index < placements.Length; index++)
            {
                preparation.Token.ThrowIfCancellationRequested();
                var instance = presentation.Document.Instances[plan.InstanceIndices[index]];
                placements[index] = new ModelScenePlacement(instance.Id.ToString(CultureInfo.InvariantCulture),
                    models[plan.ModelIndices[index]], instance.Transform);
            }
            var composition = ModelSceneComposer.Compose(Scene.Name, placements, presentation.Document.Units,
                Scene.SourceBasis, Scene.SourceIdentity, preparation.Token);
            RequireCurrent(cancellationToken);
            return composition.Document;
        }
        catch (OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _sourceCancellation.ThrowIfCancellationRequested();
            throw;
        }
    }

    /// <summary>Reports absent sprite content; native billboard/sky behavior is never silently admitted.</summary>
    /// <param name="spriteKey">The requested opaque sprite key.</param>
    /// <param name="cancellationToken">Cancels the request before source validation.</param>
    /// <returns>Null; admitted placed DDMs have no sprite instances.</returns>
    public ValueTask<DecodedImage?> LoadSpriteAsync(string spriteKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(spriteKey);
        RequireCurrent(cancellationToken);
        return ValueTask.FromResult<DecodedImage?>(null);
    }

    /// <summary>Resolves a current scene's element identity to its exact original node without parsing display names.</summary>
    /// <param name="entry">The original current catalog entry.</param>
    /// <param name="elementId">The source-node identity emitted by this adapter.</param>
    /// <param name="nodeIndex">The original neutral node index on success.</param>
    /// <returns>False for stale/foreign entries, retired sources or nodes outside the selected scene.</returns>
    internal bool TryGetNodeIndex(WorldEntry entry, ulong elementId, out int nodeIndex)
    {
        nodeIndex = -1;
        if (CurrentGeneration != _sourceGeneration || entry is null || elementId == 0 || elementId > (ulong)Scene.Nodes.Count ||
            !_sceneNodes.TryGetValue(entry, out var nodes))
        {
            return false;
        }
        var index = checked((int)(elementId - 1));
        if (!nodes.Contains(index))
        {
            return false;
        }
        nodeIndex = index;
        return true;
    }

    /// <summary>Closes every borrowed presentation before relinquishing the input; Shared retains failed cleanup for retry.</summary>
    /// <returns>The shared retirement attempt, which must follow host/presenter drainage.</returns>
    public ValueTask DisposeAsync()
    {
        Interlocked.Exchange(ref _closed, 1);
        return _owner.DisposeAsync();
    }

    /// <summary>Creates one lightweight model document per mesh while preserving shared immutable surfaces and geometry.</summary>
    /// <param name="scene">The complete neutral source hierarchy.</param>
    /// <param name="sourceNative">Whether original Xbox detail bindings accompany the base textures.</param>
    /// <param name="token">Cancels descriptor preparation.</param>
    /// <returns>Ordinal-keyed reusable content with no per-placement vertex copies.</returns>
    private static Dictionary<string, SharedModelDocument> CreateModels(SharedModelDocument scene, bool sourceNative,
        CancellationToken token)
    {
        var models = new Dictionary<string, SharedModelDocument>(scene.Meshes.Count, StringComparer.Ordinal);
        for (var index = 0; index < scene.Meshes.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            models.Add(ModelKey(index), CreateModel(scene, scene.Meshes[index], index, sourceNative, token));
        }
        return models;
    }

    /// <summary>Retains one mesh's used resources without repeating the complete world's material metadata.</summary>
    /// <param name="scene">The immutable scene produced by one of the two admitted DDM adapters.</param>
    /// <param name="mesh">The reusable source mesh whose primitive order and geometry remain unchanged.</param>
    /// <param name="meshIndex">Original mesh identity used to retain its native presentation and framebuffer clear.</param>
    /// <param name="sourceNative">Whether source-relative detail bindings require rebasing with the base binding.</param>
    /// <param name="token">Cancels between primitives and resource declarations.</param>
    /// <returns>A compact model sharing every original geometry and image payload.</returns>
    private static SharedModelDocument CreateModel(SharedModelDocument scene, SceneMesh mesh, int meshIndex, bool sourceNative,
        CancellationToken token)
    {
        var materials = new List<SceneMaterial>();
        var images = new List<SceneImage>();
        var samplers = new List<SceneSampler>();
        var materialIndices = new Dictionary<int, int>();
        var imageIndices = new Dictionary<int, int>();
        var samplerIndices = new Dictionary<int, int>();
        var primitives = new ScenePrimitive[mesh.Primitives.Count];
        var unchangedMesh = true;
        for (var index = 0; index < primitives.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var primitive = mesh.Primitives[index];
            var materialIndex = primitive.MaterialIndex is { } material ? Material(material) : (int?)null;
            primitives[index] = materialIndex == primitive.MaterialIndex
                ? primitive : primitive.WithMaterialIndex(materialIndex);
            unchangedMesh &= ReferenceEquals(primitives[index], primitive);
        }
        var subset = unchangedMesh ? mesh : new SceneMesh(mesh.Name, primitives, mesh.ExtrasJson, mesh.MorphWeights);
        var sourceNode = scene.Nodes.FirstOrDefault(node => node.MeshIndex == meshIndex);
        return new SharedModelDocument(scene.SourceFormat, mesh.Name,
            [new SceneDefinition(mesh.Name, [0])],
            [new SceneNode(mesh.Name, Matrix4x4.Identity, meshIndex: 0, extrasJson: sourceNode?.ExtrasJson,
                presentation: sourceNode?.Presentation)],
            [subset], materials, images, samplers, sourceIdentity: scene.SourceIdentity);

        int Material(int originalIndex)
        {
            token.ThrowIfCancellationRequested();
            if (materialIndices.TryGetValue(originalIndex, out var existing))
            {
                return existing;
            }
            var original = scene.Materials[originalIndex];
            var binding = original.Texture is { } basis ? Binding(basis) : (SceneTextureBinding?)null;
            var extras = original.ExtrasJson;
            if (sourceNative && DdmNativeMaterial.Read(scene, original).Detail is { } originalDetail)
            {
                var detail = Binding(originalDetail);
                var json = JsonNode.Parse(extras!)!.AsObject();
                var program = json["ddmNative"]!.AsObject();
                var imageOffset = detail.ImageIndex - binding!.Value.ImageIndex;
                var samplerOffset = detail.SamplerIndex - binding.Value.SamplerIndex;
                if (program["detailImageOffset"]!.GetValue<int>() != imageOffset ||
                    program["detailSamplerOffset"]!.GetValue<int>() != samplerOffset)
                {
                    program["detailImageOffset"] = imageOffset;
                    program["detailSamplerOffset"] = samplerOffset;
                    extras = SceneJson.Serialize(json);
                }
            }
            // Both DDM adapters supply base-texture materials, with optional native JSON and typed raster state.
            var material = binding == original.Texture && extras == original.ExtrasJson ? original
                : new SceneMaterial(original.Name, original.BaseColor, binding, original.AlphaMode,
                original.AlphaCutoff, original.DoubleSided, original.Unlit, extras)
            {
                LightingModel = original.LightingModel,
                RenderState = original.RenderState
            };
            var mapped = materials.Count;
            materials.Add(material);
            materialIndices.Add(originalIndex, mapped);
            return mapped;
        }

        SceneTextureBinding Binding(SceneTextureBinding original)
        {
            token.ThrowIfCancellationRequested();
            if (!imageIndices.TryGetValue(original.ImageIndex, out var image))
            {
                image = images.Count;
                images.Add(scene.Images[original.ImageIndex]);
                imageIndices.Add(original.ImageIndex, image);
            }
            if (!samplerIndices.TryGetValue(original.SamplerIndex, out var sampler))
            {
                sampler = samplers.Count;
                samplers.Add(scene.Samplers[original.SamplerIndex]);
                samplerIndices.Add(original.SamplerIndex, sampler);
            }
            return original with { ImageIndex = image, SamplerIndex = sampler };
        }
    }

    /// <summary>Measures indexed geometry using the authored placement matrices without fabricated separation.</summary>
    /// <param name="pose">The complete authored rest pose supplying unchanged placement matrices.</param>
    /// <param name="cancellationToken">Cancels between instances and within large index streams.</param>
    /// <returns>Finite bounds in the same coordinates as the composed content and native picking.</returns>
    /// <exception cref="InvalidDataException">The selected scene contains no indexed geometry.</exception>
    /// <remarks>
    ///     Content roots are identity; geometry remains shared and unchanged.
    ///     Work is linear in indexed corners with constant measurement storage.
    /// </remarks>
    private static Bounds3 MeasurePresentedBounds(ScenePoseWorkspace pose,
        CancellationToken cancellationToken)
    {
        var minimum = new Vector3(float.PositiveInfinity);
        var maximum = new Vector3(float.NegativeInfinity);
        var found = false;
        foreach (var instance in pose.Instances)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (pose.Document.Nodes[instance.NodeIndex].Presentation?.IsSky == true)
                continue;
            var primitive = pose.Document.Meshes[instance.MeshIndex].Primitives[instance.PrimitiveIndex];
            var transform = pose.WorldMatrices.Span[instance.NodeIndex];
            for (var index = 0; index < primitive.Indices.Count; index++)
            {
                if ((index & 4095) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }
                var point = Vector3.Transform(primitive.Vertices[primitive.Indices[index]].Position, transform);
                minimum = Vector3.Min(minimum, point);
                maximum = Vector3.Max(maximum, point);
                found = true;
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return found ? new Bounds3(minimum, maximum)
            : throw new InvalidDataException("The placed DDM scene has no indexed geometry.");
    }

    /// <summary>Finds reachable mesh nodes in original index order without allocating duplicated posed vertex buffers.</summary>
    /// <param name="scene">The already validated original hierarchy.</param>
    /// <param name="sceneIndex">The exact source scene.</param>
    /// <param name="token">Cancels traversal between source nodes.</param>
    /// <returns>The placement node indices, including repeated references to the same mesh.</returns>
    private static List<int> GetPlacedNodes(SharedModelDocument scene, int sceneIndex, CancellationToken token)
    {
        var visited = new bool[scene.Nodes.Count];
        var pending = new Stack<int>(scene.Scenes[sceneIndex].RootNodeIndices);
        while (pending.TryPop(out var index))
        {
            token.ThrowIfCancellationRequested();
            if (visited[index])
            {
                continue;
            }
            visited[index] = true;
            foreach (var child in scene.Nodes[index].Children)
            {
                pending.Push(child);
            }
        }
        var result = new List<int>();
        for (var index = 0; index < visited.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            if (visited[index] && scene.Nodes[index].MeshIndex is not null)
            {
                result.Add(index);
            }
        }
        return result;
    }

    /// <summary>Builds an invariant key whose identity is scoped by this content provider, never by mesh names.</summary>
    /// <param name="meshIndex">The original reusable mesh index.</param>
    /// <returns>The exact ordinal content key.</returns>
    private static string ModelKey(int meshIndex) => string.Create(CultureInfo.InvariantCulture, $"mesh:{meshIndex}");

    /// <summary>Builds bounded copied inspection properties only for the current original node occurrence.</summary>
    /// <param name="entry">The presentation's exact catalog entry.</param>
    /// <param name="identity">The requested source-node identity.</param>
    /// <returns>Original source/scene/node/mesh identity, or null when authority is stale.</returns>
    private MapInspectionDetails? DescribeElement(WorldEntry entry, ulong identity)
    {
        if (!TryGetNodeIndex(entry, identity, out var nodeIndex))
        {
            return null;
        }
        var node = Scene.Nodes[nodeIndex];
        return new MapInspectionDetails(node.Name,
        [
            new("Source", Scene.SourceIdentity!),
            new("Scene index", _sceneIndices[entry].ToString(CultureInfo.InvariantCulture)),
            new("Node index", nodeIndex.ToString(CultureInfo.InvariantCulture)),
            new("Mesh index", node.MeshIndex!.Value.ToString(CultureInfo.InvariantCulture))
        ]);
    }

    /// <summary>Rejects closed, canceled or foreign-entry requests before returning borrowed presentation data.</summary>
    /// <param name="entry">The exact entry instance from this source's catalog.</param>
    /// <param name="token">The original operation token.</param>
    private void RequireEntry(WorldEntry entry, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(entry);
        RequireCurrent(token);
        if (!_presentations.ContainsKey(entry))
        {
            throw new ArgumentException("The world entry does not belong to this retained DDM document.", nameof(entry));
        }
    }

    /// <summary>Preserves operation/source cancellation identity and rejects retirement permanently.</summary>
    /// <param name="token">The original operation token.</param>
    private void RequireCurrent(CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _closed) != 0, this);
        token.ThrowIfCancellationRequested();
        _sourceCancellation.ThrowIfCancellationRequested();
    }
}
