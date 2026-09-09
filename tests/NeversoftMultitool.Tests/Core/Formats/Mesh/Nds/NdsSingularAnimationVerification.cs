using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Gob;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using NeversoftMultitool.Core.Rendering;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Nds;

/// <summary>
///     Shared by explicit corpus tests and the retained integration harness. The oracle
///     is current float GX output at authored integer frames, not hardware pixels or
///     native timing. No source bytes are modified; Apply patches a private copy.
/// </summary>
internal static class NdsSingularAnimationVerification
{
    internal const string Build = "Tony Hawk's Downhill Jam (2006-10-24, DS - Final)";
    internal const string Rom = "Tony Hawk's Downhill Jam (USA).nds";
    internal const string RomSha256 = "D3D79765FC707FE95D8731ABDFE0C5D17761EE48D579FBF257F208E16DF7207E";
    private static readonly Matrix4x4 Basis = new(1, 0, 0, 0, 0, 0, -1, 0, 0, 1, 0, 0, 0, 0, 0, 1);

    internal static readonly Case[] Cases =
    [
        new("perfectbalance", 0x13bacd60, 0xa1a02d12, 81, 4, 1),
        new("mult", 0x2412cbf7, 0x08970161, 81, 4, 1),
        new("boostbank", 0x98696a91, 0x38d94e0c, 81, 4, 1),
        new("boostfull", 0xa076014b, 0xa8d4ed9d, 81, 4, 1),
        new("instantboost", 0xbb8089b5, 0xc01c2516, 81, 4, 1),
        new("cs03", 0x3ef6061d, 0xeaf6a789, 1702, 150, 1),
        new("cs02", 0x49f1368b, 0x56ad44ba, 1641, 128, 10)
    ];

