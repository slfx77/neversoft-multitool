using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.N64;

/// <summary>
///     The exact geometry decision made by <see cref="N64ModelWriter" /> for
///     one document. This is transient conversion state, not exported native
///     metadata: an optional collision/trigger layer must reuse the selected
///     static or animated binding rather than derive a second interpretation.
/// </summary>
internal sealed record N64ActiveGeometryContext(
    N64GeometryBindingPlan Binding,
    float Scale,
    IReadOnlyList<N64PlacedRenderMesh> Placements);

internal readonly record struct N64PlacedRenderMesh(
    int ObjectIndex,
    N64RenderBankFile.N64RenderMesh Mesh);

internal readonly record struct N64CollisionTriggerAnalysis(
    int ParticipatingTriangles,
    int RenderableTriangles,
    int RawFlagGroups);

/// <summary>
///     Emits the N64 render bank's collision/trigger-classified surface as a
///     translucent, explicit debug layer. Blob B does not preserve a proven
///     PS1 subtype vocabulary byte-for-byte, so the full N64 u32 is retained
///     and no individual flag is assigned a gameplay name. Only function class
///     one is interpreted: it is the PS1 runtime's unconditional non-collision
///     class and agrees on every one of 7,031 unique 1:1 position-matched,
///     participating School triangles.
/// </summary>
internal static class N64CollisionTriggerGeometryWriter
{
    /// <summary>
    ///     Recreates the ordinary static context for scan-time GUI policy.
    ///     Actual population never calls this: it consumes the active context
    ///     captured by <see cref="N64ModelWriter" /> instead.
    /// </summary>
    internal static bool TryCreateStaticContext(
        N64ModelNativeSource source,
        out N64ActiveGeometryContext? context)
    {
        context = null;
        if (source.RenderBank == null)
            return false;

        var meshes = N64RenderBankFile.Parse(source.RenderBank);
        var binding = N64AnimatedModelGate.CreateStaticBindingPlan(
            source.ShellData,
            source.Shell,
            source.RenderBank,
            source.RenderBankId,
            meshes);
        var scale = binding.VertexScaleFactor / source.Shell.ScaleDivisor;
        if (!float.IsFinite(scale) || scale <= 0f)
            return false;

        var byNode = new Dictionary<int, N64RenderBankFile.N64RenderMesh>();
        foreach (var mesh in meshes)
        {
            // Duplicate node ids make object-to-mesh ownership ambiguous.
            if (!byNode.TryAdd(mesh.NodeIndex, mesh))
                return false;
        }

        var placements = new List<N64PlacedRenderMesh>();
        for (var objectIndex = 0; objectIndex < source.Shell.Objects.Count; objectIndex++)
        {
            if (byNode.TryGetValue(source.Shell.Objects[objectIndex].MeshIndex, out var mesh))
                placements.Add(new N64PlacedRenderMesh(objectIndex, mesh));
        }

        context = new N64ActiveGeometryContext(binding, scale, placements);
        return true;
    }

    internal static bool CanPopulate(
        PsxMeshFile shell,
        N64ActiveGeometryContext context) =>
        TryAnalyze(shell, context, out _);

    /// <summary>
    ///     Complete, mutation-free preflight. Every participating corner must
    ///     resolve through the selected binding and every referenced vertex
    ///     must be finite and in range. Any failure rejects the entire optional
    ///     layer rather than publishing a partial collision surface.
    /// </summary>
    internal static bool TryAnalyze(
        PsxMeshFile shell,
        N64ActiveGeometryContext context,
        out N64CollisionTriggerAnalysis analysis)
    {
        analysis = default;
        if (context.Binding.ObjectCount != shell.Objects.Count
            || !float.IsFinite(context.Scale)
            || context.Scale <= 0f
            || context.Placements.Count == 0)
        {
            return false;
        }

        var objectOwners = new HashSet<int>();
        var participating = 0;
        var renderable = 0;
        var rawGroups = new HashSet<uint>();
        foreach (var placement in context.Placements)
        {
            if ((uint)placement.ObjectIndex >= (uint)shell.Objects.Count
                || !objectOwners.Add(placement.ObjectIndex)
                || shell.Objects[placement.ObjectIndex].MeshIndex != placement.Mesh.NodeIndex)
            {
                return false;
            }

            foreach (var triangle in placement.Mesh.Triangles)
            {
                if (!ParticipatesInCollisionTriggerSurface(triangle))
                    continue;

                participating++;
                if (!TryPositions(shell, context, placement, triangle, out var a, out var b, out var c))
                    return false;

                if (ModelDocumentGeometryAdapter.IsDegenerate(a, b, c))
                    continue;

                renderable++;
                rawGroups.Add(triangle.Flags);
            }
        }

        analysis = new N64CollisionTriggerAnalysis(
            participating,
            renderable,
            rawGroups.Count);
        return renderable > 0;
    }

