using System.Numerics;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Builds a THPS4 GBA model as 3D geometry: the animated part at the pose
///     stream's frame 0, plus each rigid part (the rider's head and deck) at that
///     frame's translation. Faces group into one primitive per material byte.
///     Every corner carries its authored texture coordinate — 6.2 fixed-point
///     texels of the library's 64×64 page — and the page itself is rebuilt from
///     the ROM by <see cref="GbaThps4RiderTexturePage" /> the way the game
///     composites it at load, for one stated outfit and deck. Where that cannot be
///     built the materials fall back to <b>diagnostic</b> colours named as such.
///     Normals are computed facets; the format stores none.
///     <para>
///         <b>The rigid parts' rotation is not applied</b> (see
///         <see cref="GbaThps4RiderModel" /> — one part corroborates an Euler
///         convention and the other picks a different one, so it stays a fit).
///         At frame 0 that costs almost nothing: the deck's three fields are
///         0.4°/0°/0.4° and the head's 0.4°/0°/11.2°, so the static export is
///         faithful. Across the pose stream it is not — no frame has both parts within
///         ±5° — so an animated export translates the head and deck without spinning
///         them, which <see cref="GbaThps4RiderAnimatedWriter" /> states.
///     </para>
/// </summary>
internal static class GbaThps4RiderGeometryWriter
{
    /// <summary>
    ///     Model-unit → GLB scale, matching THPS3's rider so the two carts'
    ///     models come out the same size.
    /// </summary>
    public const float Scale = 2f;

    private const int StaticFrame = 0;

    public static void Populate(
        ModelDocument document, GbaThps4RiderNativeSource native, GbaMorphTargets? morphTargets = null)
    {
        var model = Locate(native);
        Populate(document, model, model.Index == 0 ? GbaThps4RiderTexturePage.TryBuildRider(native.Rom) : null,
            morphTargets);
    }

    /// <summary>Uses a validated standalone payload and its explicitly selected texture page.</summary>
    internal static void Populate(ModelDocument document, GbaThps4RiderModel.ModelInfo model,
        GbaRiderPage? texturePage = null, GbaMorphTargets? morphTargets = null,
        Func<int, Vector3[]>? poseReader = null, IReadOnlyList<GbaThps4RiderModel.Face>? selectedFaces = null)
    {
        var name = ModelName(model);
        var faces = selectedFaces?.ToList() ?? GbaThps4RiderModel.ReadFaces(model);
        var bases = PartBases(model);
        var pose = poseReader?.Invoke(StaticFrame) ?? PoseOf(model, StaticFrame);
        var normals = morphTargets == null ? null : AverageVertexNormals(faces, bases, pose);

        // The rider's page is composited into IWRAM at load and rebuildable from the
        // ROM; which outfit and deck a character wears is runtime state, so the
        // first of each is a STATED choice. The other models share no page.
        int? pageTexture = null;
        if (texturePage is { } page)
        {
            document.Textures.Add(new ModelTexture
            {
                Name = name + "_page",
                PngBytes = ImageWriter.WritePngToMemory(
                    GbaRiderPage.Size, GbaRiderPage.Size, page.ToRgba()),
                WrapU = ModelTextureWrap.ClampToEdge,
                WrapV = ModelTextureWrap.ClampToEdge
            });
            pageTexture = document.Textures.Count - 1;
        }

        var mesh = new ModelMesh { Name = name };
        foreach (var group in faces.GroupBy(static f => f.Material).OrderBy(static g => g.Key))
        {
            var materialIndex = document.Materials.Count;
            document.Materials.Add(pageTexture == null
                ? new RenderMaterial
                {
                    Name = $"{name}_m{group.Key:D2}_debug",
                    BaseColor = DiagnosticColour(group.Key)
                }
                : new RenderMaterial
                {
                    Name = $"{name}_m{group.Key:D2}",
                    TextureIndex = pageTexture.Value
                });

            var vertices = new List<ModelVertex>();
            var indices = new List<int>();
            var sources = morphTargets == null ? null : new List<int>();
            foreach (var face in group)
            {
                AppendFace(vertices, indices, sources, pose, normals, bases, face);
            }

            ModelDocumentGeometryAdapter.AddPrimitive(
                mesh, $"m{group.Key:D2}", materialIndex, vertices, indices,
                morphTargets: sources == null ? null : morphTargets!.ForPrimitive(sources));
        }

        ModelDocumentGeometryAdapter.AddMeshNode(document, name, mesh);
        ModelDocumentGeometryAdapter.FinalizeTriangleCount(document);
    }

    /// <summary>The model this carved record names, located by content.</summary>
    internal static GbaThps4RiderModel.ModelInfo Locate(GbaThps4RiderNativeSource native)
    {
        var complex = GbaThps4RiderModel.TryLocate(native.Rom)
                      ?? throw new InvalidDataException("This ROM does not carry the THPS4 model complex");
        foreach (var model in complex.Models)
        {
            var record = native.Rom.AsSpan(
                complex.DirectoryOffset + model.Index * GbaThps4RiderModel.DirectoryRecordSize,
                GbaThps4RiderModel.DirectoryRecordSize);
            if (record.SequenceEqual(native.Record))
            {
                return model;
            }
        }

        throw new InvalidDataException("The record does not belong to the companion ROM's model directory");
    }

    /// <summary>Model 0 is the playable rider; the rest are numbered.</summary>
    internal static string ModelName(GbaThps4RiderModel.ModelInfo model)
    {
        return model.Index == 0 ? "rider" : $"model_{model.Index:D2}";
    }