    internal static Result Verify(string sampleBuilds, Case spec, Action<string, byte[]>? save = null,
        Action<string>? progress = null)
    {
        var path = Path.Combine(sampleBuilds, Build, Rom);
        using var heldRom = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var romBefore = Convert.ToHexString(SHA256.HashData(heldRom));
        Require(romBefore == RomSha256, "Pinned DHJ ROM differs");
        var cart = ArchiveAssetBackend.TryOpen(path) ?? throw new InvalidDataException("Cart open failed");
        using var cartFs = cart.FileSystem;
        var gobEntry = cart.FindByPath("vvobj/generated/gob/main.gob") ?? throw new InvalidDataException("Missing GOB");
        var gob = cart.TryOpenNested(gobEntry) ?? throw new InvalidDataException("GOB open failed");
        using var gobFs = gob.FileSystem;
        var bindings = NdsCartManifests.ReadAnimationBindings(cartFs, gobFs);
        Require(bindings.TryGetValue((spec.Id, spec.Id), out var animationId) && animationId == spec.AnimationId,
            spec.Name + ": ownership binding differs");
        var entries = gob.Entries.ToDictionary(e => e.Crc);
        var geometryEntry = entries[GobNames.Hash($".\\{spec.Id:x8}.{spec.Id:x8}.geometry.bin")];
        var data = gob.ReadEntryBytes(geometryEntry);
        var clipData = gob.ReadEntryBytes(entries[GobNames.Hash($".\\{spec.AnimationId:x8}.animation.bin")]);
        Require(NdsGeometryFile.TryParseValidated(data, out var geometry), "Geometry parse");
        Require(NdsAnimationFile.TryParse(clipData, out var clip), "Animation parse");
        Require(clip!.Frames == spec.Frames, "Frame census changed");
        var bind = NdsGxInterpreter.RunInterpreter(data, geometry!);
        var provenances = bind.UsedMatrices.Keys.Order().ToArray();
        var singularBinds = bind.UsedMatrices.Values.Count(m => !Matrix4x4.Invert(m, out _));
        Require(singularBinds == spec.SingularBinds, "Singular bind census changed");
        var textures = NdsModelCompanions.TryResolveTextures(new ArchiveAssetSource(gob, geometryEntry), spec.Id);
        var document = new ModelDocument { Name = spec.Name };
        Require(NdsAnimatedModelWriter.TryPopulate(document, data, geometry!, [(spec.Name, clip)], textures) == 1,
            spec.Name + ": singular animation still rejected");
        Require(document.Skeletons.Count == 1 && document.Animations.Count == 1, "Skeleton / clip census");
        Require(document.Skeletons[0].Bones.Count == provenances.Length, "Provenance-to-joint census");
        Require(document.Skeletons[0].Bones.All(b => b.InverseBindMatrix == Matrix4x4.Identity),
            "Raw-local route must use identity inverse binds");
        Require(document.TriangleCount == spec.Triangles, "Animated posed-space topology changed");
        Require(document.Materials.Count == 1 && document.Textures.Count == (spec.Triangles == 4 ? 1 : 0),
            "Pinned source material/texture census changed");
        var channels = document.Animations[0].Channels;
        Require(channels.Count == provenances.Length * 3, "Complete TRS channels");
        Require(channels.All(c => c.Times.Length == spec.Frames && c.Values.All(float.IsFinite)),
            "Every source key must be finite and retained");
        var zeros = channels.Where(c => c.Property == ModelAnimationProperty.Scale)
            .Sum(c => c.Values.Count(v => v.Equals(0f)));
        Require(zeros == spec.SingularBinds * spec.Frames, "Authored zero scale census was replaced or lost");

        var staticDocument = new ModelDocument { Name = spec.Name + "_static" };
        NdsGeometryWriter.PopulateNdsGeometry(staticDocument, geometry!, bind.Groups, textures);
        Require(
            staticDocument.TriangleCount == spec.Triangles && staticDocument.Skeletons.Count == 0 &&
            staticDocument.Animations.Count == 0,
            "Static control changed");
        CheckMaterialDocuments(staticDocument, document);
        var (glb, triangles) = new GltfModelExporter().BuildGlbBytes(document);
        var (staticGlb, staticTriangles) = new GltfModelExporter().BuildGlbBytes(staticDocument);
        Require(glb != null && triangles == spec.Triangles && staticGlb != null && staticTriangles == spec.Triangles,
            "Exporter triangle census");
        save?.Invoke(spec.Name + ".glb", glb!);
        save?.Invoke(spec.Name + "_static.glb", staticGlb!);
        var model = Read(glb!);
        var staticModel = Read(staticGlb!);
        Require(model.LogicalAnimations.Count == 1 && model.LogicalSkins.Count == 1, "Serialized clip / skin census");
        var skin = model.LogicalSkins[0];
        Require(skin.JointsCount == provenances.Length, "Serialized joint census");
        for (var i = 0; i < skin.JointsCount; i++)
        {
            Require(skin.GetJoint(i).InverseBindMatrix == Matrix4x4.Identity,
                "Serialized inverse bind must stay identity");
        }

        var serializedZeros = model.LogicalAnimations[0].Channels
            .Where(c => c.TargetNodePath == PropertyPath.scale)
            .SelectMany(c => c.GetScaleSampler().GetLinearKeys())
            .Count(k => k.Value.X.Equals(0f) || k.Value.Y.Equals(0f) || k.Value.Z.Equals(0f));
        Require(serializedZeros > 0, "Serialized authored zero scales missing");
        var expected = SelectCorners(bind.Groups);
        CheckSerializedLocals(model, expected, provenances, bind.Groups);
        var staticScene = GlbModelLoader.Load(staticModel, null, 0);
        var bindScene = GlbModelLoader.Load(model, null, 0);
        double maxError = 0, maxRelative = 0;
        long compared = 0;
        CompareScene(staticScene, bind.Groups, expected, ref maxError, ref maxRelative, ref compared);
        CompareScene(bindScene, bind.Groups, expected, ref maxError, ref maxRelative, ref compared);
        CheckSceneMaterials(staticScene, bindScene);
        var newlyDrawable = new Dictionary<(int Group, int Triangle), int>();
        for (var frame = 0; frame < spec.Frames; frame++)
        {
            var patched = NdsPoseScatter.Apply(data, geometry!, clip, frame);
            var posed = NdsGxInterpreter.RunInterpreter(patched, geometry!);
            Require(
                posed.Groups.Count == bind.Groups.Count && posed.UsedMatrices.Keys.Order().SequenceEqual(provenances),
                "Frame provenance changed");
            for (var g = 0; g < bind.Groups.Count; g++)
            {
                var original = bind.Groups[g];
                var current = posed.Groups[g];
                Require(original.Material == current.Material && original.Indices.SequenceEqual(current.Indices) &&
                        original.Vertices.Count == current.Vertices.Count, "Source geometry state changed");
                for (var v = 0; v < original.Vertices.Count; v++)
                {
                    Require(original.Vertices[v].LocalPosition == current.Vertices[v].LocalPosition &&
                            original.Vertices[v].Matrix == current.Vertices[v].Matrix &&
                            original.Vertices[v].Color == current.Vertices[v].Color &&
                            original.Vertices[v].TexCoord == current.Vertices[v].TexCoord,
                        "Source local vertex state changed");
                }

                for (var i = 0; i + 2 < original.Indices.Count; i += 3)
                {
                    var a = original.Indices[i];
                    var b = original.Indices[i + 1];
                    var c = original.Indices[i + 2];
                    if (Degenerate(original.Vertices[a].Position, original.Vertices[b].Position,
                            original.Vertices[c].Position) &&
                        !Degenerate(current.Vertices[a].Position, current.Vertices[b].Position,
                            current.Vertices[c].Position) &&
                        newlyDrawable.TryAdd((g, i / 3), frame))
                    {
                        progress?.Invoke(
                            $"TOPOLOGY-GAP {spec.Name} group={g} triangle={i / 3} firstDrawableFrame={frame}");
                    }
                }
            }

            var scene = GlbModelLoader.Load(model, model.LogicalAnimations[0], frame / 30f);
            CompareScene(scene, posed.Groups, expected, ref maxError, ref maxRelative, ref compared);
            CheckSceneMaterials(staticScene, scene);
            if (frame % 250 == 0)
            {
                progress?.Invoke($"{spec.Name} frame={frame}/{spec.Frames} maxPositionError={maxError:G9}");
            }
        }

        heldRom.Position = 0;
        Require(Convert.ToHexString(SHA256.HashData(heldRom)) == romBefore, "ROM preservation");
        return new Result(spec.Name, Convert.ToHexString(SHA256.HashData(data)),
            Convert.ToHexString(SHA256.HashData(clipData)),
            spec.Frames, spec.Triangles, provenances.Length, singularBinds, zeros, document.Materials.Count,
            document.Textures.Count, glb!.Length, staticGlb!.Length, compared, maxError, maxRelative,
            newlyDrawable.Count,
            newlyDrawable.Take(32).Select(x => $"group={x.Key.Group},triangle={x.Key.Triangle},frame={x.Value}")
                .ToArray());
    }

