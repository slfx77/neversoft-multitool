using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Nds;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Reconstructs the original DS skater appearance and synchronized actions.</summary>
internal static class NdsSkaterModel
{
    internal const string SelectionAction = "Skater selection";

    /// <summary>Exports the body and board tracks for one original action in sync.</summary>
    internal static ModelDocument Build(NdsSkaterCatalog.Entry actor, CancellationToken token, int? clipIndex = null) =>
        Compose(actor, true, token, requestedClip: clipIndex);

    internal static IReadOnlyList<int> ListIndexedClips(NdsSkaterCatalog.Entry actor, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var counts = RequireIndexedFrameCounts(actor);
        if (actor.UncompressedParts is { Count: > 0 } parts)
        {
            return ListUncompressedClips(actor, parts, counts, token);
        }
        var (_, body, bodySet, bodyPiece) = ReadIndexedGeometry(actor.Source);
        var (_, board, boardSet, boardPiece) = ReadIndexedGeometry(actor.BoardSource);
        var result = new List<int>(counts.Count);
        for (var index = 0; index < counts.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var frameCount = counts[index];
            if (frameCount > 0 &&
                ReadIndexedClip(actor.Source, body, bodySet, bodyPiece, index, frameCount, token) is not null &&
                ReadIndexedClip(actor.BoardSource, board, boardSet, boardPiece, index, frameCount, token) is not null)
            {
                result.Add(index);
            }
        }
        return result;
    }

    internal static string ActionName(NdsSkaterCatalog.Entry actor, int clipIndex)
    {
        if (clipIndex == actor.PoseClipIndex)
        {
            return SelectionAction;
        }
        var game = actor switch
        {
            { DownhillJamMenu: true } => "Downhill Jam",
            { ProvingGroundMenu: true } => "Proving Ground",
            _ => "Sk8land"
        };
        return FormattableString.Invariant($"{game} clip {clipIndex}");
    }

    /// <summary>Evaluates frame zero on the original two GX display lists for a selection portrait.</summary>
    internal static ModelDocument BuildSelectionPose(NdsSkaterCatalog.Entry actor, CancellationToken token,
        bool preparePlayback = false) => Compose(actor, false, token, preparePlayback);

    /// <summary>Prepares the selected DS action for the Models viewport under the skater inspection lights.</summary>
    internal static ModelDocument BuildActionPreview(NdsSkaterCatalog.Entry actor, int clipIndex, CancellationToken token) =>
        Compose(actor, animated: false, token, preparePlayback: true, requestedClip: clipIndex);