    /// <summary>
    ///     Each part's base into the flat pose array. Faces index their own
    ///     part's vertices, so a face's corner is <c>base[part] + corner</c>.
    /// </summary>
    internal static int[] PartBases(GbaThps4RiderModel.ModelInfo model)
    {
        var bases = new int[model.Parts.Count];
        var total = 0;
        for (var i = 0; i < model.Parts.Count; i++)
        {
            bases[i] = total;
            total += model.Parts[i].VertexCount;
        }

        return bases;
    }

    /// <summary>
    ///     One frame's complete vertex set in GLB space: the animated part's own
    ///     vertices, then each rigid part's stored vertices moved by that frame's
    ///     proven translation (its rotation is deliberately not applied).
    /// </summary>
    internal static Vector3[] PoseOf(GbaThps4RiderModel.ModelInfo model, int frame)
    {
        var pose = new List<Vector3>(model.VertexCount);
        for (var part = 0; part < model.Parts.Count; part++)
        {
            var vertices = GbaThps4RiderModel.ReadPartVertices(model, part, frame);
            var rigid = GbaThps4RiderModel.ReadRigidPose(model, part, frame);
            var (dx, dy, dz) = rigid == null ? (0, 0, 0) : (rigid.Value.X, rigid.Value.Y, rigid.Value.Z);
            foreach (var v in vertices)
            {
                pose.Add(ToGlb(v[0] + dx, v[1] + dy, v[2] + dz));
            }
        }

        return [.. pose];
    }

    // Model space is z-up; GLB is y-up right-handed: (x, z, -y) preserves chirality.
    internal static Vector3 ToGlb(int x, int y, int z)
    {
        return new Vector3(x * Scale, z * Scale, -y * Scale);
    }

    /// <summary>A 6.2 fixed-point texel byte as a normalised page coordinate.</summary>
    internal static Vector2 ToTexCoord(GbaThps4RiderModel.TexCoord t)
    {
        return new Vector2(t.U / (4f * GbaThps4RiderModel.TexturePageSize),
            t.V / (4f * GbaThps4RiderModel.TexturePageSize));
    }

    private static Vector4 DiagnosticColour(int material)
    {
        var hue = material * 0.618034f % 1f;
        var h = hue * 6f;
        var x = 1f - MathF.Abs(h % 2f - 1f);
        var (r, g, b) = (int)h switch
        {
            0 => (1f, x, 0f),
            1 => (x, 1f, 0f),
            2 => (0f, 1f, x),
            3 => (0f, x, 1f),
            4 => (x, 0f, 1f),
            _ => (1f, 0f, x)
        };
        return new Vector4(0.25f + 0.65f * r, 0.25f + 0.65f * g, 0.25f + 0.65f * b, 1f);
    }

    private static void AppendFace(
        List<ModelVertex> vertices, List<int> indices, List<int>? sources,
        Vector3[] pose, Vector3[]? normals, int[] bases, GbaThps4RiderModel.Face face)
    {
        var s0 = bases[face.Part] + face.V0;
        var s1 = bases[face.Part] + face.V1;
        var s2 = bases[face.Part] + face.V2;
        if (s0 >= pose.Length || s1 >= pose.Length || s2 >= pose.Length)
        {
            return;
        }

        var a = pose[s0];
        var b = pose[s1];
        var c = pose[s2];
        var faceNormal = Vector3.Cross(b - a, c - a);
        faceNormal = faceNormal.LengthSquared() < 1e-12f ? Vector3.UnitY : Vector3.Normalize(faceNormal);

        var before = vertices.Count;
        ModelDocumentGeometryAdapter.AddTriangle(vertices, indices,
            new ModelVertex(a, normals?[s0] ?? faceNormal, Vector4.One, ToTexCoord(face.T0)),
            new ModelVertex(b, normals?[s1] ?? faceNormal, Vector4.One, ToTexCoord(face.T1)),
            new ModelVertex(c, normals?[s2] ?? faceNormal, Vector4.One, ToTexCoord(face.T2)));
        if (sources == null || vertices.Count == before)
        {
            return; // a degenerate triangle the adapter dropped
        }

        sources.Add(s0);
        sources.Add(s1);
        sources.Add(s2);
    }

    // Morph deltas are keyed by base-vertex geometry, so a source vertex must
    // resolve to ONE (position, normal) pair.
    private static Vector3[] AverageVertexNormals(
        List<GbaThps4RiderModel.Face> faces, int[] bases, Vector3[] pose)
    {
        var normals = new Vector3[pose.Length];
        foreach (var face in faces)
        {
            var s0 = bases[face.Part] + face.V0;
            var s1 = bases[face.Part] + face.V1;
            var s2 = bases[face.Part] + face.V2;
            if (s0 >= pose.Length || s1 >= pose.Length || s2 >= pose.Length)
            {
                continue;
            }

            var normal = Vector3.Cross(pose[s1] - pose[s0], pose[s2] - pose[s0]);
            if (normal.LengthSquared() < 1e-12f)
            {
                continue;
            }

            normal = Vector3.Normalize(normal);
            normals[s0] += normal;
            normals[s1] += normal;
            normals[s2] += normal;
        }

        for (var i = 0; i < normals.Length; i++)
        {
            normals[i] = normals[i].LengthSquared() < 1e-12f ? Vector3.UnitY : Vector3.Normalize(normals[i]);
        }

        return normals;
    }
}
