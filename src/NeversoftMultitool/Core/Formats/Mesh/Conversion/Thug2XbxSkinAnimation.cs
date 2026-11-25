// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Imports the selected loose Xbox/Windows skinned scene and same-rig THUG2 character action.</summary>
internal static class Thug2XbxSkinAnimation
{
    internal static bool IsSkinName(string fileName) =>
        fileName.EndsWith(".skin.xbx", StringComparison.OrdinalIgnoreCase);

    internal static SkaAnimation ReadClip(string fileName, byte[] bytes, SkaCompressTable? table)
    {
        if (!fileName.EndsWith(".ska.xbx", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The selected Xbox/Windows skin requires a loose .ska.xbx character animation.");
        }
        var clip = SkaFile.ParseLegacyExact(bytes, table);
        if (!SkaCompressedParser.IsThug2LooseFamily(clip.Version, clip.Flags))
        {
            throw new InvalidDataException("The selected animation does not use a supported THUG2 loose character-key layout.");
        }
        return clip;
    }

    internal static ModelDocument Import(MeshImportRequest request, byte[] bytes)
    {
        var token = request.CancellationToken;
        var skeleton = MeshModelParser.ResolveCompatiblePreparedMeshSkeleton(request, XbxMeshSkeletonDomain.Legacy);
        if (skeleton is not { Version: 2, Bones.Length: > 0 } || request.PreparedSkeletonSourceName is not { } rigName ||
            !rigName.EndsWith(".ske.xbx", StringComparison.OrdinalIgnoreCase) || request.SkaQbKeyBoneMap is not null)
        {
            throw new InvalidDataException("The selected THUG2 skin requires its explicit Xbox/Windows V2 skeleton.");
        }

        if (request.SkaAnimations is not [var selected] ||
            !SkaCompressedParser.IsThug2LooseFamily(selected.Animation.Version, selected.Animation.Flags) ||
            selected.Animation.BoneTracks.Length != skeleton.Bones.Length)
        {
            throw new InvalidDataException("The selected THUG2 character action does not address this skeleton directly.");
        }

        // A (1,1,1) probe alone also matches unrelated precompiled PS2 data.
        // The full native reader checks mesh buffers and packed joint row indices.
        var route = MeshTypeDetector.DetectFromBytes(request.FileName, bytes, bytes.LongLength);
        if (route is not { Kind: MeshFileKind.XbxScene, DisplayFormat: "Xbox Scene" })
        {
            throw new InvalidDataException("The selected skin does not contain a legacy Xbox/Windows mesh.");
        }

        var scene = XbxSceneFile.Parse(bytes);
        token.ThrowIfCancellationRequested();
        var textures = ReadTextures(request);
        var document = ModelDocument.CreateNative(request.OutputStem, ModelSourceKind.XbxScene,
            new XbxSceneNativeSource(scene, textures));
        MeshModelParser.AppendXbxMaterials(document, scene);
        XbxGeometryWriter.PopulateXbxScene(document, scene, textures, request.WorldzoneScale, skeleton);
        if (document.TriangleCount == 0 || document.Skeletons.Count != 1 ||
            document.Meshes.SelectMany(mesh => mesh.Primitives).Any(primitive => primitive.Skin is null))
        {
            throw new InvalidDataException("The selected skin did not bind all its geometry to this skeleton.");
        }

        SkaAnimationWriter.PopulateSkaAnimations(document, 0, [selected], preserveConstantChannels: true);
        if (document.Animations is not [var animation] || !animation.Channels.Any(channel => channel.KeyCount > 0))
        {
            throw new InvalidDataException("The selected THUG2 character animation contains no joint keys.");
        }
        return document;
    }

    private static MeshChecksumTextureResolver? ReadTextures(MeshImportRequest request)
    {
        var name = MeshTypeDetector.GetStem(request.FileName) + ".tex.xbx";
        byte[]? bytes;
        if (request.TexturePath is { } selected)
        {
            var path = Directory.Exists(selected) ? FileSystemAssetSource.FindRelativeFile(selected, name) : selected;
            if (path is null || !path.EndsWith(".tex.xbx", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            {
                throw new InvalidDataException($"The selected texture source does not contain an Xbox/Windows .tex.xbx bank for {request.FileName}.");
            }
            bytes = File.ReadAllBytes(path);
        }
        else
        {
            bytes = request.Source.TryReadRelativeCompanion(name);
        }
        if (bytes is null)
        {
            return null;
        }
        request.CancellationToken.ThrowIfCancellationRequested();
        var bank = XbxTexFile.Parse(bytes);
        if (!bank.Success)
        {
            throw new InvalidDataException($"Could not decode the selected Xbox/Windows texture bank for {request.FileName}.");
        }
        // Dictionary order follows the native loader when a bank contains the same checksum twice.
        return MeshCompanionResolver.CreateXbxTextureResolver(bank.Textures.Where(texture => texture.Pixels is not null)
            .DistinctBy(texture => texture.Checksum).ToDictionary(texture => texture.Checksum));
    }
}