    private static ModelDocument Compose(NdsSkaterCatalog.Entry actor, bool animated, CancellationToken token,
        bool preparePlayback = false, int? requestedClip = null)
    {
        token.ThrowIfCancellationRequested();
        var clipIndex = requestedClip ?? actor.PoseClipIndex ??
                        throw new InvalidDataException($"{actor.DisplayName} is missing the skater selection animation.");
        var frameCount = requestedClip.HasValue ? ReadIndexedFrameCount(actor, clipIndex) : actor.PoseFrameCount;
        var actionName = ActionName(actor, clipIndex);
        var native = new NdsSkaterNativeSource
        {
            SelectionClip = preparePlayback ? new NdsSkaterSelectionClip(frameCount, actionName) : null
        };
        var document = new ModelDocument
        {
            Name = actor.DisplayName,
            SourceKind = ModelSourceKind.NdsModel,
            NativeSource = native,
            PreserveVertexNormals = animated
        };
        (NdsGxLight[]? Lights, NdsGxDirectionMatrix Basis) lighting = animated
            ? (null, NdsGxDirectionMatrix.Identity)
            : ReadMenuLighting(actor, token);
        if (actor.UncompressedParts is { Count: > 0 } parts)
        {
            foreach (var part in parts)
            {
                AddUncompressedPart(part);
            }
        }
        else
        {
            AddIndexedPart(actor.Source, "body_", ReadModelTextures(actor.Source));
            AddIndexedPart(actor.BoardSource, "board_", ReadTextureOverride(actor.BoardSource,
                NdsSetNames.Hash("deck_textures"), actor.DeckTextureName));
        }
        if (animated)
        {
            // The player sends the same selector and local frame to every component.
            var action = document.Animations[0];
            foreach (var part in document.Animations.Skip(1))
            {
                action.Channels.AddRange(part.Channels);
                action.NdsSelectionSamples.AddRange(part.NdsSelectionSamples);
            }
            document.Animations.RemoveRange(1, document.Animations.Count - 1);
        }
        return document;

        void AddIndexedPart(ArchiveAssetSource source, string prefix, NdsTextureSource textures)
        {
            token.ThrowIfCancellationRequested();
            var (bytes, geometry, setId, pieceId) = ReadIndexedGeometry(source);
            var clip = ReadIndexedClip(source, geometry, setId, pieceId, clipIndex, frameCount, token) ??
                       throw new InvalidDataException($"Missing or incompatible DS clip {clipIndex} for {source.EntryName}.");
            AddDrawing(source, prefix, textures, bytes, geometry, clip);
        }

        void AddUncompressedPart(NdsSkaterCatalog.UncompressedPart part)
        {
            token.ThrowIfCancellationRequested();
            var bytes = part.Mesh.ReadBytes();
            var boneData = part.Bones.ReadBytes();
            using var stream = part.Animation.OpenRead(token);
            if (!NdsGeometryFile.TryParseValidated(bytes, out var geometry) ||
                !NdsGeometryFile.TryParseValidated(boneData, out var rig) ||
                !NdsUncompressedAnimationBank.TryReadClip(stream, clipIndex, out var raw, token) ||
                raw.FrameCount != StoredFrameCount(actor, frameCount))
            {
                throw new InvalidDataException($"Missing or incompatible DS clip {clipIndex} for {part.Mesh.EntryName}.");
            }

            var clip = new NdsAnimationFile(raw.FrameCount,
                BindChannels(raw.Rotations, rig, 1), BindChannels(raw.Translations, rig, 2), BindChannels(raw.Scales, rig, 4));
            var textures = part is { TextureBankId: { } bank, TextureName: { } texture }
                ? ReadTextureOverride(part.Mesh, bank, texture, part.PaletteOverride)
                : ReadModelTextures(part.Mesh);
            AddDrawing(part.Mesh, part.Prefix, textures, bytes, geometry, clip, boneData, rig);
        }

        void AddDrawing(ArchiveAssetSource source, string prefix, NdsTextureSource textures, byte[] bytes,
            NdsGeometryFile geometry, NdsAnimationFile clip, byte[]? boneData = null, NdsGeometryFile? rig = null)
        {
            if (animated)
            {
                if (NdsAnimatedModelWriter.TryPopulate(document, bytes, geometry, [(actionName, clip)], textures,
                        prefix, frameCount, boneData, rig, token) != 1)
                {
                    throw new InvalidDataException($"Could not represent the tracks for {actionName} on {source.EntryName}.");
                }
            }
            else
            {
                var drawing = new NdsAnimatedDrawing(bytes, geometry, boneData, rig);
                var interpreter = drawing.ReadPose(clip, 0, new NdsGxPlacedLighting(lighting.Lights!, lighting.Basis));
                if (ReferenceEquals(source, actor.Source))
                {
                    native.Portrait = prefix == "head_"
                        ? NdsSkaterPortrait.FromHead(interpreter)
                        : NdsSkaterPortrait.FromBody(interpreter);
                }
                native.SelectionClip?.AddPart(prefix, drawing, clip, lighting.Lights!, lighting.Basis, interpreter, token);
                NdsGeometryWriter.PopulateNdsGeometry(document, geometry, interpreter.Groups, textures, namePrefix: prefix,
                    resourceNamePrefix: prefix);
            }
        }
    }