    private static Corners[] SelectCorners(IReadOnlyList<NdsGeometryGroup> groups)
    {
        var result = new List<Corners>();
        var mesh = 0;
        for (var g = 0; g < groups.Count; g++)
        {
            var group = groups[g];
            if (group.Indices.Count == 0)
            {
                continue;
            }

            var name = $"mesh_{mesh++:D3}";
            var corners = new List<int>();
            for (var i = 0; i + 2 < group.Indices.Count; i += 3)
            {
                var a = group.Indices[i];
                var b = group.Indices[i + 1];
                var c = group.Indices[i + 2];
                if (!Degenerate(group.Vertices[a].Position, group.Vertices[b].Position, group.Vertices[c].Position))
                {
                    corners.AddRange([a, b, c]);
                }
            }

            if (corners.Count > 0)
            {
                result.Add(new Corners(name, g, [.. corners]));
            }
        }

        return [.. result];
    }

    private static bool Degenerate(Vector3 a, Vector3 b, Vector3 c)
    {
        if (!Finite(a) || !Finite(b) || !Finite(c))
        {
            return true;
        }

        var ab = Vector3.DistanceSquared(a, b);
        var bc = Vector3.DistanceSquared(b, c);
        var ca = Vector3.DistanceSquared(c, a);
        if (ab <= 1e-8f || bc <= 1e-8f || ca <= 1e-8f)
        {
            return true;
        }

        var longest = Math.Max(ab, Math.Max(bc, ca));
        return Vector3.Cross(b - a, c - a).LengthSquared() <= 1e-8f * Math.Min(1, longest * longest);
    }

