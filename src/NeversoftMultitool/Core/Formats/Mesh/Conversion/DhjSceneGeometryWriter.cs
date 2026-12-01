using System.Numerics;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>All authored DHJ track placements, with native bases baked in source units.</summary>
public static class DhjSceneGeometryWriter
{
    public const int MaximumPlacements = 4096;
    public const int MaximumVertices = 2_000_000;
    public const int MaximumSourceWork = 2_000_000;

    /// <summary>Builds the authored track placements with their bound model and texture assets.</summary>
    /// <param name="load">Returns original member bytes, or null for a missing optional same-stem MTRA.</param>
    public static Result Build(DhjTrackFile track, string name, Func<string, byte[]?> load,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (track.Cells.Sum(cell => (long)cell.Models.Length) > MaximumPlacements)
        {
            throw new InvalidDataException("DHJ scene exceeds 4,096 authored placements");
        }

        var bytes = new Dictionary<string, byte[]?>(StringComparer.Ordinal);
        var models = new Dictionary<(string Member, bool Action), ModelSource>();
        var textures =
            new Dictionary<string, (TextureSource Source, MascotCapsuleTexture Data)>(StringComparer.Ordinal);
        var local =
            new Dictionary<(string Model, string Texture, bool Action), (ModelDocument Document, ModelSource Source,
                uint Mask)>();
        long loadedBytes = 0;
        var vertexBudget = 0L;
        var actionKeyBudget = 0L;
        var sourceWorkBudget = 0L;
        var scene = new ModelDocument { Name = name, PreserveVertexNormals = true };
        scene.NativeMetadata.Add(new DhjLevelCompositionMetadata());
        var textureSlots = new Dictionary<(string Member, string Mode), int>();
        var materialSlots = new Dictionary<(string Texture, string Flags), int>();
        var instances = new List<Instance>();

        // Read every authored binding, including definitions that are not placed.
        foreach (var binding in track.Models)
        {
            Local(binding, true);
        }

        foreach (var cell in track.Cells)
        {
            foreach (var placement in cell.Models)
            {
                token.ThrowIfCancellationRequested();
                var binding = track.Models[placement.Index];
                var asset = Local(binding, true);
                ChargeSourceWork(asset.Source);
                var world = DhjTrackTransforms.Build(cell.Xy, placement, track.StartCell);
                var index = instances.Count;
                var label = $"placement_{index:D4}_{Path.GetFileNameWithoutExtension(binding.Model)}";
                var mesh = new ModelMesh { Name = label };
                foreach (var sourceMesh in asset.Document.Meshes)
                {
                    foreach (var primitive in sourceMesh.Primitives)
                    {
                        vertexBudget += primitive.Vertices.Length;
                        if (vertexBudget > MaximumVertices)
                        {
                            throw new InvalidDataException("DHJ scene exceeds two million expanded vertices");
                        }

                        var transformed = new ModelVertex[primitive.Vertices.Length];
                        for (var vertex = 0; vertex < transformed.Length; vertex++)
                        {
                            if ((vertex & 1023) == 0)
                            {
                                token.ThrowIfCancellationRequested();
                            }

                            var source = primitive.Vertices[vertex];
                            var position = Vector3.Transform(source.Position, world);
                            var normal = Vector3.TransformNormal(source.Normal, world);
                            if (!Finite(position) || !Finite(normal))
                            {
                                throw new InvalidDataException("Nonfinite DHJ world geometry");
                            }

                            normal = normal.LengthSquared() > 0 ? Vector3.Normalize(normal) : Vector3.UnitZ;
                            transformed[vertex] = source with { Position = position, Normal = normal };
                        }

                        mesh.Primitives.Add(new ModelPrimitive
                        {
                            Name = primitive.Name,
                            Vertices = transformed,
                            Indices = primitive.Indices,
                            HasGeneratedFaceNormals = primitive.HasGeneratedFaceNormals,
                            MaterialIndex = Material(binding.Texture, asset.Document, primitive.MaterialIndex)
                        });
                    }
                }

                ModelDocumentGeometryAdapter.AddMeshNode(scene, label, mesh);
                scene.TriangleCount += asset.Document.TriangleCount;
                instances.Add(new Instance(index, label, cell.Xy, placement, binding, asset.Mask,
                    asset.Source.Action != null,
                    Matrix(world), asset.Document.TriangleCount, FindOmitted(asset.Source, asset.Mask, world, token)));
            }
        }

        // f.class constructs Figure directly, without an ActionTable. The
        // separate sky retains its local geometry; runtime camera translation
        // is suppressed by f.a(), not baked into world placement.
        var skyAsset = Local(track.Sky, false);
        ChargeSourceWork(skyAsset.Source);
        foreach (var primitive in skyAsset.Document.Meshes.SelectMany(mesh => mesh.Primitives))
        {
            primitive.NativeMetadata.Add(new PsxSkyRenderMetadata());
        }

        var skyOmitted = FindOmitted(skyAsset.Source, 0, Matrix4x4.Identity, token);
        return new Result(scene, skyAsset.Document, models.Values.ToArray(),
            textures.Values.Select(value => value.Source).ToArray(),
            instances.ToArray(), skyOmitted, skyAsset.Document.TriangleCount);

        byte[]? Read(string member, bool optional = false)
        {
            token.ThrowIfCancellationRequested();
            if (!bytes.TryGetValue(member, out var data))
            {
                data = load(member);
                if (data != null)
                {
                    if (data.Length > 4 * 1024 * 1024)
                    {
                        throw new InvalidDataException("DHJ member exceeds four MiB");
                    }

                    loadedBytes += data.Length;
                    if (loadedBytes > 32L * 1024 * 1024)
                    {
                        throw new InvalidDataException("DHJ scene resources exceed 32 MiB");
                    }
                }

                bytes.Add(member, data);
            }

            if (data == null && !optional)
            {
                throw new FileNotFoundException("Missing authored DHJ scene member", member);
            }

            return data;
        }

        void ChargeSourceWork(ModelSource source)
        {
            token.ThrowIfCancellationRequested();
            sourceWorkBudget += (long)source.Data.Vertices.Length + source.Data.Polygons.Length;
            if (sourceWorkBudget > MaximumSourceWork)
            {
                throw new InvalidDataException(
                    "DHJ transformed-source vertex/polygon work exceeds two million records");
            }
        }

        (ModelDocument Document, ModelSource Source, uint Mask) Local(DhjTrackFile.Binding binding, bool action)
        {
            var key = (binding.Model, binding.Texture, action);
            if (local.TryGetValue(key, out var cached))
            {
                return cached;
            }

            if (!models.TryGetValue((binding.Model, action), out var source))
            {
                var modelBytes = Read(binding.Model)!;
                var model = MascotCapsuleModel.Parse(modelBytes, token);
                var actionMember = Path.ChangeExtension(binding.Model, ".mtra").Replace('\\', '/');
                var actionBytes = action ? Read(actionMember, true) : null;
                var table = actionBytes == null ? null : MascotCapsuleActionTable.Parse(actionBytes, token);
                if (table != null)
                {
                    actionKeyBudget += table.Actions.Sum(clip => clip.DynamicPatterns.Length + clip.Bones.Sum(bone =>
                        (long)(bone.Translation?.Length ?? 0) + (bone.Scale?.Length ?? 0) +
                        (bone.RotationAxis?.Length ?? 0) + (bone.Roll?.Length ?? 0)));
                    if (actionKeyBudget > 100_000)
                    {
                        throw new InvalidDataException("DHJ scene action metadata exceeds 100,000 keys");
                    }
                }

                source = new ModelSource(binding.Model, Hash(modelBytes), model,
                    actionBytes == null ? null : actionMember,
                    actionBytes == null ? null : Hash(actionBytes), table);
                models.Add((binding.Model, action), source);
            }

            if (!textures.TryGetValue(binding.Texture, out var texture))
            {
                var textureBytes = Read(binding.Texture)!;
                var parsed = MascotCapsuleTexture.Parse(textureBytes);
                texture = (new TextureSource(binding.Texture, Hash(textureBytes), parsed.Width, parsed.Height), parsed);
                textures.Add(binding.Texture, texture);
            }

            // Include complete source definitions in the budget even if the
            // selected mask hides polygons; their raw records enter the manifest.
            vertexBudget += source.Data.Polygons.Sum(polygon => (long)polygon.Indices.Length);
            if (vertexBudget > MaximumVertices)
            {
                throw new InvalidDataException("DHJ source and placed vertex budget exceeded");
            }

            ChargeSourceWork(source);
            var document = source.Action == null
                ? MascotCapsuleGeometryWriter.BuildDocument(source.Data,
                    Path.GetFileNameWithoutExtension(binding.Model), texture.Data, token: token)
                : MascotCapsuleGeometryWriter.BuildPosedDocument(source.Data, source.Action, 0, 0,
                    Path.GetFileNameWithoutExtension(binding.Model), texture.Data, token: token);
            cached = (document, source, source.Action?.PatternAt(0, 0) ?? 0);
            local.Add(key, cached);
            return cached;
        }

        int Material(string textureMember, ModelDocument document, int sourceIndex)
        {
            var source = document.Materials[sourceIndex];
            var key = (textureMember, source.Name);
            if (materialSlots.TryGetValue(key, out var slot))
            {
                return slot;
            }

            int? texture = null;
            if (source.TextureIndex is { } sourceTexture)
            {
                var image = document.Textures[sourceTexture];
                var imageKey = (textureMember, image.Name);
                if (!textureSlots.TryGetValue(imageKey, out var imageSlot))
                {
                    imageSlot = scene.Textures.Count;
                    scene.Textures.Add(new ModelTexture
                    {
                        Name = textureMember + "__" + image.Name,
                        PngBytes = image.PngBytes,
                        WrapU = image.WrapU,
                        WrapV = image.WrapV,
                        NearestFilter = image.NearestFilter
                    });
                    textureSlots.Add(imageKey, imageSlot);
                }

                texture = imageSlot;
            }

            slot = scene.Materials.Count;
            scene.Materials.Add(new RenderMaterial
            {
                Name = textureMember + "__" + source.Name,
                TextureIndex = texture,
                BaseColor = source.BaseColor,
                AlphaMode = source.AlphaMode,
                AlphaCutoff = source.AlphaCutoff,
                DoubleSided = source.DoubleSided,
                Unlit = source.Unlit
            });
            materialSlots.Add(key, slot);
            return slot;
        }
    }