    private static IReadOnlyList<int> RequireIndexedFrameCounts(NdsSkaterCatalog.Entry actor) =>
        actor.IndexedFrameCounts ?? throw new NotSupportedException(
            "This Nintendo DS skater has no indexed action table.");

    // The retail Downhill Jam clock holds the final physical frame for an extra sample.
    private static int StoredFrameCount(NdsSkaterCatalog.Entry actor, int clockFrames) =>
        actor.DownhillJamMenu ? clockFrames - 1 : clockFrames;

    private static IReadOnlyList<int> ListUncompressedClips(NdsSkaterCatalog.Entry actor,
        IReadOnlyList<NdsSkaterCatalog.UncompressedPart> parts, IReadOnlyList<int> counts, CancellationToken token)
    {
        var common = Enumerable.Range(0, counts.Count).Where(index => StoredFrameCount(actor, counts[index]) > 0).ToList();
        foreach (var part in parts)
        {
            token.ThrowIfCancellationRequested();
            using var source = part.Animation.OpenRead(token);
            if (!NdsGeometryFile.TryParseValidated(part.Mesh.ReadBytes(), out _) ||
                !NdsGeometryFile.TryParseValidated(part.Bones.ReadBytes(), out var rig) ||
                !NdsUncompressedAnimationBank.TryReadIndex(source, out var bank, token) ||
                !CanBindChannels(bank.RotationJointIds, rig, 1) ||
                !CanBindChannels(bank.TranslationJointIds, rig, 2) ||
                !CanBindChannels(bank.ScaleJointIds, rig, 4))
            {
                return [];
            }

            common.RemoveAll(index => (uint)index >= (uint)bank.FrameCounts.Count ||
                                      bank.FrameCounts[index] != StoredFrameCount(actor, counts[index]));
        }
        return common;
    }

    private static bool CanBindChannels(IReadOnlyList<byte> ids, NdsGeometryFile rig, int flag)
    {
        return ids.Count == rig.Joints.Count(joint => (joint.Flags & flag) != 0)
               && ids.Count == ids.Distinct().Count()
               && ids.All(id => id < rig.Joints.Count && (rig.Joints[id].Flags & flag) != 0);
    }