    private static void CompareScene(RenderScene scene, IReadOnlyList<NdsGeometryGroup> groups, Corners[] expected,
        ref double maxError, ref double maxRelative, ref long compared)
    {
        Require(scene.Submeshes.Count == expected.Length, "CPU mesh census changed");
        foreach (var corners in expected)
        {
            var mesh = scene.Submeshes.Single(m => m.MeshName == corners.MeshName);
            var group = groups[corners.Group];
            Require(mesh.Triangles.Length == corners.Indices.Length,
                corners.MeshName + ": serialized topology dropped/reordered triangles");
            Require(mesh.Positions.All(float.IsFinite) && (mesh.Normals == null || mesh.Normals.All(float.IsFinite)),
                "Nonfinite CPU position/normal");
            for (var i = 0; i < corners.Indices.Length; i++)
            {
                var source = group.Vertices[corners.Indices[i]];
                var actualIndex = mesh.Triangles[i];
                var expectedPosition = ToGltf(source.Position);
                var actualPosition = V3(mesh.Positions, actualIndex);
                var error = Vector3.Distance(expectedPosition, actualPosition);
                var relative = error / Math.Max(1, expectedPosition.Length());
                maxError = Math.Max(maxError, error);
                maxRelative = Math.Max(maxRelative, relative);
                compared++;
                Require(relative <= 1e-6,
                    $"{corners.MeshName}: corner {i} expected {expectedPosition}, actual {actualPosition}, error {error:G9}, relative {relative:G9}");
                var expectedUv = source.TexCoord * (group.Material.HasTexture
                    ? new Vector2(1f / group.Material.TextureWidth, 1f / group.Material.TextureHeight)
                    : Vector2.One);
                Require(mesh.TexCoords != null && Vector2.Distance(expectedUv,
                        new Vector2(mesh.TexCoords[actualIndex * 2], mesh.TexCoords[actualIndex * 2 + 1])) <= 1e-6f,
                    "UV mismatch");
                Require(mesh.VertexColors != null, "Missing vertex color");
                var color = new Vector4(mesh.VertexColors![actualIndex * 4], mesh.VertexColors[actualIndex * 4 + 1],
                    mesh.VertexColors[actualIndex * 4 + 2], mesh.VertexColors[actualIndex * 4 + 3]);
                Require(Vector4.Distance(color, source.Color) <= 4f / 65535f, "Vertex color mismatch");
            }
        }
    }

