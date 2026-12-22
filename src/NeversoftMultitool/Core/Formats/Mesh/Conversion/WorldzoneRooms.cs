// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Townspeople;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Puts the shops of an American Wasteland level into it, such as the barber's and the skate shop of Hollywood. The game
///     keeps each in a zone of its own and loads it when the skater comes near; the people inside belong to the level.
/// </summary>
/// <remarks>
///     <c>SkateZones</c> in <c>zone_links.qb</c> lists for each level the zones that lead on from it: its shops, whose names begin
///     with the level's (<c>z_ho_barbershop</c>), and the passages to other levels (<c>z_hobh</c>), which stay on their own.
/// </remarks>
internal static class WorldzoneRooms
{
    /// <summary>Adds the shops of a level to it.</summary>
    /// <param name="document">The level.</param>
    /// <param name="request">The level's package and the viewer's choices.</param>
    internal static void Append(ModelDocument document, MeshImportRequest request)
    {
        var token = request.CancellationToken;
        var isAdded = false;
        foreach (var source in Find(request.Source, token))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                Add(document, new MeshModelParser().Parse(new MeshImportRequest
                {
                    Source = source,
                    FileName = source.EntryName,
                    OutputStem = source.EntryName[..source.EntryName.IndexOf('.')],
                    SourceKind = request.SourceKind,
                    WorldzoneScale = request.WorldzoneScale,
                    WorldzoneTimeOfDay = request.WorldzoneTimeOfDay,
                    VisibilityOverrides = request.VisibilityOverrides,
                    CancellationToken = token
                }));
                isAdded = true;
            }
            catch (Exception failure) when (Thps4Ps2LevelSources.IsInputFailure(failure))
            {
                // A level without one of its shops is still worth showing.
            }
        }

        if (isAdded)
        {
            ModelDocumentGeometryAdapter.FinalizeTriangleCount(document);
        }
    }

    /// <summary>Finds the packages of a level's shops.</summary>
    internal static List<AssetSource> Find(AssetSource level, CancellationToken token)
    {
        var rooms = new List<AssetSource>();
        if (WorldzoneTown.ZoneName(level.EntryName) is not { } name || Path.GetFileName(level.EntryName).Contains("_net.", StringComparison.OrdinalIgnoreCase) ||
            Ps2WorldzoneInstall.FromZone(level, token) is not { } install || WorldzoneTown.Open(install, "pak/qb.pak.ps2", token) is not { } global)
        {
            return rooms;
        }

        try
        {
            if (WorldzoneTown.Read(global, "scripts/game/zone_links.qb") is not { } file ||
                new Thps3ProQb(file, token).Global(QbChecksum.HashLower("SkateZones"))?.Field(name)?.Field("transitionzones") is not { } zones)
            {
                return rooms;
            }

            rooms.AddRange(zones.Elements().Select(static zone => zone.Name.ToLowerInvariant())
                .Where(zone => zone.StartsWith(name + "_", StringComparison.OrdinalIgnoreCase))
                .Select(zone => install.Find($"worlds/worldzones/{zone}/{zone}.pak.ps2", token)).OfType<AssetSource>());
        }
        catch (InvalidDataException)
        {
            // The list has another form in this game.
        }

        return rooms;
    }

    // The level has the sky already.
    private static void Add(ModelDocument level, ModelDocument room)
    {
        var prefix = room.Name + "__";
        var materials = new Dictionary<int, int>();
        var meshes = new Dictionary<int, int>();
        foreach (var node in room.Nodes)
        {
            if (node.MeshIndex is not { } index || IsSky(room.Meshes[index]))
            {
                continue;
            }

            if (!meshes.TryGetValue(index, out var mesh))
            {
                var part = room.Meshes[index];
                var copy = new ModelMesh { Name = prefix + part.Name };
                copy.NativeMetadata.AddRange(part.NativeMetadata);
                copy.Primitives.AddRange(part.Primitives.Select(primitive => primitive.WithMaterialIndex(Material(primitive.MaterialIndex))));
                level.Meshes.Add(copy);
                meshes[index] = mesh = level.Meshes.Count - 1;
            }

            ModelDocumentGeometryAdapter.AddMeshNode(level, prefix + node.Name, mesh, node.Transform);
        }

        // One switch for the same state of the story serves the level and its shops.
        level.VisibilityGroups.AddRange(room.VisibilityGroups.Where(group => !level.VisibilityGroups.Exists(known => known.Id == group.Id)));

        int Material(int index)
        {
            if (index < 0)
            {
                return index;
            }

            if (!materials.TryGetValue(index, out var known))
            {
                var material = room.Materials[index];
                int? texture = material.TextureIndex is { } picture ? Texture(room.Textures[picture]) : null;
                materials[index] = known = ModelDocumentGeometryAdapter.AddMaterial(level, material.WithTextureIndex(texture));
            }

            return known;
        }

        int Texture(ModelTexture picture) => ModelDocumentGeometryAdapter.AddTexture(level, prefix + picture.Name, picture.PngBytes!,
            picture.NativeChecksum, picture.WrapU, picture.WrapV, distinguishChecksumVariantsByContent: true);
    }

    private static bool IsSky(ModelMesh mesh) =>
        mesh.Primitives.Exists(static primitive => primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>().Any());
}
