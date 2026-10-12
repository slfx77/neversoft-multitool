using System.Diagnostics.CodeAnalysis;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Numerics;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Models.Export;
using Slfx77.Multitool.Media.Blender;
using Slfx77.Multitool.Media.Processing.Tools;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Exports admitted static DDM through the shared Blender package, importer and writer.</summary>
/// <remarks>
/// The caller owns the prepared document and any source leases throughout this synchronous worker operation.
/// Unsupported source behavior or an explicit fidelity refusal retains the original game-specific exporter.
/// Processing failures never select another exporter. The concrete writer retains its documented default
/// four-GiB memory limit and ten-minute execution deadline; the compatibility helper has its own execution policy.
/// </remarks>
internal sealed class SharedDdmBlendExporter
{
    /// <summary>The borrowed shared writer used for preflight, planning and publication.</summary>
    private readonly IModelWriter _writer;

    /// <summary>The corresponding writer's complete source-fidelity resolver.</summary>
    private readonly IModelFidelityResolver _fidelityResolver;

    /// <summary>Reads bounded executable metadata without launching the caller's selected helper.</summary>
    private readonly ExternalToolVersionProbe _versionProbe = new();

    /// <summary>Uses the maintained shared Blender implementation and its metadata cache.</summary>
    internal SharedDdmBlendExporter()
    {
        var writer = new ModelBlendWriter(versionProbe: _versionProbe);
        _writer = writer;
        _fidelityResolver = writer;
    }

