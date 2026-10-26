using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Ddm;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Formats.Trg;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Xbox DDM meshes and PSX-layout-placed DDM levels: source-ordered split strips
///     and original DDX texture materials.
/// </summary>
internal static class DdmGeometryWriter
{
    public static void PopulateDdm(
        ModelDocument document,
        DdmFile ddm,
        IReadOnlyDictionary<string, byte[]>? ddxTextures,
        List<string>? textureDirs = null,
        IReadOnlyDictionary<uint, uint?>? psxTextureFlags = null,
        IReadOnlyDictionary<uint, DdmTextureSourceState?>? textureStates = null)
    {
        textureDirs ??= [];
        var materialBase = 0;
        foreach (var obj in ddm.Objects)
        {
            var mesh = new ModelMesh { Name = obj.Name };
            for (var splitIndex = 0; splitIndex < obj.Splits.Count; splitIndex++)
            {
                var split = obj.Splits[splitIndex];
                if (split.IndexCount < 3 || split.MaterialIndex >= obj.Materials.Count)
                {
                    continue;
                }

                var material = obj.Materials[split.MaterialIndex];
                var materialIndex = materialBase + split.MaterialIndex;
                if (materialIndex >= 0 && materialIndex < document.Materials.Count)
                {
                    ApplyDdmMaterial(document, document.Materials[materialIndex], material, obj, ddxTextures, textureDirs, psxTextureFlags, textureStates);
                }

                var vertices = new List<ModelVertex>();
                var indices = new List<int>();
                var end = Math.Min(obj.Indices.Length, split.IndexOffset + split.IndexCount);
                for (var i = split.IndexOffset; i + 2 < end; i++)
                {
                    var ai = obj.Indices[i];
                    var bi = obj.Indices[i + 1];
                    var ci = obj.Indices[i + 2];
                    if (ai == bi || ai == ci || bi == ci ||
                        ai >= obj.Vertices.Count ||
                        bi >= obj.Vertices.Count ||
                        ci >= obj.Vertices.Count)
                    {
                        continue;
                    }

                    var va = MakeDdmVertex(obj.Vertices[ai]);
                    var vb = MakeDdmVertex(obj.Vertices[bi]);
                    var vc = MakeDdmVertex(obj.Vertices[ci]);
                    if ((i - split.IndexOffset) % 2 == 0)
                    {
                        ModelDocumentGeometryAdapter.AddTriangle(vertices, indices, va, vb, vc);
                    }
                    else
                    {
                        ModelDocumentGeometryAdapter.AddTriangle(vertices, indices, vb, va, vc);
                    }
                }

                ModelDocumentGeometryAdapter.AddPrimitive(mesh, $"split_{splitIndex:D3}", materialIndex, vertices,
                    indices);
            }

            ModelDocumentGeometryAdapter.AddMeshNode(document, obj.Name, mesh);
            materialBase += obj.Materials.Count;
        }

        ModelDocumentGeometryAdapter.FinalizeTriangleCount(document);
    }

