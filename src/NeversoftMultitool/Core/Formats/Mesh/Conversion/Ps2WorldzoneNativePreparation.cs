using System.Numerics;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using NeversoftMultitool.Core.Formats.Texture.Ps2Scene;
using Slfx77.Multitool.Media.IO;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Collects detached source draws without invoking the portable material projection.</summary>
internal sealed class Ps2WorldzoneNativePreparation(
    float coordinateScale, ZoneTextureCatalog? textures, CancellationToken cancellationToken)
{
    private readonly List<Ps2WorldzonePreparedDraw> _draws = [];
    private Dictionary<long, long> _groupOwners = [];

    internal Ps2WorldzoneFog? Fog { get; set; }

    internal CancellationToken CancellationToken { get; } = cancellationToken;

    /// <summary>Captures resource links from the same PAK list already used by the geometry traversal.</summary>
    internal void SetGroupSources(IReadOnlyList<(uint TypeHash, ArchiveEntry Entry)> entries, long sourceLength)
    {
        _groupOwners = Ps2WorldzoneGroupSources.Read(entries, sourceLength, CancellationToken);
    }

    /// <summary>Prepares the selected original PAK, retaining borrowed sources only for this synchronous call.</summary>
    /// <exception cref="OperationCanceledException">Cancellation occurs before publication.</exception>
    /// <exception cref="InvalidDataException">The selected source cannot be decoded as a WorldZone PAK.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Scale is nonfinite or nonpositive.</exception>
    internal static Ps2WorldzonePreparedScene Read(Ps2WorldzoneNativeSource source, WorldzoneTimeOfDay timeOfDay,
        float coordinateScale, IReadOnlyDictionary<string, bool>? visibilityOverrides, bool includeSkyBackground, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ValidateScale(coordinateScale);
        using var input = source.Source.OpenRead(token);
        var bytes = SourceFileRead.ReadToEndBytes(input, Array.MaxLength, token);
        return Read(source, bytes, timeOfDay, coordinateScale, visibilityOverrides, includeSkyBackground, token);
    }

    /// <summary>Consumes already-read source bytes without retaining the caller's buffer.</summary>
    /// <exception cref="ArgumentNullException">The supplied bytes are null.</exception>
    /// <exception cref="OperationCanceledException">Cancellation occurs before publication.</exception>
    /// <exception cref="InvalidDataException">The selected bytes cannot be decoded as a WorldZone PAK.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Scale is nonfinite or nonpositive.</exception>
    internal static Ps2WorldzonePreparedScene Read(Ps2WorldzoneNativeSource source, byte[] bytes,
        WorldzoneTimeOfDay timeOfDay, float coordinateScale,
        IReadOnlyDictionary<string, bool>? visibilityOverrides, bool includeSkyBackground, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        token.ThrowIfCancellationRequested();
        ValidateScale(coordinateScale);
        if (!Ps2WorldzoneDetection.IsWorldzonePak(bytes))
        {
            throw new InvalidDataException("Native WorldZone preparation requires an original WorldZone PAK.");
        }
        ZoneTextureCatalog? catalog;
        var textureHint = source.Source.FileSystemPath;
        if (textureHint is null && source.Source is ArchiveAssetSource archived)
        {
            var sources = ZoneTextureProviderBuilder.GetTexByteSources(archived.Backend, archived.Entry);
            ZoneTextureCatalog.TryBuild(sources, out catalog, retainNativeTextures: true);
            textureHint = archived.Entry.FullName;
        }
        else if (textureHint is not null)
        {
            ZoneTextureCatalog.TryBuild(textureHint, out catalog, retainNativeTextures: true);
        }
        else
        {
            textureHint = source.Source.EntryName;
            ZoneTextureCatalog.TryBuild([new ZoneTextureCatalog.ZoneTexSource(textureHint, bytes, true)],
                out catalog, retainNativeTextures: true);
        }
        token.ThrowIfCancellationRequested();
        var preparation = new Ps2WorldzoneNativePreparation(coordinateScale, catalog, token);
        // This scratch document carries visibility/placement traversal only. No compatibility
        // meshes, normalized materials or synthesized images enter the returned source scene.
        var scratch = ModelDocument.CreateNative(source.Source.EntryName, ModelSourceKind.Ps2Worldzone, source);
        Ps2WorldzoneGeometryWriter.PopulatePs2Worldzone(scratch, bytes, source.Source.EntryName,
            null, null, catalog?.CreateTex0ChecksumResolver(textureHint), catalog, textureHint,
            timeOfDay, coordinateScale, visibilityOverrides: visibilityOverrides, nativePreparation: preparation);
        var world = preparation.Complete(source.Source.EntryName, timeOfDay) with
        {
            VisibilityGroups = Array.AsReadOnly(scratch.VisibilityGroups.ToArray())
        };
        return includeSkyBackground
            ? world with { Sky = Ps2WorldzoneSkySource.TryPrepare(source.Source, bytes, timeOfDay, coordinateScale, token) }
            : world;
    }

    /// <summary>Publishes only a complete snapshot; cancellation cannot return a partial scene.</summary>
    internal Ps2WorldzonePreparedScene Complete(string sourceName, WorldzoneTimeOfDay timeOfDay)
    {
        CancellationToken.ThrowIfCancellationRequested();
        return new Ps2WorldzonePreparedScene(sourceName, timeOfDay, coordinateScale, CompleteDraws()) { Fog = Fog };
    }

    internal IReadOnlyList<Ps2WorldzonePreparedDraw> CompleteDraws() =>
        Array.AsReadOnly(Ps2WorldzoneGroupSchedule.Order(_draws, CancellationToken));

    internal long? GroupOwner(long mdlOffset) => _groupOwners.TryGetValue(mdlOffset, out var owner) ? owner : null;

    /// <summary>Preserves every selected decoded leaf and instance, including overlapping and alpha-only passes.</summary>
    /// <remarks>No texture histogram, synthetic mask, geometry quarantine or export seating rule is applied.</remarks>
    internal void Append(Ps2GeomScene scene, string mdlName,
        List<(Vector3 Position, Quaternion Rotation)> placements, Func<Ps2GeomLeaf, string?> exclusion,
        Func<ulong, uint, Ps2GeomTextureResolution>? resolveTexture, string space, long? physicalMdlOffset = null,
        Func<Ps2GeomLeaf, uint?>? sectorColour = null, ZoneTextureCatalog? ownTextures = null)
    {
        CancellationToken.ThrowIfCancellationRequested();
        List<(Vector3 Position, Quaternion Rotation)> instances = placements.Count == 0
            ? [(Vector3.Zero, Quaternion.Identity)] : placements;
        var owner = physicalMdlOffset is { } mdlOffset ? GroupOwner(mdlOffset) : null;
        var isStaticLevel = space == "world" && Ps2LevelMdlParser.IsLevelMdl(scene.MdlPreamble);
        for (var leafIndex = 0; leafIndex < scene.Leaves.Count; leafIndex++)
        {
            CancellationToken.ThrowIfCancellationRequested();
            var leaf = scene.Leaves[leafIndex];
            if (exclusion(leaf) is not null || leaf.Vertices.Length < 3)
            {
                continue;
            }
            var indices = Triangles(leaf.Vertices, leaf.SourceBatchStarts, CancellationToken);
            if (indices.Length == 0)
            {
                continue;
            }
            var vertices = (Ps2Vertex[])leaf.Vertices.Clone();
            var batchStarts = (int[])leaf.SourceBatchStarts.Clone();
            var resolution = resolveTexture?.Invoke(leaf.DmaTex0, leaf.GroupChecksum) ??
                             new Ps2GeomTextureResolution(leaf.TextureChecksum, "unresolved", "", "");
            var state = SourceState(leaf, resolution.Checksum);
            var texture = (ownTextures ?? textures)?.ResolveNativeTexture(resolution, state.Texa);
            var group = owner is { } offset ? textures?.ResolveNativeGroup(offset, leaf.GroupChecksum) : null;
            var activeColour = sectorColour?.Invoke(leaf);
            for (var placement = 0; placement < instances.Count; placement++)
            {
                CancellationToken.ThrowIfCancellationRequested();
                var (position, rotation) = instances[placement];
                var transform = Matrix4x4.CreateScale(coordinateScale) * Matrix4x4.CreateFromQuaternion(rotation);
                transform.Translation = position * coordinateScale;
                _draws.Add(new Ps2WorldzonePreparedDraw(
                    new Ps2WorldzoneDrawId(mdlName, leafIndex, space, placement), _draws.Count,
                    Ps2GeomRenderSemantics.GetWorldzoneRenderOrderKey(leaf), vertices, indices, transform,
                    state, resolution, texture, leaf.Colour, leaf.Flags, leaf.BoundingSphere,
                    leaf.BillboardDescriptor)
                {
                    SourceBatchStarts = batchStarts,
                    DrawDispatch = leaf.SourceGsContext.DrawDispatch,
                    DepthTag = isStaticLevel && (leaf.Flags & 0x08000000) == 0 ? leaf.SourceGsContext.DepthTag : null,
                    IsStaticLevel = isStaticLevel,
                    Bounds = isStaticLevel ? leaf.LevelNode?.Bounds : null,
                    Reflection = isStaticLevel ? leaf.Reflection : null,
                    UvMotion = isStaticLevel ? leaf.UvMotion : null,
                    SubmissionGroup = group,
                    SectorColour = activeColour
                });
            }
        }
    }

    /// <summary>Retains each original triangle kick, including zero-area triangles, without parity resets at ADC.</summary>
    private static int[] Triangles(Ps2Vertex[] vertices, int[] batchStarts, CancellationToken token)
    {
        var indices = new List<int>();
        var batchStart = 0;
        var nextBatch = batchStarts.Length > 0 && batchStarts[0] == 0 ? 1 : 0;
        for (var index = 2; index < vertices.Length; index++)
        {
            if ((index & 1023) == 0)
            {
                token.ThrowIfCancellationRequested();
            }
            while (nextBatch < batchStarts.Length && batchStarts[nextBatch] <= index)
            {
                batchStart = batchStarts[nextBatch++];
            }
            if (index - batchStart < 2 || vertices[index].IsStripRestart)
            {
                continue;
            }
            indices.Add(((index - batchStart) & 1) == 0 ? index - 2 : index - 1);
            indices.Add(((index - batchStart) & 1) == 0 ? index - 1 : index - 2);
            indices.Add(index);
        }
        return indices.ToArray();
    }

    private static void ValidateScale(float coordinateScale)
    {
        if (!float.IsFinite(coordinateScale) || coordinateScale <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(coordinateScale));
        }
    }

    /// <summary>Separates actual register presence from a numeric zero in the compatibility fields.</summary>
    private static Ps2GsRenderMetadata SourceState(Ps2GeomLeaf leaf, uint checksum)
    {
        var context = leaf.SourceGsContext;
        ulong? Known(GsRegisterMask flag, ulong value) => (context.Present & flag) != 0 ? value : null;
        var test = Known(GsRegisterMask.Test1, context.Test1);
        return new Ps2GsRenderMetadata(Known(GsRegisterMask.Alpha1, context.Alpha1), test,
            Known(GsRegisterMask.Tex0, context.Tex0), Known(GsRegisterMask.Tex1, context.Tex1),
            Known(GsRegisterMask.Texa, context.Texa), Known(GsRegisterMask.Clamp1, context.Clamp1),
            checksum == 0 ? null : checksum, leaf.GroupChecksum,
            test is { } value ? (int)((value >> 4) & 255) : null, "ps2_worldzone_original",
            Known(GsRegisterMask.Frame1, context.Frame1))
        {
            MipTbp1 = Known(GsRegisterMask.MipTbp1, context.MipTbp1),
            MipTbp2 = Known(GsRegisterMask.MipTbp2, context.MipTbp2),
            Prim = Known(GsRegisterMask.Prim, context.Prim),
            DrawPrimTemplate = context.DrawPrimTemplate,
            DrawSingleSided = context.DrawSingleSided,
            Prmodecont = Known(GsRegisterMask.Prmodecont, context.Prmodecont),
            Prmode = Known(GsRegisterMask.Prmode, context.Prmode),
            Zbuf = Known(GsRegisterMask.Zbuf1, context.Zbuf1),
            Dimx = Known(GsRegisterMask.Dimx, context.Dimx),
            Dthe = Known(GsRegisterMask.Dthe, context.Dthe),
            Fba = Known(GsRegisterMask.Fba1, context.Fba1)
        };
    }
}
