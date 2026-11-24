using System.Numerics;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Builds a THUG / THUG2 / Sk8land <c>S3D</c> model as 3D geometry: the one
///     animated part at the pose stream's frame 0, plus each static part at that
///     frame's translation. Faces group into one primitive per material byte, and
///     every corner carries its authored 6.2 fixed-point texel of the library's
///     64×64 page — composited at load, and rebuilt from the ROM for the rider by
///     <see cref="GbaS3DRiderTexturePage" /> for one stated pro. Where no page can
///     be built (the single-part models share none) the materials are
///     <b>diagnostic</b> colours named as such. Normals are computed facets; the
///     format stores none, and the static parts' rotation is exposed but never
///     applied.
/// </summary>
internal static class GbaS3DGeometryWriter
{
    /// <summary>Model-unit → GLB scale, matching the other GBA riders.</summary>
    public const float Scale = 2f;

    private const int StaticFrame = 0;

    public static void Populate(ModelDocument document, GbaS3DNativeSource native)
    {
        var model = Locate(native);
        Populate(document, native, model, PoseOf(model, StaticFrame), null);
    }

    internal static void Populate(ModelDocument document, GbaS3DNativeSource native,
        GbaS3DModel.ModelInfo model, Vector3[] pose, GbaMorphTargets? morphTargets)
    {
        var name = native.Pro?.Name ?? ModelName(model);
        var faces = GbaS3DModel.ReadFaces(model);
        if (native.Pro is { } pro)
        {
            faces.RemoveAll(face => !pro.DrawsFace(face));
        }
        var bases = PartBases(model);
        var normals = morphTargets == null ? null : AverageVertexNormals(faces, bases, pose);

        var portrait = native.Pro is null ? null : GbaSkaterPortrait.Builder.ForS3DRider(model.Parts.Count);
        int? pageTexture = null;
        if (model.Parts.Count > 1 && GbaS3DRiderTexturePage.TryBuildRider(native.Rom, native.ProIndex) is { } page)
        {
            document.Textures.Add(new ModelTexture
            {
                Name = native.Pro is null ? name + "_page" : $"rider_{native.ProIndex:D2}_page",
                PngBytes = ImageWriter.WritePngToMemory(GbaRiderPage.Size, GbaRiderPage.Size, page.ToRgba()),
                WrapU = ModelTextureWrap.ClampToEdge,
                WrapV = ModelTextureWrap.ClampToEdge,
                // The cartridge scanline loop copies one indexed texel per pixel from this 64-wide page.
                NearestFilter = true
            });
            pageTexture = document.Textures.Count - 1;
        }
        else if (native.Pro is not null)
        {
            throw new InvalidDataException($"The cartridge does not provide a supported complete outfit and deck for {name}.");
        }

        var mesh = new ModelMesh { Name = name };
        foreach (var group in faces.GroupBy(static f => f.Material).OrderBy(static g => g.Key))
        {
            var materialIndex = document.Materials.Count;
            document.Materials.Add(pageTexture == null
                ? new RenderMaterial
                {
                    Name = $"{name}_m{group.Key:D3}_debug",
                    BaseColor = DiagnosticColour(group.Key)
                }
                : new RenderMaterial
                {
                    Name = $"{name}_m{group.Key:D3}",
                    TextureIndex = pageTexture.Value,
                    AlphaMode = native.Pro is null ? ModelAlphaMode.Opaque : ModelAlphaMode.Mask,
                    AlphaCutoff = 0.5f
                });

            var vertices = new List<ModelVertex>();
            var indices = new List<int>();
            var sources = morphTargets == null ? null : new List<int>();
            foreach (var face in group)
            {
                var firstVertex = vertices.Count;
                AppendFace(vertices, indices, sources, pose, normals, bases, face, morphTargets);
                if (vertices.Count > firstVertex)
                {
                    portrait?.Record(face.Part, face.V0, face.V1, face.V2, mesh.Primitives.Count, firstVertex);
                }
            }

            ModelDocumentGeometryAdapter.AddPrimitive(
                mesh, $"m{group.Key:D3}", materialIndex, vertices, indices,
                morphTargets: sources == null ? null : morphTargets!.ForPrimitive(sources));
        }

        ModelDocumentGeometryAdapter.AddMeshNode(document, name, mesh);
        ModelDocumentGeometryAdapter.FinalizeTriangleCount(document);
        native.Portrait = portrait?.Build();
    }