    public static void PopulateDdmPlacedLevel(
        ModelDocument document,
        DdmFile levelDdm,
        PsxLayoutFile? levelPsx,
        DdmFile? objectsDdm,
        PsxLayoutFile? objectsPsx,
        IReadOnlyDictionary<string, byte[]>? ddxTextures,
        List<string>? textureDirs = null,
        DdmSkyClassifier.Result? objectSky = null,
        IReadOnlyDictionary<uint, uint?>? levelTextureFlags = null,
        IReadOnlyDictionary<uint, uint?>? objectTextureFlags = null,
        IReadOnlyDictionary<uint, DdmTextureSourceState?>? levelTextureStates = null,
        IReadOnlyDictionary<uint, DdmTextureSourceState?>? objectTextureStates = null,
        IReadOnlyDictionary<string, byte[]>? objectDdxTextures = null,
        TrgFile? objectTrigger = null,
        string? objectBankName = null)
    {
        textureDirs ??= [];
        PopulateDdmWithLayout(document, levelDdm, levelPsx, ddxTextures, textureDirs, "level", textureFlags: levelTextureFlags, textureStates: levelTextureStates);
        if (objectsDdm != null)
        {
            if (PsxTrgBootScript.TryResolveBank(objectTrigger, false, out var selection))
            {
                if (selection.NamesBank)
                {
                    if (!selection.BankName.Equals(objectBankName, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new NotSupportedException($"The DDM level selects object bank '{selection.BankName}', not the supplied '{objectBankName}'.");
                    }

                    PopulateTriggerBank(document, objectsDdm, objectTrigger!, objectDdxTextures ?? ddxTextures,
                        textureDirs, objectBankName!, objectSky, objectTextureFlags, objectTextureStates);
                }
                else if (objectSky?.ObjectIndices.Count > 0)
                {
                    throw new NotSupportedException("The DDM boot script selects no object bank, but the trigger registers background models from that bank.");
                }
            }
            else
            {
                PopulateDdmWithLayout(
                    document, objectsDdm, objectsPsx, objectDdxTextures ?? ddxTextures, textureDirs, "objects", objectSky, objectTextureFlags, objectTextureStates);
            }
        }

        ModelDocumentGeometryAdapter.FinalizeTriangleCount(document);
    }

    /// <summary>Places an explicitly selected model bank from TRG instances, without its library-table homes.</summary>
    private static void PopulateTriggerBank(ModelDocument document, DdmFile bank, TrgFile trigger,
        IReadOnlyDictionary<string, byte[]>? textures, List<string> textureDirs, string bankName,
        DdmSkyClassifier.Result? sky, IReadOnlyDictionary<uint, uint?>? textureFlags,
        IReadOnlyDictionary<uint, DdmTextureSourceState?>? textureStates)
    {
        // Xbox SpoolIn's loader selector is 0; only SpoolEnv selector 1 links the object table
        // into environment head 0x306B80 (default.xbe 0xC16F5..0xC1741, 0xC03D0..0xC0410).
        // SetObjFile selects a model library; its positions must not become world instances.
        if (trigger.Nodes.Any(node => node.Commands?.Any(command => command.Opcode == 0x80 &&
                command.Args is { Count: > 0 } && command.Args[0] is string name &&
                name.Equals(bankName, StringComparison.OrdinalIgnoreCase)) == true))
        {
            throw new NotSupportedException("A DDM bank used as both an environment and model library requires explicit dual-role placement.");
        }

        var lookup = DdmHashLookup.Build(bank);
        var meshes = new Dictionary<int, List<int>>();
        var createdNodes = ResolveCreatedBankNodes(trigger);
        foreach (var node in trigger.Nodes)
        {
            if (!createdNodes.TryGetValue(node.Index, out var creationIdentity))
            {
                continue;
            }

            if (node.SubType == 401)
            {
                throw new NotSupportedException($"DDM MANIPOB placement at TRG node {node.Index} requires a qualified environment-object binding.");
            }

            if (node.RawHex != null || node.Position == null || node.Angles == null ||
                node.SubType == 402 && node.Script == null)
            {
                throw new NotSupportedException($"DDM object placement at TRG node {node.Index} could not be interpreted.");
            }

            var checksum = PsxLevelObjectPlacementResolver.GetNodeModelChecksum(node);
            if (checksum == 0)
            {
                throw new NotSupportedException($"DDM object placement at TRG node {node.Index} has no readable model checksum.");
            }
            if (!lookup.TryGetValue(checksum, out var candidates))
            {
                throw new NotSupportedException($"DDM object placement at TRG node {node.Index} references model 0x{checksum:X8}, absent from selected bank '{bankName}'.");
            }
            if (candidates.Count != 1 || node.Script?.Any(op =>
                    PsxLevelObjectPlacementResolver.IsConditionalStart(op.Opcode) ||
                    op.Opcode is "0x4204" or "0x2137") == true ||
                node.Script?.Count(static op => op.Opcode == "0x212F") > 1)
            {
                throw new NotSupportedException($"DDM object placement at TRG node {node.Index} requires unresolved model or transform state.");
            }

            var objectIndex = candidates[0];
            if (sky?.ObjectIndices.Contains(objectIndex) == true)
            {
                throw new NotSupportedException("A DDM model registered as both background and object requires separate presentations.");
            }
            if (!meshes.TryGetValue(objectIndex, out var meshIndices))
            {
                meshIndices = [];
                foreach (var mesh in BuildDdmObjectMeshes(document, bank.Objects[objectIndex], objectIndex,
                             textures, textureDirs, null, textureFlags, textureStates))
                {
                    if (ModelDocumentGeometryAdapter.AddMesh(document, mesh) is { } meshIndex)
                    {
                        meshIndices.Add(meshIndex);
                    }
                }
                meshes.Add(objectIndex, meshIndices);
            }

            var rotation = PsxLevelObjectPlacementResolver.CreateNativeYxzRotation(node.Angles);
            var transform = Matrix4x4.CreateFromQuaternion(new Quaternion(-rotation.X, -rotation.Y, rotation.Z, rotation.W));
            transform.Translation = new Vector3(-node.Position.RawX, -node.Position.RawY, node.Position.RawZ);
            foreach (var meshIndex in meshIndices)
            {
                ModelDocumentGeometryAdapter.AddMeshNode(document,
                    $"objects_{document.Meshes[meshIndex].Name}_{creationIdentity}_trg_{node.Index:D4}", meshIndex, transform);
            }
        }

        if (sky != null)
        {
            foreach (var objectIndex in sky.ObjectIndices.Order())
            {
                var obj = bank.Objects[objectIndex];
                AddDdmObjectMeshNodes(document, BuildDdmObjectMeshes(document, obj, objectIndex, textures,
                        textureDirs, sky, textureFlags, textureStates),
                    BuildNodeName("objects", obj.Name, null, true), sky.AnchorTransform);
            }
        }
    }

    /// <summary>
    ///     Resolves the one-player boot/restart creation snapshot, not the union of every
    ///     authored restart or later event. The identity survives in exported node names.
    /// </summary>
    private static Dictionary<int, string> ResolveCreatedBankNodes(TrgFile trigger)
    {
        var created = new Dictionary<int, string>();
        if (!trigger.Nodes.Any(static node => node.TypeId == TrgNodeMetadata.TypeBaddy && node.SubType is 401 or 402))
        {
            return created;
        }

        var byIndex = new Dictionary<int, TrgNode>();
        foreach (var node in trigger.Nodes)
        {
            if (!byIndex.TryAdd(node.Index, node))
            {
                throw new NotSupportedException($"DDM trigger has duplicate node index {node.Index}.");
            }
            // Xbox 0xCD185..0xCD19D calls CreateObject only when flag 1 is present.
            if (node.TypeId == TrgNodeMetadata.TypeBaddy && node.SubType is 401 or 402 &&
                node.BaddyFlags?.Contains(1) == true)
            {
                created.Add(node.Index, "initial");
            }
        }

        string? restartName = null;
        foreach (var boot in trigger.Nodes.Where(static node => node.TypeId == TrgNodeMetadata.TypeAutoexec))
        {
            if (boot.RawHex != null || boot.Commands == null ||
                boot.Commands.Any(static command => command.Opcode is 3 or 0x94 or 0xCC))
            {
                throw new NotSupportedException("DDM model-bank boot activation requires an interpreted unconditional command list.");
            }
            foreach (var command in boot.Commands.Where(static command => command.Opcode == 0x8C))
            {
                restartName = command.Args is [string { Length: > 0 } name] ? name :
                    throw new NotSupportedException("DDM default restart name could not be interpreted.");
            }
        }

        if (restartName != null)
        {
            var restarts = trigger.Nodes.Where(node => node.TypeId == TrgNodeMetadata.TypeRestart &&
                string.Equals(node.Name, restartName, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (restarts.Length != 1)
            {
                throw new NotSupportedException($"DDM default restart '{restartName}' is missing or ambiguous.");
            }

            var restart = restarts[0];
            var identity = $"restart_{restart.Index:D4}_{restart.Name}";
            var pending = new Queue<TrgNode>();
            var visited = new HashSet<int>();
            pending.Enqueue(restart);
            while (pending.TryDequeue(out var node))
            {
                if (!visited.Add(node.Index))
                {
                    continue;
                }
                if (node.TypeId == TrgNodeMetadata.TypeBaddy)
                {
                    if (node.SubType is 401 or 402)
                    {
                        created.TryAdd(node.Index, identity);
                    }
                    continue;
                }
                if (node.TypeId != TrgNodeMetadata.TypeCommandPoint && node.Index != restart.Index)
                {
                    // Xbox Trig_SendPulseToNode's table at 0xCB6C0/0xCB6D0:
                    // 2/3/4/8/9 return; 5 creates a pickup; 10/11 only enable a rail
                    // through 0xBAC90. None forwards a creation pulse to its links.
                    if (node.TypeId is TrgNodeMetadata.TypeCrate or TrgNodeMetadata.TypePoint or
                        TrgNodeMetadata.TypeAutoexec or TrgNodeMetadata.TypeRestart or TrgNodeMetadata.TypeBarrel or
                        TrgNodeMetadata.TypePowerup or TrgNodeMetadata.TypeRailDef or TrgNodeMetadata.TypeRailPoint)
                    {
                        continue;
                    }
                    throw new NotSupportedException($"DDM creation pulse reaches unsupported node type {node.TypeId} at TRG node {node.Index}.");
                }
                if (node.RawHex != null || node.Commands == null ||
                    node.Commands.Any(static command => command.Opcode is 0x94 or 0xCC ||
                        command.Name.StartsWith("Unknown_", StringComparison.Ordinal)))
                {
                    throw new NotSupportedException($"DDM restart activation at TRG node {node.Index} requires unresolved command state.");
                }
                if (node.Commands.Any(static command => command.Opcode is 0x8E or 0x7F or 0x6E))
                {
                    throw new NotSupportedException($"DDM restart activation at TRG node {node.Index} changes or retires the selected model bank.");
                }
                if (!node.Commands.Any(static command => command.Opcode == 3))
                {
                    // SendVisible, SendKill and SendKillLoudly do not call CreateObject.
                    continue;
                }
                if (node.Commands.Any(static command => command.Opcode is 4 or 5 or 10 or 11 or 12 or 13 or 0x85 or 0x131))
                {
                    throw new NotSupportedException($"DDM creation pulse at TRG node {node.Index} is mixed with unresolved removal, activation or visibility state.");
                }
                if (node.Index != restart.Index && !PsxPlacedTrafficResolver.HasOnePulseSend(node.Commands))
                {
                    throw new NotSupportedException($"DDM creation pulse at TRG node {node.Index} requires unresolved pulse-count state.");
                }
                foreach (var linkedIndex in node.Links ?? [])
                {
                    if (!byIndex.TryGetValue(linkedIndex, out var linked))
                    {
                        throw new NotSupportedException($"DDM creation pulse references missing TRG node {linkedIndex}.");
                    }
                    pending.Enqueue(linked);
                }
            }
        }

        foreach (var index in created.Keys)
        {
            if (byIndex[index].Script?.Any(static op => op.Opcode == "0x42B4") == true)
            {
                throw new NotSupportedException($"DDM object at TRG node {index} requires script-directed creation outside the boot/restart snapshot.");
            }
        }
        return created;
    }

    private static void ApplyDdmMaterial(
        ModelDocument document,
        RenderMaterial renderMaterial,
        DdmMaterial material,
        DdmObject sourceObject,
        IReadOnlyDictionary<string, byte[]>? ddxTextures,
        List<string> textureDirs,
        IReadOnlyDictionary<uint, uint?>? textureFlags,
        IReadOnlyDictionary<uint, DdmTextureSourceState?>? textureStates)
    {
        // geom.xvu passes vertex diffuse directly; the stored material RGBA is not a shader multiplier.
        renderMaterial.BaseColor = Vector4.One;

        var isAdditive = (material.Flags & 1) != 0;
        var textureState = textureStates?.GetValueOrDefault(material.PsxTextureIndex);
        var psxFlags = textureStates is not null ? textureState?.Flags : textureFlags?.GetValueOrDefault(material.PsxTextureIndex);
        byte? alphaBits = null;
        byte[]? originalPng = null;
        byte[]? originalDds = null;
        var textureName = material.TextureName;
        var ordinalResolved = false;
        if (textureState?.TextureOrdinal is { } ordinal && ddxTextures is DdxCompanionTextureCache cache)
        {
            var entry = cache.GetOriginalEntry(ordinal);
            textureName = entry.Key;
            originalDds = entry.Value;
            ordinalResolved = true;
        }
        if (ordinalResolved || !textureName.Equals("No_Texture_Map", StringComparison.OrdinalIgnoreCase))
        {
            if (originalDds is not null || ddxTextures != null && ddxTextures.TryGetValue(textureName, out originalDds))
            {
                alphaBits = DdmSourceMaterialState.ReadAlphaBits(originalDds);
            }
            // A duplicate display name may refer to different physical DDS slots. Keep portable
            // decoding on the same exact payload retained for the native program.
            var texturePayloads = ordinalResolved
                ? new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase) { [textureName] = originalDds! }
                : ddxTextures;
            var loaded = MeshTextureHelper.LoadTexture(textureDirs, textureName, texturePayloads);
            if (loaded != null)
            {
                originalPng = loaded.Value.Bytes;
                var pngBytes = isAdditive
                    ? MeshTextureHelper.ConvertLuminanceToAlpha(originalPng)
                    : originalPng;
                renderMaterial.TextureIndex ??= AddDdmTexture(document, textureName, pngBytes, textureState);
                // This fallback is only a portable summary. Pixel transparency cannot prove original GPU state.
                renderMaterial.AlphaMode = isAdditive || loaded.Value.HasAlpha
                    ? ModelAlphaMode.Blend : ModelAlphaMode.Opaque;
            }
        }

        var sourceAlpha = DdmSourceMaterialState.Resolve(material.Flags, alphaBits, psxFlags);
        if (sourceAlpha == DdmSourceAlphaMode.Cutout)
        {
            renderMaterial.AlphaMode = ModelAlphaMode.Mask;
            renderMaterial.AlphaCutoff = 149f / 255f;
        }
        else if (sourceAlpha == DdmSourceAlphaMode.Opaque)
        {
            renderMaterial.AlphaMode = ModelAlphaMode.Opaque;
        }
        else if (isAdditive || sourceAlpha == DdmSourceAlphaMode.AlphaBlend)
        {
            renderMaterial.AlphaMode = ModelAlphaMode.Blend;
        }
        if ((material.Flags & 2) != 0)
        {
            renderMaterial.DoubleSided = true;
        }

        renderMaterial.NativeMetadata.RemoveAll(static metadata => metadata is DdmBlendRenderMetadata);
        renderMaterial.NativeMetadata.Add(new DdmBlendRenderMetadata(material.Flags, material.PsxTextureIndex,
            textureName, material.DiffuseR, material.DiffuseG, material.DiffuseB, material.DiffuseA)
        {
            PsxTextureFlags = psxFlags,
            SourceAlphaBits = alphaBits,
            SourceAlphaMode = sourceAlpha,
            OriginalTexturePng = originalPng,
            OriginalTextureDds = originalDds,
            TextureState = textureState,
            TextureDeclarationUnresolved = textureStates is not null && textureState is null ||
                textureState?.TextureOrdinal is not null && !ordinalResolved,
            SourceSphereCenter = new Vector3(sourceObject.BBoxCenterX, sourceObject.BBoxCenterY, sourceObject.BBoxCenterZ),
            SourceSphereRadius = sourceObject.SphereRadius,
            PortableApproximation = DescribePortableLoss(textureState, originalDds, sourceAlpha switch
            {
                DdmSourceAlphaMode.Additive => "Additive display-domain blending is approximated by white RGB and luminance-derived alpha.",
                DdmSourceAlphaMode.AlphaBlend => "Display-domain source-alpha blending is represented by portable alpha blending.",
                DdmSourceAlphaMode.Cutout => "Portable alpha cutoff cannot declare the original strict GREATER comparison.",
                DdmSourceAlphaMode.Unknown => "Original alpha state is unresolved; portable alpha is inferred from decoded pixels.",
                _ => null
            })
        });
    }

    private static string? DescribePortableLoss(DdmTextureSourceState? state, byte[]? originalDds, string? alphaLoss)
    {
        var losses = new List<string>();
        if (alphaLoss is not null)
        {
            losses.Add(alphaLoss);
        }
        if (originalDds is not null)
        {
            losses.Add("Portable PNG uses the base surface; the original DDS mip chain is not embedded in portable outputs.");
        }
        if (state?.HasDetail == true)
        {
            losses.Add("The source MODULATE2X detail stage and UV scale are retained but not applied to portable materials.");
        }
        if (state?.HasPolygonOffset == true)
        {
            losses.Add("Authored polygon-offset units are retained but not mapped to a different depth format.");
        }
        return losses.Count > 0 ? string.Join(" ", losses) : null;
    }

    private static int AddDdmTexture(ModelDocument document, string name, byte[] pngBytes, DdmTextureSourceState? state)
    {
        var wrapU = state?.ClampU == true ? ModelTextureWrap.ClampToEdge : ModelTextureWrap.Repeat;
        var wrapV = state?.ClampV == true ? ModelTextureWrap.ClampToEdge : ModelTextureWrap.Repeat;
        for (var i = 0; i < document.Textures.Count; i++)
        {
            var texture = document.Textures[i];
            if (string.Equals(texture.Name, name, StringComparison.OrdinalIgnoreCase) &&
                texture.WrapU == wrapU && texture.WrapV == wrapV && texture.PngBytes is { } existingBytes &&
                existingBytes.AsSpan().SequenceEqual(pngBytes))
            {
                return i;
            }
        }

        document.Textures.Add(new ModelTexture
        {
            Name = name,
            PngBytes = pngBytes,
            WrapU = wrapU,
            WrapV = wrapV
        });
        return document.Textures.Count - 1;
    }

    private static void PopulateDdmWithLayout(
        ModelDocument document,
        DdmFile ddm,
        PsxLayoutFile? psx,
        IReadOnlyDictionary<string, byte[]>? ddxTextures,
        List<string> textureDirs,
        string nodePrefix,
        DdmSkyClassifier.Result? sky = null,
        IReadOnlyDictionary<uint, uint?>? textureFlags = null,
        IReadOnlyDictionary<uint, DdmTextureSourceState?>? textureStates = null)
    {
        if (psx == null)
        {
            for (var objectIndex = 0; objectIndex < ddm.Objects.Count; objectIndex++)
            {
                var obj = ddm.Objects[objectIndex];
                AddDdmObjectMeshNodes(
                    document,
                    BuildDdmObjectMeshes(document, obj, objectIndex, ddxTextures, textureDirs, sky, textureFlags, textureStates),
                    BuildNodeName(nodePrefix, obj.Name, null, sky?.ObjectIndices.Contains(objectIndex) == true),
                    sky?.ObjectIndices.Contains(objectIndex) == true
                        ? sky.AnchorTransform
                        : Matrix4x4.Identity);
            }

            return;
        }

        var ddmByHash = DdmHashLookup.Build(ddm);
        var meshSlotToDdm = DdmHashLookup.ResolveMeshIndices(psx, ddmByHash);
        var placedIndices = new HashSet<int>();
        var emittedSkyIndices = new HashSet<int>();
        var meshCache = new Dictionary<int, List<int>>();

        foreach (var psxObj in psx.Objects)
        {
            if (!meshSlotToDdm.TryGetValue(psxObj.MeshIndex, out var ddmIndex) ||
                (uint)ddmIndex >= (uint)ddm.Objects.Count)
            {
                continue;
            }

            placedIndices.Add(ddmIndex);
            var isSky = sky?.ObjectIndices.Contains(ddmIndex) == true;
            if (isSky && !emittedSkyIndices.Add(ddmIndex))
            {
                continue;
            }

            if (!meshCache.TryGetValue(ddmIndex, out var meshIndices))
            {
                meshIndices = [];
                foreach (var mesh in BuildDdmObjectMeshes(
                             document, ddm.Objects[ddmIndex], ddmIndex, ddxTextures, textureDirs, sky, textureFlags, textureStates))
                {
                    var addedIndex = ModelDocumentGeometryAdapter.AddMesh(document, mesh);
                    if (addedIndex.HasValue)
                    {
                        meshIndices.Add(addedIndex.Value);
                    }
                }

                meshCache[ddmIndex] = meshIndices;
            }

            var transform = isSky
                ? sky!.AnchorTransform
                : Matrix4x4.CreateTranslation(new Vector3(-psxObj.X, -psxObj.Y, psxObj.Z));
            foreach (var meshIndex in meshIndices)
            {
                var meshName = document.Meshes[meshIndex].Name;
                ModelDocumentGeometryAdapter.AddMeshNode(
                    document,
                    BuildNodeName(nodePrefix, meshName, psxObj.MeshIndex, isSky),
                    meshIndex,
                    transform);
            }
        }

        for (var objectIndex = 0; objectIndex < ddm.Objects.Count; objectIndex++)
        {
            if (placedIndices.Contains(objectIndex))
            {
                continue;
            }

            var obj = ddm.Objects[objectIndex];
            var isSky = sky?.ObjectIndices.Contains(objectIndex) == true;
            AddDdmObjectMeshNodes(
                document,
                BuildDdmObjectMeshes(document, obj, objectIndex, ddxTextures, textureDirs, sky, textureFlags, textureStates),
                BuildNodeName(nodePrefix, obj.Name, null, isSky),
                isSky ? sky!.AnchorTransform : Matrix4x4.Identity);
        }
    }

    private static string BuildNodeName(
        string nodePrefix,
        string meshName,
        ushort? meshIndex,
        bool isSky)
    {
        var normalizedMeshName = meshName.StartsWith("sky__", StringComparison.Ordinal)
            ? meshName[5..]
            : meshName;
        var name = meshIndex.HasValue
            ? $"{nodePrefix}_{normalizedMeshName}_{meshIndex.Value:D4}"
            : $"{nodePrefix}_{normalizedMeshName}";
        return isSky ? "sky__" + name : name;
    }

    private static void AddDdmObjectMeshNodes(
        ModelDocument document,
        List<ModelMesh> meshes,
        string baseNodeName,
        Matrix4x4 transform)
    {
        foreach (var mesh in meshes)
        {
            ModelDocumentGeometryAdapter.AddMeshNode(document, baseNodeName, mesh, transform);
        }
    }

    /// <summary>Builds one mesh with source-ordered splits; companion indices and flat bounds do not imply decal ranks.</summary>
    private static List<ModelMesh> BuildDdmObjectMeshes(
        ModelDocument document,
        DdmObject obj,
        int objectIndex,
        IReadOnlyDictionary<string, byte[]>? ddxTextures,
        List<string> textureDirs,
        DdmSkyClassifier.Result? sky = null,
        IReadOnlyDictionary<uint, uint?>? textureFlags = null,
        IReadOnlyDictionary<uint, DdmTextureSourceState?>? textureStates = null)
    {
        var isSky = sky?.ObjectIndices.Contains(objectIndex) == true;
        var skyLayer = isSky ? sky!.LayerOrder.GetValueOrDefault(objectIndex) : 0;
        var meshName = isSky ? "sky__" + obj.Name : obj.Name;
        var baseMesh = new ModelMesh { Name = meshName };
        if (obj.Vertices.Count == 0 || obj.Indices.Length == 0)
        {
            return [baseMesh];
        }

        var materialIndices = AddDdmObjectMaterials(document, obj, ddxTextures, textureDirs, textureFlags, textureStates);
        for (var splitIndex = 0; splitIndex < obj.Splits.Count; splitIndex++)
        {
            var split = obj.Splits[splitIndex];
            if (split.IndexCount < 3 || split.MaterialIndex >= obj.Materials.Count)
            {
                continue;
            }

            var primitive = AddDdmStripPrimitive(
                baseMesh,
                $"split_{splitIndex:D3}",
                materialIndices[split.MaterialIndex],
                obj,
                split);
            if (primitive != null && isSky)
            {
                primitive.NativeMetadata.Add(new PsxSkyRenderMetadata(sky!.SkyColor, skyLayer));
            }
        }

        return [baseMesh];
    }

    private static int[] AddDdmObjectMaterials(
        ModelDocument document,
        DdmObject obj,
        IReadOnlyDictionary<string, byte[]>? ddxTextures,
        List<string> textureDirs,
        IReadOnlyDictionary<uint, uint?>? textureFlags,
        IReadOnlyDictionary<uint, DdmTextureSourceState?>? textureStates)
    {
        var materialIndices = new int[obj.Materials.Count];
        for (var i = 0; i < obj.Materials.Count; i++)
        {
            var material = obj.Materials[i];
            var renderMaterial = new RenderMaterial { Name = material.Name };
            ApplyDdmMaterial(document, renderMaterial, material, obj, ddxTextures, textureDirs, textureFlags, textureStates);
            materialIndices[i] = ModelDocumentGeometryAdapter.AddMaterial(document, renderMaterial);
        }

        return materialIndices;
    }

    private static ModelPrimitive? AddDdmStripPrimitive(
        ModelMesh mesh,
        string name,
        int materialIndex,
        DdmObject obj,
        DdmSplit split)
    {
        var vertices = new List<ModelVertex>();
        var indices = new List<int>();
        var end = Math.Min(obj.Indices.Length, split.IndexOffset + split.IndexCount);

        for (var i = split.IndexOffset; i + 2 < end; i++)
        {
            var ai = obj.Indices[i];
            var bi = obj.Indices[i + 1];
            var ci = obj.Indices[i + 2];
            if (ai == bi || ai == ci || bi == ci ||
                ai >= obj.Vertices.Count ||
                bi >= obj.Vertices.Count ||
                ci >= obj.Vertices.Count)
            {
                continue;
            }

            var va = MakeDdmVertex(obj.Vertices[ai]);
            var vb = MakeDdmVertex(obj.Vertices[bi]);
            var vc = MakeDdmVertex(obj.Vertices[ci]);
            if ((i - split.IndexOffset) % 2 == 0)
            {
                ModelDocumentGeometryAdapter.AddTriangle(vertices, indices, va, vb, vc);
            }
            else
            {
                ModelDocumentGeometryAdapter.AddTriangle(vertices, indices, vb, va, vc);
            }
        }

        return ModelDocumentGeometryAdapter.AddPrimitive(mesh, name, materialIndex, vertices, indices);
    }

    private static ModelVertex MakeDdmVertex(DdmVertex vertex)
    {
        var normal = ModelDocumentGeometryAdapter.NormalizeOrDefault(new Vector3(-vertex.NX, -vertex.NY, vertex.NZ));
        var position = new Vector3(-vertex.X, -vertex.Y, vertex.Z);

        return new ModelVertex(
            position,
            normal,
            new Vector4(vertex.R / 255f, vertex.G / 255f, vertex.B / 255f, vertex.A / 255f),
            new Vector2(vertex.U, vertex.V));
    }
}