    /// <summary>
    ///     Appends a single-material debug surface grouped by the complete raw
    ///     blob-B word. Returns zero without mutation if preflight fails.
    /// </summary>
    internal static int PopulateOverlay(
        ModelDocument document,
        PsxMeshFile shell,
        N64ActiveGeometryContext context)
    {
        if (!TryAnalyze(shell, context, out var analysis))
            return 0;

        var groups = new SortedDictionary<uint, GeometryGroup>();
        foreach (var placement in context.Placements)
        {
            foreach (var triangle in placement.Mesh.Triangles)
            {
                if (!ParticipatesInCollisionTriggerSurface(triangle))
                    continue;

                // TryAnalyze proved all three resolutions and their stability;
                // retain a defensive all-or-nothing check before mutation.
                if (!TryVertices(shell, context, placement, triangle,
                        out var a, out var b, out var c,
                        out var i0, out var i1, out var i2))
                {
                    return 0;
                }

                if (!groups.TryGetValue(triangle.Flags, out var group))
                {
                    group = new GeometryGroup();
                    groups.Add(triangle.Flags, group);
                }

                if (context.Binding.IsSkinned)
                {
                    ModelDocumentGeometryAdapter.AddSkinnedTriangle(
                        group.Vertices,
                        group.Indices,
                        group.Influences,
                        a,
                        ModelBoneInfluences.Single(i0),
                        b,
                        ModelBoneInfluences.Single(i1),
                        c,
                        ModelBoneInfluences.Single(i2));
                }
                else
                {
                    ModelDocumentGeometryAdapter.AddTriangle(
                        group.Vertices, group.Indices, a, b, c);
                }
            }
        }

        var triangleCount = groups.Values.Sum(static group => group.Indices.Count / 3);
        if (triangleCount != analysis.RenderableTriangles)
            return 0;

        var materialIndex = document.Materials.Count;
        document.Materials.Add(new RenderMaterial
        {
            Name = "n64_collision_trigger_overlay",
            BaseColor = new Vector4(1f, 0.28f, 0.04f, 0.38f),
            AlphaMode = ModelAlphaMode.Blend,
            DoubleSided = true,
            Unlit = true
        });

        var collisionMesh = new ModelMesh { Name = "n64_collision_trigger_overlay" };
        foreach (var (rawFlags, group) in groups)
        {
            if (group.Indices.Count == 0)
                continue;

            var skin = context.Binding.IsSkinned
                ? new ModelSkinBinding
                {
                    SkeletonIndex = 0,
                    Influences = group.Influences.ToArray()
                }
                : null;
            var primitive = ModelDocumentGeometryAdapter.AddPrimitive(
                collisionMesh,
                $"n64_collision_trigger_raw_0x{rawFlags:X8}",
                materialIndex,
                group.Vertices,
                group.Indices,
                skin);
            primitive?.NativeMetadata.Add(new N64CollisionTriggerRenderMetadata(
                rawFlags,
                (ushort)(rawFlags >> 16),
                (ushort)rawFlags,
                PsxFaceFlags.IsInvisible((ushort)rawFlags)));
        }

        if (collisionMesh.Primitives.Count == 0)
            return 0;

        ModelDocumentGeometryAdapter.AddMeshNode(
            document, "n64_collision_trigger_overlay", collisionMesh);
        ModelDocumentGeometryAdapter.FinalizeTriangleCount(document);
        return triangleCount;
    }