    /// <summary>The model whose header this carved record is, located by content.</summary>
    internal static GbaS3DModel.ModelInfo Locate(GbaS3DNativeSource native)
    {
        if (native.Pro is { } pro)
        {
            var rider = GbaS3DModel.TryReadAt(native.Rom, pro.ModelOffset);
            if (rider is null || rider.Parts.Count < 2 ||
                !native.Rom.AsSpan(pro.ModelOffset, GbaS3DModel.HeaderSize).SequenceEqual(native.Record))
            {
                throw new InvalidDataException("The roster's rider does not match its cartridge model header.");
            }
            return rider;
        }

        return GbaS3DModel.FindModels(native.Rom).FirstOrDefault(model =>
                   native.Rom.AsSpan(model.Offset, GbaS3DModel.HeaderSize).SequenceEqual(native.Record))
               ?? throw new InvalidDataException("The record is not an S3D header of the companion ROM");
    }

    /// <summary>
    ///     The model's export name, from its ROM address so the six-plus
    ///     models of a cart stay distinguishable.
    /// </summary>
    internal static string ModelName(GbaS3DModel.ModelInfo model)
    {
        return model.Parts.Count > 1 ? "rider" : $"model_{model.Offset:X6}";
    }

    /// <summary>Each part's base into the flat pose array; faces index part-local.</summary>
    internal static int[] PartBases(GbaS3DModel.ModelInfo model)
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
    ///     vertices, then each static part's stored vertices moved by that frame's
    ///     translation. The rotation beside it is deliberately not applied.
    /// </summary>
    internal static Vector3[] PoseOf(GbaS3DModel.ModelInfo model, int frame)
    {
        var pose = new List<Vector3>(model.VertexCount);
        for (var part = 0; part < model.Parts.Count; part++)
        {
            var vertices = GbaS3DModel.ReadPartVertices(model, part, frame);
            var rigid = GbaS3DModel.ReadRigidPose(model, part, frame);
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

    internal static Vector2 ToTexCoord(GbaS3DModel.TexCoord t)
    {
        return new Vector2(t.U / (4f * GbaS3DModel.TexturePageSize), t.V / (4f * GbaS3DModel.TexturePageSize));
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
        Vector3[] pose, Vector3[]? normals, int[] bases, GbaS3DModel.Face face, GbaMorphTargets? morphTargets)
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
        // A face collapsed in a clip's first pose can open on the very next frame.
        if (ModelDocumentGeometryAdapter.IsDegenerate(a, b, c) &&
            (morphTargets == null || morphTargets.DeltasByTarget.All(delta =>
                ModelDocumentGeometryAdapter.IsDegenerate(a + delta[s0], b + delta[s1], c + delta[s2]))))
        {
            return;
        }
        var faceNormal = Vector3.Cross(b - a, c - a);
        faceNormal = faceNormal.LengthSquared() < 1e-12f ? Vector3.UnitY : Vector3.Normalize(faceNormal);

        var before = vertices.Count;
        vertices.Add(new ModelVertex(a, normals?[s0] ?? faceNormal, Vector4.One, ToTexCoord(face.T0)));
        vertices.Add(new ModelVertex(b, normals?[s1] ?? faceNormal, Vector4.One, ToTexCoord(face.T1)));
        vertices.Add(new ModelVertex(c, normals?[s2] ?? faceNormal, Vector4.One, ToTexCoord(face.T2)));
        indices.Add(before);
        indices.Add(before + 1);
        indices.Add(before + 2);
        sources?.Add(s0);
        sources?.Add(s1);
        sources?.Add(s2);
    }

    private static Vector3[] AverageVertexNormals(
        List<GbaS3DModel.Face> faces, int[] bases, Vector3[] pose)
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