    private static void CheckSerializedLocals(ModelRoot model, Corners[] expected, int[] provenances,
        IReadOnlyList<NdsGeometryGroup> groups)
    {
        // Raw coordinates must survive writing, independently of the CPU skin result.
        foreach (var corners in expected)
        {
            var mesh = model.LogicalMeshes.Single(m => m.Name == corners.MeshName);
            Require(mesh.Primitives.Count == 1, "Unexpected primitive split");
            var primitive = mesh.Primitives[0];
            var indices = primitive.GetIndexAccessor().AsIndicesArray();
            Require(indices.Count == corners.Indices.Length, "Serialized triangle loss");
            var positions = primitive.GetVertexAccessor("POSITION").AsVector3Array();
            var joints = primitive.GetVertexAccessor("JOINTS_0").AsVector4Array();
            var weights = primitive.GetVertexAccessor("WEIGHTS_0").AsVector4Array();
            for (var v = 0; v < joints.Count; v++)
            {
                Require(joints[v].X >= 0 && joints[v].X < provenances.Length && weights[v] == new Vector4(1, 0, 0, 0),
                    "Serialized rigid influence invalid");
            }

            for (var i = 0; i < corners.Indices.Length; i++)
            {
                var source = groups[corners.Group].Vertices[corners.Indices[i]];
                var v = (int)indices[i];
                Require(positions[v] == ToGltf(source.LocalPosition), "Raw local vertex was changed");
                Require(provenances[(int)joints[v].X] == source.Matrix, "Raw local vertex bound to wrong provenance");
            }
        }
    }

    private static bool ExactComponentMatch(float expected, float actual)
    {
        // Metadata equality must remain exact; NaN must still fail the comparison.
        return !float.IsNaN(expected) && expected.Equals(actual);
    }

    private static void CheckMaterialDocuments(ModelDocument a, ModelDocument b)
    {
        Require(a.Materials.Count == b.Materials.Count && a.Textures.Count == b.Textures.Count,
            "Material/texture census changed");
        for (var i = 0; i < a.Materials.Count; i++)
        {
            var x = a.Materials[i];
            var y = b.Materials[i];
            Require(x.Name == y.Name && x.BaseColor == y.BaseColor && x.TextureIndex == y.TextureIndex &&
                    x.AlphaMode == y.AlphaMode && ExactComponentMatch(x.AlphaCutoff, y.AlphaCutoff) && x.DoubleSided == y.DoubleSided &&
                    x.Unlit == y.Unlit,
                "Material binding changed");
        }

        for (var i = 0; i < a.Textures.Count; i++)
        {
            var x = a.Textures[i];
            var y = b.Textures[i];
            Require(x.Name == y.Name && x.NativeChecksum == y.NativeChecksum && x.WrapU == y.WrapU &&
                    x.WrapV == y.WrapV &&
                    x.NearestFilter == y.NearestFilter && (x.PngBytes ?? []).SequenceEqual(y.PngBytes ?? []),
                "Texture bytes / sampler changed");
        }
    }

    private static void CheckSceneMaterials(RenderScene a, RenderScene b)
    {
        foreach (var x in a.Submeshes)
        {
            var y = b.Submeshes.Single(m => m.MeshName == x.MeshName);
            Require(x.TextureWidth == y.TextureWidth && x.TextureHeight == y.TextureHeight &&
                    (x.TextureData ?? []).SequenceEqual(y.TextureData ?? []) && x.IsDoubleSided == y.IsDoubleSided &&
                    ExactComponentMatch(x.BaseColorR, y.BaseColorR) && ExactComponentMatch(x.BaseColorG, y.BaseColorG) && ExactComponentMatch(x.BaseColorB, y.BaseColorB) &&
                    ExactComponentMatch(x.BaseColorA, y.BaseColorA) &&
                    x.AlphaMode == y.AlphaMode && ExactComponentMatch(x.AlphaCutoff, y.AlphaCutoff),
                "CPU material / texture binding changed");
        }
    }