    /// <summary>
    ///     The only interpreted collision/trigger bits. PSX runtime face
    ///     walking rejects function class one before reading its indices; this
    ///     two-bit class is exact across the independent N64/PS1 Rosetta join.
    /// </summary>
    internal static bool ParticipatesInCollisionTriggerSurface(
        N64RenderBankFile.N64Triangle triangle) =>
        (triangle.CollisionTriggerFlags & 0x0003) != 0x0001;

    private static bool TryVertices(
        PsxMeshFile shell,
        N64ActiveGeometryContext context,
        N64PlacedRenderMesh placement,
        N64RenderBankFile.N64Triangle triangle,
        out ModelVertex a,
        out ModelVertex b,
        out ModelVertex c,
        out int i0,
        out int i1,
        out int i2)
    {
        a = b = c = default;
        i0 = i1 = i2 = -1;
        if (!TryPosition(shell, context, placement, triangle.C0, out var p0, out i0)
            || !TryPosition(shell, context, placement, triangle.C1, out var p1, out i1)
            || !TryPosition(shell, context, placement, triangle.C2, out var p2, out i2))
        {
            return false;
        }

        a = new ModelVertex(p0, Vector3.UnitY, Vector4.One, Vector2.Zero);
        b = new ModelVertex(p1, Vector3.UnitY, Vector4.One, Vector2.Zero);
        c = new ModelVertex(p2, Vector3.UnitY, Vector4.One, Vector2.Zero);
        return true;
    }

    private static bool TryPositions(
        PsxMeshFile shell,
        N64ActiveGeometryContext context,
        N64PlacedRenderMesh placement,
        N64RenderBankFile.N64Triangle triangle,
        out Vector3 a,
        out Vector3 b,
        out Vector3 c)
    {
        a = b = c = default;
        return TryPosition(shell, context, placement, triangle.C0, out a, out _)
               && TryPosition(shell, context, placement, triangle.C1, out b, out _)
               && TryPosition(shell, context, placement, triangle.C2, out c, out _);
    }

    private static bool TryPosition(
        PsxMeshFile shell,
        N64ActiveGeometryContext context,
        N64PlacedRenderMesh placement,
        N64RenderBankFile.N64Corner corner,
        out Vector3 position,
        out int jointIndex)
    {
        position = default;
        jointIndex = -1;
        if ((uint)corner.Vertex >= (uint)placement.Mesh.Vertices.Count
            || !context.Binding.TryResolveOffsetObjectIndex(
                placement.ObjectIndex, corner.MatrixIndex, out jointIndex))
        {
            return false;
        }

        var source = placement.Mesh.Vertices[corner.Vertex];
        var offset = PsxMeshSemantics.GetObjectOffset(
            shell, shell.Objects[jointIndex]);
        var local = new Vector3(source.X, source.Y, source.Z) * context.Scale;
        position = PsxMeshSemantics.ToGltfPosition(local + offset);
        return float.IsFinite(position.X)
               && float.IsFinite(position.Y)
               && float.IsFinite(position.Z);
    }

    private sealed class GeometryGroup
    {
        public List<ModelVertex> Vertices { get; } = [];
        public List<int> Indices { get; } = [];
        public List<ModelBoneInfluences> Influences { get; } = [];
    }
}

/// <summary>
///     Preserves one N64 collision/trigger primitive's complete blob-B word.
///     The halves are repeated for consumers that need the proven function
///     class or the independent DISC render state without reinterpreting the
///     opaque remaining bits.
/// </summary>
public sealed record N64CollisionTriggerRenderMetadata(
    uint RawFlags,
    ushort CollisionTriggerFlags,
    ushort FaceFlags,
    bool LoaderInvisible)
    : NativeRenderMetadata("n64_collision_trigger_surface");