    private static OmittedTriangle[] FindOmitted(ModelSource source, uint mask, Matrix4x4 world,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var model = source.Data;
        var matrices = source.Action == null
            ? model.BuildStaticBoneTransforms()
            : model.BuildPosedBoneTransforms(source.Action.Evaluate(0, 0));
        var positions = new Vector3[model.Vertices.Length];
        for (var index = 0; index < model.Bones.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var bone = model.Bones[index];
            for (var vertex = bone.VertexStart; vertex < bone.VertexStart + bone.VertexCount; vertex++)
            {
                if ((vertex & 255) == 0)
                {
                    token.ThrowIfCancellationRequested();
                }

                positions[vertex] =
                    Vector3.Transform(Vector3.Transform(model.Vertices[vertex].ToVector3(), matrices[index]), world);
            }
        }

        var omitted = new List<OmittedTriangle>();
        for (var polygonIndex = 0; polygonIndex < model.Polygons.Length; polygonIndex++)
        {
            if ((polygonIndex & 255) == 0)
            {
                token.ThrowIfCancellationRequested();
            }

            var polygon = model.Polygons[polygonIndex];
            if (!MascotCapsuleGeometryWriter.IsPatternVisible(polygon.PatternIndex, mask))
            {
                continue;
            }

            Check([0, 1, 2]);
            if (polygon.Indices.Length == 4)
            {
                Check([2, 1, 3]);
            }

            void Check(int[] corners)
            {
                var ids = corners.Select(corner => polygon.Indices[corner]).ToArray();
                if (positions[ids[0]] == positions[ids[1]] || positions[ids[1]] == positions[ids[2]] ||
                    positions[ids[2]] == positions[ids[0]])
                {
                    omitted.Add(new OmittedTriangle(polygonIndex, corners, ids));
                }
            }
        }

        return omitted.ToArray();
    }

