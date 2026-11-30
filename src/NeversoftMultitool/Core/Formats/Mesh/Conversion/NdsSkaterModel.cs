using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Nds;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Reconstructs the components selected by American Sk8land's player selection screen.</summary>
internal static class NdsSkaterModel
{
    internal const string SelectionAction = "Skater selection";

    /// <summary>Exports the editable body and board tracks in one synchronized selection action.</summary>
    internal static ModelDocument Build(NdsSkaterCatalog.Entry actor, CancellationToken token) =>
        Compose(actor, true, token);

    /// <summary>Evaluates frame zero on the original two GX display lists for a selection portrait.</summary>
    internal static ModelDocument BuildSelectionPose(NdsSkaterCatalog.Entry actor, CancellationToken token,
        bool preparePlayback = false) => Compose(actor, false, token, preparePlayback);

    private static ModelDocument Compose(NdsSkaterCatalog.Entry actor, bool animated, CancellationToken token,
        bool preparePlayback = false)
    {
        token.ThrowIfCancellationRequested();
        var clipIndex = actor.PoseClipIndex ??
                        throw new InvalidDataException($"{actor.DisplayName} is missing the skater selection animation.");
        if (!NdsModelCompanions.TryReadSetIds(actor.Source, out var set, out _) ||
            NdsModelCompanions.TryResolveTextures(actor.Source, set) is not { } bodyTextures)
            throw new InvalidDataException($"{actor.DisplayName} has no readable player texture bank.");
        var boardTextures = ReadDeckTexture(actor);
        var native = new NdsSkaterNativeSource
        {
            SelectionClip = preparePlayback ? new NdsSkaterSelectionClip(actor.PoseFrameCount) : null
        };
        var document = new ModelDocument
        {
            Name = actor.DisplayName,
            SourceKind = ModelSourceKind.NdsModel,
            NativeSource = native,
            PreserveVertexNormals = animated
        };
        var lights = animated ? null : ReadSelectionLights(actor.Source, token);
        AddPart(actor.Source, "body_", bodyTextures);
        AddPart(actor.BoardSource, "board_", boardTextures);
        if (animated)
        {
            // The player sends the same selector and local frame to both components. Each component retains its
            // own GX joint tracks. Both sets of channels belong to the same action.
            document.Animations[0].Channels.AddRange(document.Animations[1].Channels);
            document.Animations[0].NdsSelectionSamples.AddRange(document.Animations[1].NdsSelectionSamples);
            document.Animations.RemoveAt(1);
        }
        return document;

        void AddPart(ArchiveAssetSource source, string prefix, NdsTextureSource textures)
        {
            token.ThrowIfCancellationRequested();
            var bytes = source.ReadBytes();
            if (!NdsGeometryFile.TryParseValidated(bytes, out var geometry) ||
                !NdsModelCompanions.TryReadSetIds(source, out var setId, out var pieceId) ||
                source.TryReadCompanion(NdsModelSet.ClipName(setId, pieceId, clipIndex)[2..]) is not { } clipBytes ||
                !NdsAnimationFile.TryParse(clipBytes, out var clip) || !NdsPoseScatter.CanApply(geometry, clip) ||
                clip.Frames + 1 != actor.PoseFrameCount)
                throw new InvalidDataException($"Invalid selection geometry or animation for {source.EntryName}.");
            if (animated)
            {
                if (NdsAnimatedModelWriter.TryPopulate(document, bytes, geometry, [(SelectionAction, clip)], textures,
                        prefix, token, actor.PoseFrameCount) != 1)
                    throw new InvalidDataException($"Could not represent the selection tracks for {source.EntryName}.");
            }
            else
            {
                var posed = NdsPoseScatter.Apply(bytes, geometry, clip, 0);
                var interpreter = NdsGxInterpreter.RunPlacedInterpreter(posed, geometry,
                    new NdsGxPlacedLighting(lights!, NdsGxDirectionMatrix.Identity));
                if (ReferenceEquals(source, actor.Source)) native.Portrait = NdsSkaterPortrait.FromBody(interpreter);
                native.SelectionClip?.AddPart(prefix, bytes, geometry, clip, lights!, interpreter, token);
                NdsGeometryWriter.PopulateNdsGeometry(document, geometry, interpreter.Groups, textures, namePrefix: prefix,
                    resourceNamePrefix: prefix);
            }
        }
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

    private static NdsTextureSource ReadDeckTexture(NdsSkaterCatalog.Entry actor)
    {
        // The board constructor looks the exact case-sensitive name up in deck_textures and assigns that
        // record to every material slot. Standard pro decks use indices 0..238, outside the custom graffiti range.
        var bank = NdsModelCompanions.TryResolveTextures(actor.BoardSource, NdsSetNames.Hash("deck_textures"));
        var pixelId = NdsSetNames.Hash(actor.DeckTextureName);
        var records = bank?.Bank.Where(texture => texture.PixelId == pixelId).Take(2).ToArray();
        if (bank is null || records is not { Length: 1 })
            throw new InvalidDataException($"Missing or ambiguous DS deck texture {actor.DeckTextureName}.");
        return new NdsTextureSource(records, bank.ReadTexels) { OverrideMaterialSlots = true };
    }
}
