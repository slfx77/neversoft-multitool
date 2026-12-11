using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal static class BlendPackageWriter
{
    /// <summary>
    ///     Writes the package of what the document's own visibility group states show
    ///     (<see cref="BlendPackageSelection" />); a document without member groups is written whole.
    /// </summary>
    public static void Write(ModelDocument document, Stream packageStream, string blendPath,
        CancellationToken cancellationToken = default) =>
        WriteSelected(BlendPackageSelection.Select(document), packageStream, blendPath, cancellationToken);

    private static void WriteSelected(ModelDocument document, Stream packageStream, string blendPath,
        CancellationToken cancellationToken)
    {
        var hasGeometry = document.Nodes.Any(static node => node.MeshIndex.HasValue) &&
                          document.Meshes.Any(static mesh => mesh.Primitives.Count > 0);
        var hasSkeleton = document.Skeletons.Any(static skeleton => skeleton.Bones.Count > 0);
        if (!hasGeometry && !hasSkeleton)
        {
            throw new InvalidOperationException(
                $"Blend export requires ModelDocument geometry or a non-empty skeleton. " +
                $"Parser adapter for {document.SourceKind} did not populate either.");
        }

        foreach (var primitive in document.Meshes.SelectMany(static mesh => mesh.Primitives))
        {
            ValidatePrimitive(primitive);
        }

        // New joint-local bindings fail before opening the ZIP or writing any
        // package bytes. Ordinary skeletons retain their existing interpretation.
        BlendJointLocalBinding.Validate(document);
        var worldTransforms = document.NativeSource is DhjWiiCourseNativeSource
            ? DhjWiiStartupPlacement.ResolveWorldTransforms(document, cancellationToken)
            : null;

        using var archive = new ZipArchive(packageStream, ZipArchiveMode.Create, true);
        var textures = WriteTextures(document, archive);
        var (colourPulseChannels, colourPulseCodeMap) = BuildColourPulseChannels(document);
        var meshes = WriteMeshes(document, archive, colourPulseChannels, colourPulseCodeMap, cancellationToken);
        var nodes = document.Nodes.Select((node, index) => new BlendNodeManifest
        {
            Name = node.Name,
            MeshIndex = node.MeshIndex,
            Transform = ToArray(worldTransforms?[index] ?? node.Transform),
            ChildNodeIndices = node.ChildNodeIndices.ToList(),
            NativeMetadata = node.NativeMetadata.Select(NativeRenderMetadataJson.ToDictionary).ToList()
        }).ToList();
        // Joints that turn to the camera are written in their own frames, so Blender can lock and aim their own axes.
        var lockedBillboards = BlendNodeLockedBillboards.Collect(document);
        var skeletons = document.Skeletons
            .Select((skeleton, index) => CreateSkeletonManifest(skeleton, index, lockedBillboards)).ToList();
        var animations = WriteAnimations(document, archive, lockedBillboards);

        var manifest =
            BlendPackageManifest.FromDocument(
                document,
                blendPath,
                textures,
                meshes,
                nodes,
                skeletons,
                animations,
                colourPulseChannels);
        var p8XenImages = new HashSet<uint>();
        for (var i = 0; i < document.Materials.Count; i++)
        {
            if (document.Materials[i].P8XenVertexColor is { } vertexColor)
            {
                manifest.Materials[i].P8XenVertexColor = BlendP8XenVertexColor.Write(archive, vertexColor, p8XenImages);
            }
            if (document.Materials[i].ProvingGroundWater is { } source)
            {
                manifest.Materials[i].ProvingGroundWater = BlendProvingGroundWater.Write(archive, i, source);
            }
            if (document.Materials[i].ProvingGroundSkinLayers is { } layers)
            {
                manifest.Materials[i].ProvingGroundSkinLayers = BlendProvingGroundSkinLayers.Write(archive, i, layers);
            }
        }
        BlendP8Ps3TerrainLighting.WriteMaterials(archive, document, manifest.Materials);
        BlendP8Ps3Wibbler.WriteMaterials(archive, document, manifest.Materials);
        BlendP8Ps3Water.WriteMaterials(archive, document, manifest.Materials, cancellationToken);
        BlendRwBspSourceColor.WriteMaterials(archive, document, manifest.Materials, cancellationToken);
        var manifestEntry = archive.CreateEntry("manifest.json", CompressionLevel.Fastest);
        using var manifestStream = manifestEntry.Open();
        JsonSerializer.Serialize(manifestStream, manifest, BlendPackageManifest.TypeInfo);
    }

    private static void ValidatePrimitive(ModelPrimitive primitive)
    {
        if (primitive.Indices.Length % 3 != 0)
        {
            throw new InvalidDataException(
                $"Mesh primitive '{primitive.Name}' has {primitive.Indices.Length} indices; " +
                "triangle indices must contain complete triples.");
        }
        if (primitive.SecondaryTexCoords is { } coords && coords.Length != primitive.Vertices.Length)
        {
            throw new InvalidDataException(
                $"Mesh primitive '{primitive.Name}' has {coords.Length} secondary UVs for {primitive.Vertices.Length} vertices.");
        }
        primitive.WiiFourLayerUvs?.Validate(primitive);
        primitive.WiiGxBasis?.Validate(primitive);
        if (primitive.P8Ps3TerrainLighting is { } lighting &&
            (lighting.Uv5.Length != primitive.Vertices.Length || lighting.Uv6.Length != primitive.Vertices.Length))
        {
            throw new InvalidDataException($"Primitive '{primitive.Name}' has misaligned terrain lighting UVs.");
        }
        if (primitive.P8Ps3Wibbler is { } wibbler &&
            (wibbler.DiffuseUvs.Length != primitive.Vertices.Length || wibbler.MaskUvs.Length != primitive.Vertices.Length))
        {
            throw new InvalidDataException($"Primitive '{primitive.Name}' has misaligned Wibbler UVs.");
        }
        BlendProvingGroundSkinAttributes.Validate(primitive);
    }

    private static BlendSkeletonManifest CreateSkeletonManifest(ModelSkeleton skeleton, int skeletonIndex,
        IReadOnlyDictionary<(int Skeleton, int Bone), Quaternion> lockedBillboards)
    {
        var jointLocal = skeleton.BindMode == ModelSkeletonBindMode.FlatJointLocalIdentityInverseBind;
        return new BlendSkeletonManifest
        {
            Name = skeleton.Name,
            RootTransform = ToArray(skeleton.RootTransform),
            BindMode = jointLocal ? BlendJointLocalBinding.ManifestMode : null,
            Bones = skeleton.Bones.Select((bone, boneIndex) => CreateBoneManifest(bone, jointLocal,
                LockedBillboardFrame(lockedBillboards, jointLocal, skeletonIndex, boneIndex))).ToList()
        };
    }

    /// <summary>The own frame of a joint that turns to the camera, or null for an ordinary or joint-local bone.</summary>
    private static Quaternion? LockedBillboardFrame(
        IReadOnlyDictionary<(int Skeleton, int Bone), Quaternion> lockedBillboards, bool jointLocal, int skeletonIndex,
        int boneIndex)
    {
        return !jointLocal && lockedBillboards.TryGetValue((skeletonIndex, boneIndex), out var frame)
            ? frame
            : null;
    }

    private static BlendBoneManifest CreateBoneManifest(ModelBone bone, bool jointLocal, Quaternion? lockedBillboardFrame)
    {
        float[]? translation = null;
        float[]? rotation = null;
        float[]? scale = null;
        if (jointLocal)
        {
            if (!ModelTransformDecomposition.TryDecomposeFiniteAffine(
                    bone.LocalTransform, out var s, out var r, out var t))
            {
                throw new InvalidDataException($"Joint-local bone '{bone.Name}' no longer has finite affine TRS.");
            }

            translation = [t.X, t.Y, t.Z];
            rotation = [r.X, r.Y, r.Z, r.W];
            scale = [s.X, s.Y, s.Z];
        }

        var (localTransform, inverseBindMatrix) = lockedBillboardFrame is { } frame
            ? BlendNodeLockedBillboards.RestInFrame(bone, frame)
            : (bone.LocalTransform, bone.InverseBindMatrix);
        return new BlendBoneManifest
        {
            Name = bone.Name,
            ParentIndex = bone.ParentIndex,
            LocalTransform = ToArray(localTransform),
            InverseBindMatrix = ToArray(inverseBindMatrix),
            NodeLockedBillboard = lockedBillboardFrame.HasValue ? BlendNodeLockedBillboards.Declaration : null,
            NativeChecksum = bone.NativeChecksum,
            BindTranslation = translation,
            BindRotation = rotation,
            BindScale = scale
        };
    }

    private static List<BlendTextureManifest> WriteTextures(ModelDocument document, ZipArchive archive)
    {
        var textures = new List<BlendTextureManifest>(document.Textures.Count);
        var wiiChains = WiiGxCoverageMipExport.Collect(document);
        for (var i = 0; i < document.Textures.Count; i++)
        {
            var texture = document.Textures[i];
            PspGeMipChainExport.Validate(texture);
            var texturePath = $"textures/{i:D4}_{SanitizeFileName(texture.Name)}";
            string? rgbaPath = null;
            int? width = null;
            int? height = null;
            if (texture.PngBytes is { Length: > 0 })
            {
                using var input = new MemoryStream(texture.PngBytes, writable: false);
                var image = ImageFrameDecoder.DecodeFirstFrame(input, "PNG",
                    validateCompleteImage: true, skipMetadata: false);
                rgbaPath = $"{texturePath}.rgba";
                width = image.Width;
                height = image.Height;
                var entry = archive.CreateEntry(rgbaPath, CompressionLevel.Fastest);
                using var stream = entry.Open();
                stream.Write(image.Pixels.Span);
            }

            var pspLevels = texture.NativePspMipLevels;
            wiiChains.TryGetValue(i, out var wiiLevels);
            if (pspLevels is not null && wiiLevels is not null)
            {
                throw new InvalidDataException("A Blender texture slot cannot own both a Wii and a PSP mip ladder.");
            }

            textures.Add(new BlendTextureManifest
            {
                Name = texture.Name,
                PngPath = null,
                RgbaPath = rgbaPath,
                Width = width,
                Height = height,
                WrapU = texture.WrapU.ToString(),
                WrapV = texture.WrapV.ToString(),
                NativeChecksum = texture.NativeChecksum,
                NearestFilter = texture.NearestFilter,
                NativePspMipLevels = pspLevels is null ? null : WriteMipLevels(archive, rgbaPath!, texturePath,
                    pspLevels.Select(static mip => (mip.Width, mip.Height, mip.Rgba!))),
                NativeWiiCoverageMipLevels = wiiLevels is null ? null : WriteMipLevels(archive, rgbaPath!, texturePath,
                    wiiLevels.Select(static mip => (mip.Width, mip.Height, mip.Rgba)))
            });
        }

        return textures;
    }

    private static List<BlendTextureMipManifest> WriteMipLevels(ZipArchive archive, string basePath, string prefix,
        IEnumerable<(int Width, int Height, byte[] Rgba)> mipLevels)
    {
        var result = new List<BlendTextureMipManifest>();
        foreach (var mip in mipLevels)
        {
            var level = result.Count;
            var path = level == 0 ? basePath : $"{prefix}.mip{level}.rgba";
            if (level != 0)
            {
                WriteByteBuffer(archive, path, mip.Rgba);
            }
            result.Add(new BlendTextureMipManifest
            {
                Level = level,
                Width = mip.Width,
                Height = mip.Height,
                RgbaPath = path
            });
        }
        return result;
    }

    private static List<BlendMeshManifest> WriteMeshes(
        ModelDocument document,
        ZipArchive archive,
        IReadOnlyList<BlendColourPulseChannelManifest> colourPulseChannels,
        IReadOnlyDictionary<int, byte> colourPulseCodeMap,
        CancellationToken cancellationToken)
    {
        var meshes = new List<BlendMeshManifest>(document.Meshes.Count);
        for (var meshIndex = 0; meshIndex < document.Meshes.Count; meshIndex++)
        {
            var mesh = document.Meshes[meshIndex];
            var morphTargetCount = BlendMorphPackageWriter.TargetCount(mesh);
            var primitives = new List<BlendPrimitiveManifest>(mesh.Primitives.Count);
            for (var primitiveIndex = 0; primitiveIndex < mesh.Primitives.Count; primitiveIndex++)
            {
                var primitive = mesh.Primitives[primitiveIndex];
                var vertexFileName = $"mesh_{meshIndex:D4}_prim_{primitiveIndex:D4}.vertices.bin";
                var indexFileName = $"mesh_{meshIndex:D4}_prim_{primitiveIndex:D4}.indices.bin";
                var vertexPath = $"buffers/{vertexFileName}";
                var indexPath = $"buffers/{indexFileName}";
                WriteVertexBuffer(archive, vertexPath, primitive.Vertices);
                WriteIndexBuffer(archive, indexPath, primitive.Indices);

                BlendSkinManifest? skin = null;
                if (primitive.Skin is { Influences: { Length: > 0 } influences })
                {
                    var skinFileName = $"mesh_{meshIndex:D4}_prim_{primitiveIndex:D4}.skin.bin";
                    var skinPath = $"buffers/{skinFileName}";
                    WriteSkinBuffer(archive, skinPath, influences);
                    skin = new BlendSkinManifest
                    {
                        SkeletonIndex = primitive.Skin.SkeletonIndex,
                        InfluenceBuffer = skinPath,
                        InfluenceCount = influences.Length,
                        InverseBindMatrices = primitive.Skin.InverseBindMatrices?.Select(ToArray).ToArray()
                    };
                }

                string? textureWibblePath = null;
                if (primitive.Vertices.Any(static vertex => vertex.TextureWibble.HasValue))
                {
                    var wibbleFileName = $"mesh_{meshIndex:D4}_prim_{primitiveIndex:D4}.wibble.bin";
                    textureWibblePath = $"buffers/{wibbleFileName}";
                    WriteTextureWibbleBuffer(archive, textureWibblePath, primitive.Vertices);
                }

                string? colourPulsePath = null;
                var colourPulseCodes = BuildColourPulseCodes(
                    primitive.Vertices,
                    colourPulseChannels,
                    colourPulseCodeMap);
                if (colourPulseCodes != null)
                {
                    var pulseFileName = $"mesh_{meshIndex:D4}_prim_{primitiveIndex:D4}.pulse.bin";
                    colourPulsePath = $"buffers/{pulseFileName}";
                    WriteByteBuffer(archive, colourPulsePath, colourPulseCodes);
                }

                string? ndsNormalPath = null;
                if (primitive.NdsNormalWords is { } normalWords)
                {
                    if (normalWords.Length != primitive.Vertices.Length)
                        throw new InvalidDataException($"Invalid DS normal count for {primitive.Name}.");
                    ndsNormalPath = $"buffers/mesh_{meshIndex:D4}_prim_{primitiveIndex:D4}.normals.bin";
                    WriteIndexBuffer(archive, ndsNormalPath, normalWords);
                }
                string? ndsNormalJointsPath = null;
                if (primitive.NdsNormalJoints is { } normalJoints)
                {
                    if (ndsNormalPath is null || normalJoints.Length != primitive.Vertices.Length)
                        throw new InvalidDataException($"Invalid DS normal joint count for {primitive.Name}.");
                    ndsNormalJointsPath = $"buffers/mesh_{meshIndex:D4}_prim_{primitiveIndex:D4}.normaljoints.bin";
                    WriteIndexBuffer(archive, ndsNormalJointsPath, normalJoints);
                }

                primitives.Add(new BlendPrimitiveManifest
                {
                    Name = primitive.Name,
                    MaterialIndex = primitive.MaterialIndex,
                    VertexBuffer = vertexPath,
                    VertexCount = primitive.Vertices.Length,
                    SecondaryTexCoordBuffer = primitive.SecondaryTexCoords is { } secondary
                        ? WriteUvBuffer(archive, meshIndex, primitiveIndex, 1, secondary) : null,
                    WiiFourLayerCoordinates = primitive.WiiFourLayerUvs is { } wii
                        ? new(WriteUvBuffer(archive, meshIndex, primitiveIndex, 2, wii.Uv2),
                            WriteUvBuffer(archive, meshIndex, primitiveIndex, 3, wii.Uv3)) : null,
                    WiiGxNormalBasisBuffer = primitive.WiiGxBasis is { } basis
                        ? WriteWiiBasis(archive, meshIndex, primitiveIndex, basis, cancellationToken) : null,
                    P8Ps3TerrainCoordinates = primitive.P8Ps3TerrainLighting is { } lighting
                        ? new(WriteUvBuffer(archive, meshIndex, primitiveIndex, 5, lighting.Uv5),
                            WriteUvBuffer(archive, meshIndex, primitiveIndex, 6, lighting.Uv6)) : null,
                    P8Ps3WibblerCoordinates = primitive.P8Ps3Wibbler is { } wibbler
                        ? new(WriteUvBuffer(archive, meshIndex, primitiveIndex, 2, wibbler.DiffuseUvs),
                            WriteUvBuffer(archive, meshIndex, primitiveIndex, 3, wibbler.MaskUvs)) : null,
                    ProvingGroundSkinAttributes = BlendProvingGroundSkinAttributes.Write(archive, primitive,
                        meshIndex, primitiveIndex, cancellationToken),
                    IndexBuffer = indexPath,
                    IndexCount = primitive.Indices.Length,
                    TriangleCount = primitive.TriangleCount,
                    Skin = skin,
                    TextureWibbleBuffer = textureWibblePath,
                    NdsNormalBuffer = ndsNormalPath,
                    NdsNormalJointsBuffer = ndsNormalJointsPath,
                    ColourPulseBuffer = colourPulsePath,
                    MorphTargets = BlendMorphPackageWriter.WriteTargets(
                        archive, mesh, meshIndex, primitiveIndex, morphTargetCount),
                    // The corner sources serve the native packet route only; the package draws the baked corners.
                    // The spline-appendage tags serve the native view; the bones carry the ribbon joints' facing.
                    NativeMetadata = primitive.NativeMetadata
                        .Where(static metadata =>
                            metadata is not (PsxSpriteCornerMetadata or PsxSplineRibbonMetadata or PsxScorpionTailMetadata))
                        .Select(NativeRenderMetadataJson.ToDictionary).ToList()
                });
            }

            meshes.Add(new BlendMeshManifest
            {
                Name = mesh.Name,
                Primitives = primitives,
                NativeMetadata = mesh.NativeMetadata.Select(NativeRenderMetadataJson.ToDictionary).ToList()
            });
        }

        return meshes;
    }

    private static (
        List<BlendColourPulseChannelManifest> Channels,
        Dictionary<int, byte> CodeMap) BuildColourPulseChannels(ModelDocument document)
    {
        var result = new List<BlendColourPulseChannelManifest>();
        var codeMap = new Dictionary<int, byte>();
        var table = document.NativeMetadata.OfType<PsxColourPulseTableMetadata>().FirstOrDefault();
        if (table == null)
        {
            return (result, codeMap);
        }

        var referencedCodes = document.Meshes
            .SelectMany(static mesh => mesh.Primitives)
            .SelectMany(static primitive => primitive.Vertices)
            .Select(static vertex => vertex.ColourPulseChannel)
            .Where(static code => code > 0)
            .ToHashSet();

        for (var sourceIndex = 0; sourceIndex < table.Channels.Count && result.Count < byte.MaxValue; sourceIndex++)
        {
            if (!referencedCodes.Contains(sourceIndex + 1))
            {
                continue;
            }

            var channel = table.Channels[sourceIndex];
            if (!TryCreateColourPulseManifest(channel, out var manifest))
            {
                continue;
            }

            result.Add(manifest);
            codeMap[sourceIndex + 1] = checked((byte)result.Count);
        }

        return (result, codeMap);
    }

    private static bool TryCreateColourPulseManifest(
        ModelColourPulseChannel? channel,
        out BlendColourPulseChannelManifest manifest)
    {
        manifest = null!;
        if (channel is not { PortableKeys.Count: > 0, Intervals: not null } ||
            channel.PortableKeys.Count != channel.Intervals.Count ||
            channel.PortableKeys.Count > byte.MaxValue ||
            channel.InitialKeyIndex >= channel.PortableKeys.Count ||
            channel.PortableKeys.Any(static key => !IsFinite(key)))
        {
            return false;
        }

        manifest = new BlendColourPulseChannelManifest
        {
            PortableKeys = channel.PortableKeys.Select(static key => new[] { key.X, key.Y, key.Z, key.W }).ToList(),
            Intervals = channel.Intervals.Select(static interval => (int)interval).ToList(),
            InitialKeyIndex = channel.InitialKeyIndex,
            InitialAccumulator = channel.InitialAccumulator,
            PortableDisplayInterpolation = channel.PortableDisplayInterpolation
        };
        return true;
    }

    private static byte[]? BuildColourPulseCodes(
        ModelVertex[] vertices,
        IReadOnlyList<BlendColourPulseChannelManifest> channels,
        IReadOnlyDictionary<int, byte> codeMap)
    {
        var result = new byte[vertices.Length];
        var hasPulse = false;
        for (var i = 0; i < vertices.Length; i++)
        {
            var vertex = vertices[i];
            if (!codeMap.TryGetValue(vertex.ColourPulseChannel, out var code) ||
                code == 0 || code > channels.Count)
            {
                continue;
            }

            result[i] = code;
            hasPulse = true;
        }

        return hasPulse ? result : null;
    }

    private static bool IsFinite(Vector4 value)
    {
        return float.IsFinite(value.X) && float.IsFinite(value.Y) &&
               float.IsFinite(value.Z) && float.IsFinite(value.W) &&
               value is { X: >= 0f, Y: >= 0f, Z: >= 0f, W: >= 0f };
    }

    private static void WriteByteBuffer(ZipArchive archive, string path, ReadOnlySpan<byte> values)
    {
        var entry = archive.CreateEntry(path, CompressionLevel.Fastest);
        using var stream = entry.Open();
        stream.Write(values);
    }

    private static void WriteVertexBuffer(ZipArchive archive, string path, IReadOnlyList<ModelVertex> vertices)
    {
        var entry = archive.CreateEntry(path, CompressionLevel.Fastest);
        using var stream = entry.Open();
        using var writer = new BinaryWriter(stream);
        foreach (var vertex in vertices)
        {
            writer.Write(vertex.Position.X);
            writer.Write(vertex.Position.Y);
            writer.Write(vertex.Position.Z);
            writer.Write(vertex.Normal.X);
            writer.Write(vertex.Normal.Y);
            writer.Write(vertex.Normal.Z);
            writer.Write(vertex.Color.X);
            writer.Write(vertex.Color.Y);
            writer.Write(vertex.Color.Z);
            writer.Write(vertex.Color.W);
            writer.Write(vertex.TexCoord.X);
            writer.Write(vertex.TexCoord.Y);
        }
    }

    private static void WriteIndexBuffer(ZipArchive archive, string path, IReadOnlyList<int> indices)
    {
        var entry = archive.CreateEntry(path, CompressionLevel.Fastest);
        using var stream = entry.Open();
        using var writer = new BinaryWriter(stream);
        foreach (var index in indices)
        {
            writer.Write(index);
        }
    }

    private static string WriteWiiBasis(ZipArchive archive, int meshIndex, int primitiveIndex,
        WiiGxBasisGeometry basis, CancellationToken token)
    {
        var path = $"buffers/mesh_{meshIndex:D4}_prim_{primitiveIndex:D4}.wii-basis.bin";
        using var stream = archive.CreateEntry(path, CompressionLevel.Fastest).Open();
        using var writer = new BinaryWriter(stream);
        for (var i = 0; i < basis.Corners.Length; i++)
        {
            if ((i & 1023) == 0)
            {
                token.ThrowIfCancellationRequested();
            }
            var corner = basis.Corners[i];
            WriteVector(corner.Normal);
            WriteVector(corner.Tangent);
            WriteVector(corner.Binormal);
        }
        return path;

        void WriteVector(Vector3 value)
        {
            writer.Write(value.X);
            writer.Write(value.Y);
            writer.Write(value.Z);
        }
    }

    private static string WriteUvBuffer(ZipArchive archive, int meshIndex, int primitiveIndex, int uvSet, Vector2[] coords)
    {
        var path = $"buffers/mesh_{meshIndex:D4}_prim_{primitiveIndex:D4}.uv{uvSet}.bin";
        using var stream = archive.CreateEntry(path, CompressionLevel.Fastest).Open();
        using var writer = new BinaryWriter(stream);
        foreach (var uv in coords)
        {
            writer.Write(uv.X);
            writer.Write(uv.Y);
        }
        return path;
    }

    private static List<BlendAnimationManifest> WriteAnimations(ModelDocument document, ZipArchive archive,
        IReadOnlyDictionary<(int Skeleton, int Bone), Quaternion> lockedBillboards)
    {
        var animations = new List<BlendAnimationManifest>(document.Animations.Count);
        for (var animIndex = 0; animIndex < document.Animations.Count; animIndex++)
        {
            var animation = document.Animations[animIndex];
            var channels = new List<BlendAnimationChannelManifest>(animation.Channels.Count);
            for (var channelIndex = 0; channelIndex < animation.Channels.Count; channelIndex++)
            {
                var channel = animation.Channels[channelIndex];
                var timesPath = $"buffers/anim_{animIndex:D4}_ch_{channelIndex:D4}.times.bin";
                var valuesPath = $"buffers/anim_{animIndex:D4}_ch_{channelIndex:D4}.values.bin";
                WriteFloatBuffer(archive, timesPath, channel.Times);
                WriteFloatBuffer(archive, valuesPath,
                    channel.Property == ModelAnimationProperty.Rotation &&
                    lockedBillboards.TryGetValue((channel.SkeletonIndex, channel.BoneIndex), out var frame)
                        ? BlendNodeLockedBillboards.RotationsInFrame(channel.Values, frame)
                        : channel.Values);
                channels.Add(new BlendAnimationChannelManifest
                {
                    SkeletonIndex = channel.SkeletonIndex,
                    BoneIndex = channel.BoneIndex,
                    Property = channel.Property.ToString(),
                    TimesBuffer = timesPath,
                    ValuesBuffer = valuesPath,
                    KeyCount = channel.KeyCount,
                    ValueStride = channel.ValueStride,
                    Interpolation = channel.Interpolation.ToString()
                });
            }

            animations.Add(new BlendAnimationManifest
            {
                Name = animation.Name,
                Channels = channels,
                FramesPerSecond = animation.WholeFrames?.FramesPerSecond,
                NativePspPose = animation.NativePspPose?.ToJson(
                    Enumerable.Range(0, animation.NativePspPose.BoneCount).ToArray()),
                NativePspSkeletonIndex = animation.NativePspPose == null ? null : animation.NativePspSkeletonIndex,
                NdsSelectionSamples = BlendJointMatrixSamples.Write(archive, animation, animIndex),
                MorphChannel = BlendMorphPackageWriter.WriteChannel(archive, document, animation, animIndex)
            });
        }

        return animations;
    }

    internal static void WriteFloatBuffer(ZipArchive archive, string path, IReadOnlyList<float> values)
    {
        var entry = archive.CreateEntry(path, CompressionLevel.Fastest);
        using var stream = entry.Open();
        using var writer = new BinaryWriter(stream);
        foreach (var value in values)
        {
            writer.Write(value);
        }
    }

    private static void WriteSkinBuffer(ZipArchive archive, string path, IReadOnlyList<ModelBoneInfluences> influences)
    {
        // Per-vertex layout: 4×int32 (joints) + 4×float32 (weights) = 32 bytes.
        // Parallels the vertex buffer index-for-index.
        var entry = archive.CreateEntry(path, CompressionLevel.Fastest);
        using var stream = entry.Open();
        using var writer = new BinaryWriter(stream);
        foreach (var influence in influences)
        {
            writer.Write(influence.Joint0);
            writer.Write(influence.Joint1);
            writer.Write(influence.Joint2);
            writer.Write(influence.Joint3);
            writer.Write(influence.Weight0);
            writer.Write(influence.Weight1);
            writer.Write(influence.Weight2);
            writer.Write(influence.Weight3);
        }
    }

    private static void WriteTextureWibbleBuffer(
        ZipArchive archive,
        string path,
        IReadOnlyList<ModelVertex> vertices)
    {
        // Parallel-to-vertex layout, 10 x float32:
        // uVel, vVel, frequency, enabled, uAmp, uPhase, vAmp, vPhase, width, height.
        var entry = archive.CreateEntry(path, CompressionLevel.Fastest);
        using var stream = entry.Open();
        using var writer = new BinaryWriter(stream);
        foreach (var vertex in vertices)
        {
            if (vertex.TextureWibble is { } wibble)
            {
                writer.Write((float)wibble.UVelocity);
                writer.Write((float)wibble.VVelocity);
                writer.Write((float)wibble.Frequency);
                writer.Write(1f);
                writer.Write((float)wibble.UAmplitude);
                writer.Write((float)wibble.UPhase);
                writer.Write((float)wibble.VAmplitude);
                writer.Write((float)wibble.VPhase);
                writer.Write((float)wibble.TextureWidth);
                writer.Write((float)wibble.TextureHeight);
            }
            else
            {
                for (var i = 0; i < 8; i++)
                {
                    writer.Write(0f);
                }

                writer.Write(1f);
                writer.Write(1f);
            }
        }
    }

    private static float[] ToArray(Matrix4x4 matrix)
    {
        return
        [
            matrix.M11, matrix.M12, matrix.M13, matrix.M14,
            matrix.M21, matrix.M22, matrix.M23, matrix.M24,
            matrix.M31, matrix.M32, matrix.M33, matrix.M34,
            matrix.M41, matrix.M42, matrix.M43, matrix.M44
        ];
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray();
        var sanitized = new string(chars).Trim();
        if (string.IsNullOrWhiteSpace(sanitized))
        {
            return "texture";
        }

        return sanitized.Length <= 80
            ? sanitized
            : sanitized[..80].TrimEnd('_', '.', ' ');
    }
}