    public static float[] Matrix(Matrix4x4 m)
    {
        return
        [
            m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
            m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44
        ];
    }

    private static bool Finite(Vector3 value)
    {
        return float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    }

    private static string Hash(byte[] value)
    {
        return Convert.ToHexStringLower(SHA256.HashData(value));
    }

    public sealed record ModelSource(
        string Member,
        string Sha256,
        MascotCapsuleModel Data,
        string? ActionMember,
        string? ActionSha256,
        MascotCapsuleActionTable? Action);

    public sealed record TextureSource(string Member, string Sha256, int Width, int Height);

    public sealed record OmittedTriangle(int SourcePolygonIndex, int[] Corners, int[] SourceVertexIndices);

    public sealed record Instance(
        int Index,
        string Name,
        DhjTrackFile.Pair Cell,
        DhjTrackFile.Placement Placement,
        DhjTrackFile.Binding Binding,
        uint PatternMask,
        bool HasAction,
        float[] WorldMatrix,
        int SubmittedTriangles,
        OmittedTriangle[] OmittedCoincidentTriangles);

    public sealed record Result(
        ModelDocument Scene,
        ModelDocument Sky,
        ModelSource[] Models,
        TextureSource[] Textures,
        Instance[] Instances,
        OmittedTriangle[] SkyOmittedCoincidentTriangles,
        int SkySubmittedTriangles);
}