    private static int ReadIndexedFrameCount(NdsSkaterCatalog.Entry actor, int index)
    {
        var counts = RequireIndexedFrameCounts(actor);
        if ((uint)index >= (uint)counts.Count || counts[index] == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(index), index, $"{actor.DisplayName} has no such DS clip.");
        }
        return counts[index];
    }

    private static (byte[] Bytes, NdsGeometryFile Geometry, uint Set, uint Piece) ReadIndexedGeometry(ArchiveAssetSource source)
    {
        var bytes = source.ReadBytes();
        if (!NdsGeometryFile.TryParseValidated(bytes, out var geometry) ||
            !NdsModelCompanions.TryReadSetIds(source, out var set, out var piece))
        {
            throw new InvalidDataException($"Invalid DS geometry for {source.EntryName}.");
        }
        return (bytes, geometry, set, piece);
    }

    private static NdsAnimationFile? ReadIndexedClip(ArchiveAssetSource source, NdsGeometryFile geometry, uint set, uint piece,
        int index, int frameCount, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return source.TryReadCompanion(NdsModelSet.ClipName(set, piece, index)[2..]) is { } clipBytes &&
               NdsAnimationFile.TryParse(clipBytes, out var clip) && clip.Frames == frameCount - 1 &&
               NdsPoseScatter.CanApply(geometry, clip)
            ? clip
            : null;
    }

    private static NdsAnimationKey[][] BindChannels(NdsUncompressedAnimationBank.Channel[] channels, NdsGeometryFile rig,
        int flag)
    {
        var byId = new Dictionary<int, NdsAnimationKey[]>(channels.Length);
        foreach (var channel in channels)
        {
            if (channel.JointId >= rig.Joints.Count || (rig.Joints[channel.JointId].Flags & flag) == 0 ||
                !byId.TryAdd(channel.JointId, channel.Samples))
            {
                throw new InvalidDataException($"The DS animation channel cannot bind to joint {channel.JointId}.");
            }
        }
        if (rig.Joints.Count(joint => (joint.Flags & flag) != 0) != byId.Count)
        {
            throw new InvalidDataException("The DS animation does not cover the bones list's joints.");
        }

        return byId.OrderBy(pair => pair.Key).Select(pair => pair.Value).ToArray();
    }

    private static NdsTextureSource ReadModelTextures(ArchiveAssetSource source)
    {
        if (!NdsModelCompanions.TryReadSetIds(source, out var set, out _) ||
            NdsModelCompanions.TryResolveTextures(source, set) is not { } textures)
        {
            throw new InvalidDataException($"{source.EntryName} has no readable player texture bank.");
        }
        return textures;
    }

    private static (NdsGxLight[] Lights, NdsGxDirectionMatrix Basis) ReadMenuLighting(NdsSkaterCatalog.Entry actor,
        CancellationToken token)
    {
        if (!actor.DownhillJamMenu && !actor.ProvingGroundMenu)
        {
            return (ReadSelectionLights(actor.Source, token), NdsGxDirectionMatrix.Identity);
        }

        var layout = actor.Source.TryReadCompanion("Frontend_Collision.prp");
        var spawn = actor.DownhillJamMenu
            ? NdsLevelEntities.FindDownhillJamSpawn(layout, "skater_select_spawn")
            : NdsLevelEntities.FindProvingGroundSpawn(layout, "skater_select_spawn");
        if (spawn is not { } position ||
            NdsEntityPlacer.ReadLights(actor.Source.Backend.FileSystem, "Frontend_Visual", token) is not { } rig ||
            !rig.TrySelect(position.X, position.Y, position.Z, out var lights))
        {
            throw new InvalidDataException("Could not resolve lighting at the DS skater selection spawn.");
        }
        return (lights, NdsGxDirectionMatrix.FromYaw(position.Yaw));
    }

    internal static NdsGxLight[] ReadSelectionLights(ArchiveAssetSource source, CancellationToken token)
    {
        // The menu copies tag 7 of skater_select_spawn to the player transform (overlay 10, 0216e6b8).
        // 0206abd8 selects level lights at that translation; 0206abfc sends the result to each part.
        var layout = source.TryReadCompanion("Frontend_Collision.prp");
        if (layout is null || NdsLevelEntities.FindSk8landSpawn(layout, "skater_select_spawn") is not { } spawn ||
            NdsEntityPlacer.ReadLights(source.Backend.FileSystem, "Frontend_Visual", token) is not { } rig ||
            !rig.TrySelect(spawn.X, spawn.Y, spawn.Z, out var slots))
            throw new InvalidDataException("Could not resolve lighting at the DS skater selection spawn.");
        return slots;
    }

    private static NdsTextureSource ReadTextureOverride(ArchiveAssetSource source, uint bankId, string textureName,
        NdsProvingGroundPaletteBank.Remap? paletteOverride = null)
    {
        // The game looks up the exact case-sensitive texture name and assigns that record to every material slot.
        var bank = NdsModelCompanions.TryResolveTextures(source, bankId);
        var pixelId = NdsSetNames.Hash(textureName);
        var records = bank?.Bank.Where(texture => texture.PixelId == pixelId).Take(2).ToArray();
        if (bank is null || records is not { Length: 1 })
        {
            throw new InvalidDataException($"Missing or ambiguous DS texture {textureName}.");
        }
        if (paletteOverride is not null)
        {
            records[0] = records[0] with { Palette = paletteOverride.Apply(records[0].Palette) };
        }
        return new NdsTextureSource(records, bank.ReadTexels) { OverrideMaterialSlots = true };
    }
}