    /// <summary>Borrows one writer and its resolver without acquiring source or process ownership.</summary>
    /// <param name="writer">The Blender-format writer used by this adapter.</param>
    /// <param name="fidelityResolver">The resolver for that exact writer's plans.</param>
    /// <exception cref="ArgumentNullException">A dependency is null.</exception>
    /// <exception cref="ArgumentException">The writer does not produce Blender files.</exception>
    internal SharedDdmBlendExporter(IModelWriter writer, IModelFidelityResolver fidelityResolver)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(fidelityResolver);
        if (!StringComparer.Ordinal.Equals(writer.Format, "blend"))
        {
            throw new ArgumentException("The shared DDM adapter requires a Blender writer.", nameof(writer));
        }
        _writer = writer;
        _fidelityResolver = fidelityResolver;
    }

    /// <summary>Publishes one admitted static DDM, or declines before writing when a capability is unsupported.</summary>
    /// <param name="document">The borrowed parsed geometry, stored normals and prepared original images.</param>
    /// <param name="request">The original naming, overwrite convention and cancellation token.</param>
    /// <param name="resolvedHelperPath">The exact executable already selected by NMT's existing helper policy.</param>
    /// <param name="result">The original model accounting and complete nonexact fidelity warnings on success.</param>
    /// <returns>True after shared publication; false only for explicit profile or fidelity refusal before writing.</returns>
    /// <exception cref="OperationCanceledException">The original request is canceled before publication.</exception>
    /// <exception cref="Exception">Preparation, dependency validation, writing or retirement fails unchanged.</exception>
    /// <remarks>There is no cancellation check after the writer reports publication, and no fault-based fallback.</remarks>
    internal bool TryExport(ModelDocument document, MeshExportRequest request, string resolvedHelperPath,
        [NotNullWhen(true)] out MeshExportResult? result)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(resolvedHelperPath);
        var token = request.CancellationToken;
        token.ThrowIfCancellationRequested();
        result = null;
        if (!SupportsProfile(document, token))
        {
            return false;
        }
        if (!DdmNeutralSceneAdapter.TryAdapt(document, out var neutral, out _, token))
        {
            return false;
        }
        var helperPath = Path.GetFullPath(resolvedHelperPath);
        var version = _versionProbe.Read(helperPath,
            ExternalToolVersionReaderProfile.FileVersionOrAdjacentVersionDirectory).Version;
        token.ThrowIfCancellationRequested();
        if (version is not null && version < BlenderToolDescriptor.MinimumVersion)
        {
            return false;
        }

        var scene = WithLegacyBasis(neutral);
        IReadOnlyDictionary<string, string> writerOptions = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["blender"] = helperPath
        };
        var options = new ModelConvertOptions("blend", scale: 1, overwrite: true, writerOptions: writerOptions);
        var environment = _writer.PreflightAsync(options.WriterOptions, token).AsTask().GetAwaiter().GetResult();
        var plan = _writer.Plan(scene, environment, options, token);
        var fidelity = _fidelityResolver.ResolveFidelity(plan, token);
        if (!SupportsFidelity(fidelity, token))
        {
            return false;
        }

        var outputPath = Path.Combine(request.OutputDirectory, (request.OutputStem ?? document.Name) + ".blend");
        var written = _writer.WriteAsync(new ModelWriteRequest(plan, Path.GetFullPath(outputPath)), token)
            .GetAwaiter().GetResult();
        if (written.Outcome != ModelItemOutcome.Converted)
        {
            throw new InvalidOperationException("The shared Blender writer did not publish the requested replacement.");
        }
        result = new MeshExportResult
        {
            OutputPaths = [outputPath],
            Triangles = document.TriangleCount > 0
                ? document.TriangleCount
                : document.Meshes.SelectMany(static mesh => mesh.Primitives)
                    .Sum(static primitive => primitive.TriangleCount),
            MaterialCount = document.Materials.Count,
            TextureCount = document.Textures.Count,
            Warnings = DescribeFidelity(written.Fidelity)
        };
        return true;
    }

    /// <summary>Rejects source behavior that the initial ordinary opaque and unlit DDM route does not implement.</summary>
    /// <param name="document">The borrowed prepared source; no normal smoothing or material mutation occurs.</param>
    /// <param name="cancellationToken">Cancels traversal before neutral copying.</param>
    /// <returns>True for complete ordinary material correspondence and nonreflected prepared transforms.</returns>
    private static bool SupportsProfile(ModelDocument document, CancellationToken cancellationToken)
    {
        if (document.SourceKind != ModelSourceKind.Ddm ||
            document.NativeSource is not (null or DdmNativeSource))
        {
            return false;
        }
        foreach (var material in document.Materials)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!SupportsMaterial(material, document.Textures.Count, cancellationToken))
            {
                return false;
            }
        }
        foreach (var mesh in document.Meshes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var primitive in mesh.Primitives)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if ((uint)primitive.MaterialIndex >= (uint)document.Materials.Count)
                {
                    return false;
                }
            }
        }
        foreach (var node in document.Nodes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (node.Transform.GetDeterminant() < 0)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Admits prepared opaque, unlit surfaces without native blend or unresolved named textures.</summary>
    /// <param name="material">The unchanged prepared material and original DDM metadata.</param>
    /// <param name="textureCount">The exact prepared image count used to validate optional bindings.</param>
    /// <param name="cancellationToken">Cancels between original metadata occurrences.</param>
    /// <returns>True when the material requires no unrepresented source behavior.</returns>
    /// <remarks>The established No_Texture_Map sentinel denotes an untextured surface rather than a missing image.</remarks>
    private static bool SupportsMaterial(RenderMaterial material, int textureCount, CancellationToken cancellationToken)
    {
        if (!material.Unlit || material.AlphaMode != ModelAlphaMode.Opaque ||
            material.TextureIndex is { } image && (uint)image >= (uint)textureCount)
        {
            return false;
        }
        foreach (var metadata in material.NativeMetadata.OfType<DdmBlendRenderMetadata>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (metadata.BlendMode != 0 ||
                !string.IsNullOrWhiteSpace(metadata.TextureName) &&
                !metadata.TextureName.Equals("No_Texture_Map", StringComparison.OrdinalIgnoreCase) &&
                material.TextureIndex is null)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Declares the existing DDM export basis without altering shared GLB or native-preview conventions.</summary>
    /// <param name="scene">The complete immutable neutral snapshot containing unchanged stored vertex normals.</param>
    /// <returns>The same source collections with an explicit positive-Y up declaration.</returns>
    /// <remarks>The writer's exact positive-X quarter turn maps (x,y,z) to (x,-z,y), as the legacy importer does.</remarks>
    private static SharedModelDocument WithLegacyBasis(SharedModelDocument scene)
    {
        return new SharedModelDocument(scene.SourceFormat, scene.Name, scene.Scenes, scene.Nodes, scene.Meshes,
            scene.Materials, scene.Images, scene.Samplers, scene.Animations, scene.DefaultSceneIndex,
            scene.SourceIdentity, scene.ExtrasJson, scene.Skins, scene.Diagnostics, scene.Units,
            new SceneSourceBasis(Vector3.UnitY, Vector3.UnitZ, provenance: SceneValueProvenance.Assumed,
                evidence: "NMT's prepared DDM export coordinates use the legacy Y_UP_TO_Z_UP root. " +
                          "Positive Z names the coordinate direction, not an inferred model-facing direction."),
            scene.NativeStates, scene.LayerSets, scene.Palettes, scene.Cameras)
        {
            SourceProvenance = scene.SourceProvenance,
            ReflectedFaces = scene.ReflectedFaces
        };
    }

    /// <summary>Admits only resolved exact, lossless, bounded-approximation and nonvisual metadata rows.</summary>
    /// <param name="fidelity">The corresponding writer's complete source report.</param>
    /// <param name="cancellationToken">Cancels before writer admission.</param>
    /// <returns>False for pending, degraded, dropped or unbounded approximations.</returns>
    private static bool SupportsFidelity(ModelFidelityReport fidelity, CancellationToken cancellationToken)
    {
        foreach (var row in fidelity.Rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (row.Outcome is null or ModelFidelityOutcome.Degraded or ModelFidelityOutcome.Dropped ||
                row.Outcome == ModelFidelityOutcome.Approximated && row.Bounds?.IsWithinLimit != true)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Retains every nonexact row and its complete numerical bound in the existing warning channel.</summary>
    /// <param name="fidelity">The actual committed writer report, already bounded by Shared.</param>
    /// <returns>Immutable warnings in writer order with invariant element identity, reason and error evidence.</returns>
    private static ReadOnlyCollection<string> DescribeFidelity(ModelFidelityReport fidelity)
    {
        var warnings = new List<string>();
        foreach (var row in fidelity.Rows)
        {
            if (row.Outcome == ModelFidelityOutcome.Exact)
            {
                continue;
            }
            var target = row.Target;
            var identity = string.Create(CultureInfo.InvariantCulture,
                $"{target.Kind}/{target.Index}/{target.PrimitiveIndex}/{target.MorphTargetIndex}");
            var warning = $"{identity} | {row.FeatureId} | {row.Outcome} | {row.ReasonCode} | {row.Description}";
            if (row.Bounds is { } bounds)
            {
                var observed = bounds.ObservedError?.ToString("R", CultureInfo.InvariantCulture) ?? "unknown";
                warning += string.Create(CultureInfo.InvariantCulture,
                    $" | bound: {bounds.Domain}; observed {observed}; maximum {bounds.MaximumError:R} {bounds.Unit}");
            }
            warnings.Add(warning);
        }
        return warnings.AsReadOnly();
    }
}