    internal static void VerifySynthetic(int variant, Action<string, byte[]>? save = null)
    {
        Require(variant is >= 0 and <= 3, "Synthetic variant");
        // 0: locally collinear, 1: coincident locals, 2: collapsed posed,
        // 3: identical locals and influences. Only the first two are real triangles.
        Vector3[] locals = variant switch
        {
            1 or 3 => [Vector3.Zero, Vector3.Zero, Vector3.Zero],
            0 => [Vector3.Zero, Vector3.UnitX, Vector3.UnitX * 2],
            _ => [Vector3.Zero, Vector3.UnitX, Vector3.UnitY]
        };
        var targets = variant < 2
            ? new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY }
            : new[] { Vector3.Zero, Vector3.UnitX, Vector3.Zero };
        var group = new NdsGeometryGroup { Material = new NdsMaterialKey(0, 0, 31u << 16, -1) };
        var document = new ModelDocument { Name = "singular_synthetic_" + variant, PreserveVertexNormals = true };
        var skeleton = new ModelSkeleton { Name = "skeleton" };
        for (var i = 0; i < 3; i++)
        {
            var transform = Matrix4x4.CreateScale(1, 1, 0);
            transform.Translation = targets[i] - Vector3.Transform(locals[i], transform);
            skeleton.Bones.Add(new ModelBone
            {
                Name = "joint_" + i,
                LocalTransform = Matrix4x4.Transpose(Basis) * transform * Basis
            });
            var posed = variant == 3 ? Vector3.Zero : targets[i];
            group.Vertices.Add(new NdsVertex(posed, Vector4.One, Vector2.Zero, variant == 3 ? 0 : i)
            { LocalPosition = locals[i] });
        }

        group.Indices.AddRange([0, 1, 2]);
        document.Skeletons.Add(skeleton);
        var header = new byte[92];
        BinaryPrimitives.WriteUInt32LittleEndian(header, 4);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(60), 84);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(68), 84);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(72), 88);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(76), 8);
        Require(NdsGeometryFile.TryParseValidated(header, out var geometry), "Synthetic geometry header");
        NdsGeometryWriter.PopulateNdsGeometry(document, geometry!, [group], skin: new NdsSkinAssignment
        {
            SkeletonIndex = 0,
            BoneByProvenance = new Dictionary<int, int> { [0] = 0, [1] = 1, [2] = 2 },
            UseLocalPositions = true
        });
        Require(document.TriangleCount == (variant < 2 ? 1 : 0), "Posed-space triangle filtering");
        if (variant >= 2)
        {
            return;
        }

        var (glb, triangles) = new GltfModelExporter().BuildGlbBytes(document);
        Require(glb != null && triangles == 1, "Synthetic GLB export");
        save?.Invoke(document.Name + ".glb", glb!);
        var scene = GlbModelLoader.Load(Read(glb!), null, 0);
        double error = 0, relative = 0;
        long compared = 0;
        CompareScene(scene, [group], SelectCorners([group]), ref error, ref relative, ref compared);
    }

    private static ModelRoot Read(byte[] bytes)
    {
        return ModelRoot.ReadGLB(new MemoryStream(bytes, false));
    }

    private static Vector3 ToGltf(Vector3 v)
    {
        return new Vector3(v.X, v.Z, -v.Y);
    }

    private static Vector3 V3(float[] a, int i)
    {
        return new Vector3(a[i * 3], a[i * 3 + 1], a[i * 3 + 2]);
    }

    private static bool Finite(Vector3 v)
    {
        return float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
    }

    internal static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidDataException(message);
        }
    }

    internal sealed record Case(string Name, uint Id, uint AnimationId, int Frames, int Triangles, int SingularBinds);

    internal sealed record Result(
        string Name,
        string GeometrySha256,
        string AnimationSha256,
        int Frames,
        int Triangles,
        int Bones,
        int SingularBinds,
        int ZeroScaleValues,
        int Materials,
        int Textures,
        int AnimatedGlbBytes,
        int StaticGlbBytes,
        long ComparedCorners,
        double MaxPositionError,
        double MaxRelativePositionError,
        int NewlyDrawableBindRejectedTriangles,
        string[] NewlyDrawableWitnesses);

    // Map each exported mesh to ordered GX corner indices selected in the BIND
    // posed space. Animated frames intentionally do not re-filter topology.
    private sealed record Corners(string MeshName, int Group, int[] Indices);
}