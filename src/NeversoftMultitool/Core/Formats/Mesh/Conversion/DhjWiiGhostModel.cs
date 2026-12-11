// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Builds a single weighted actor from the saved body and original board.</summary>
internal sealed record DhjWiiGhostModel(DhjWiiGhostAssets Assets, ModelDocument Document, int BodyTriangles)
{
    internal static DhjWiiGhostModel Build(DhjWiiGhostAssets assets, DhjWiiGhostRig rig, CancellationToken token)
    {
        var document = new ModelDocument
        {
            Name = Path.GetFileNameWithoutExtension(assets.Body.AuthoredPath),
            SourceKind = ModelSourceKind.XbxScene,
            PreserveVertexNormals = true
        };
        document.Skeletons.Add(Ps2SceneGeometryWriter.BuildPs2Skeleton(rig.Target));
        Append(document, assets.Body, rig.Target, "body", token);
        var bodyTriangles = document.TriangleCount;
        Append(document, assets.Board, rig.Target, "board", token);
        return new(assets, document, bodyTriangles);
    }

    private static void Append(ModelDocument document, DhjWiiGhostPart part, Ps2Skeleton rig,
        string role, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var source = new FileSystemAssetSource(part.Mesh);
        var scene = NgcSceneFile.ParseForExport(source.ReadBytes(), out var wii, out var coverage);
        if (!wii)
        {
            throw new InvalidDataException($"The original '{role}' does not use the Wii GX skin format.");
        }
        var stem = MeshTypeDetector.GetStem(source.EntryName);
        var textures = MeshCompanionResolver.BuildNgcSceneTextureBank(source, stem, part.Texture, bindings: coverage)
            ?? throw new InvalidDataException($"The original Wii '{role}' texture bank could not be decoded.");
        // The board and body use the same bind space. The board's own GX weights animate its
        // root, deck ends and trucks on the selected actor rig.
        XbxGeometryWriter.AppendExplicitSkinPart(document, scene, textures.ResolveTexture, role, 0, rig, null, token, textures);
    }
}
