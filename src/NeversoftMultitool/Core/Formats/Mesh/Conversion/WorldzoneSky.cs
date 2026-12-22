// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Townspeople;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Texture.Ps2Scene;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>The sky over a zone of American Wasteland, Project 8 or Proving Ground, and its colour at a time of day.</summary>
/// <remarks>
///     The record <c>Level_Z_HO</c> in <c>levels.qb</c> names the sky, where <c>TestLevel_Sky</c> stands for the default one, and
///     the colours of the four times of day, which are the level's own or those of <c>tod_manager.qb</c>. The console multiplies
///     the sky's textures by that colour, of which 128 is one, and the game begins in the afternoon.
/// </remarks>
/// <param name="Package">The package of the sky, below the game's data folder.</param>
/// <param name="Red">The red part of its colour.</param>
/// <param name="Green">The green part of its colour.</param>
/// <param name="Blue">The blue part of its colour.</param>
internal sealed record WorldzoneSky(AssetSource Package, int Red, int Green, int Blue)
{
    private const string Default = "default_sky";
    private const string SkySystem = "tod_manager_system_sky_params";

    // How far one set of values may refer to another.
    private const int Depth = 4;

    /// <summary>Finds the sky over a zone.</summary>
    /// <param name="zone">The zone's package in its game.</param>
    /// <param name="package">The bytes of the package.</param>
    /// <param name="entries">What it holds.</param>
    /// <param name="time">The time of day; the afternoon when it is not the night.</param>
    /// <param name="token">Cancels the reading.</param>
    /// <returns>The sky, or null when the zone has none or is not in its game.</returns>
    internal static WorldzoneSky? TryRead(AssetSource zone, byte[] package, List<(uint TypeHash, ArchiveEntry Entry)> entries,
        WorldzoneTimeOfDay time, CancellationToken token)
    {
        if (WorldzoneTown.ZoneName(zone.EntryName) is not { } name || Ps2WorldzoneInstall.FromZone(zone, token) is not { } install ||
            WorldzoneTown.Open(install, "pak/qb.pak.ps2", token) is not { } global)
        {
            return null;
        }

        try
        {
            if (WorldzoneTown.Read(global, "scripts/game/levels.qb") is not { } levels ||
                WorldzoneTown.Read(global, "scripts/engine/tod_manager.qb") is not { } manager)
            {
                return null;
            }

            var own = WorldzoneTown.Read(new WorldzonePedFiles.Package(package, entries), $"worlds/worldzones/{name}/{name}_scripts.qb");
            var (sky, red, green, blue) = Choose(name, new[] { own, manager, levels }.OfType<QbFile>(), time, token);
            return sky is not null && install.Find($"skies/{sky}/{sky}.pak.ps2", token) is { } source
                ? new WorldzoneSky(source, red, green, blue)
                : null;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>Picks a level's sky and its colour from the scripts.</summary>
    /// <param name="zone">The zone, such as <c>z_ho</c>.</param>
    /// <param name="files">The scripts, those of the zone first.</param>
    /// <param name="time">The time of day.</param>
    /// <param name="token">Cancels the reading.</param>
    /// <returns>The sky's name, or null when the level has none, and its colour.</returns>
    /// <exception cref="InvalidDataException">The scripts have no colour for the sky.</exception>
    internal static (string? Name, int Red, int Green, int Blue) Choose(string zone, IEnumerable<QbFile> files, WorldzoneTimeOfDay time,
        CancellationToken token)
    {
        var scripts = files.Select(file => new Thps3ProQb(file, token)).ToList();
        var level = Global(scripts, QbChecksum.HashLower("level_" + zone));
        var name = level is { } record ? record.Field("sky")?.Text.ToLowerInvariant() : Default;
        name = name == "testlevel_sky" ? Default : name;

        // The passages between levels have no record, and some levels set no times.
        var state = time is WorldzoneTimeOfDay.Night ? "night" : "afternoon";
        var system = level?.Field("tod_manager_params")?.Field("systems")?.Elements()
            .Where(static system => system.Flag(SkySystem)).Select(static system => (Thps3ProQb.Value?)system).FirstOrDefault();
        var cycle = system is { } times ? Find(scripts, times, state, Depth) : null;
        cycle ??= Global(scripts, QbChecksum.HashLower("tod_manager_system_sky_cycle"))?.Field(state);
        var colour = cycle is { Kind: QbTokenType.Name } reference ? Global(scripts, reference.Key) : cycle;
        return (name, Part("sky_red"), Part("sky_green"), Part("sky_blue"));

        int Part(string part) => colour is { } values && Find(scripts, values, part, Depth) is { Integer: >= 0 and <= 255 } value
            ? value.Integer
            : throw new InvalidDataException($"The sky of {zone} has no {part}.");
    }

    /// <summary>Adds the sky to a level of the PS2 version.</summary>
    internal void AppendTo(ModelDocument document, float scale, CancellationToken token)
    {
        var package = Package.ReadBytes();
        var name = Package.EntryName[..^".pak.ps2".Length];
        var geometry = PakArchive.GetTypedEntries(package)
            .Where(static entry => entry.TypeHash == Ps2WorldzoneDetection.WorldzoneLevelMdlTypeHash && !entry.Entry.InCompanion)
            .Select(static entry => entry.Entry).FirstOrDefault();
        if (geometry is null ||
            !ZoneTextureCatalog.TryBuild([new ZoneTextureCatalog.ZoneTexSource(name, package, true)], out var textures) || textures is null)
        {
            return;
        }

        // Its meshes only number their textures within a group; where they expect one in video memory tells which it is.
        var place = textures.CreateTex0ChecksumResolver(textures.FindTextureEntryHintBefore(name, geometry.Offset));

        // The file is a whole tree of nodes, unlike a level.
        var scene = Ps2GeomFile.ParseSky(package.AsSpan(checked((int)geometry.Offset), checked((int)geometry.Size)).ToArray());
        scene = new Ps2GeomScene
        {
            Leaves = scene.Leaves.ConvertAll(leaf => leaf.WithTexture(place(leaf.DmaTex0, leaf.GroupChecksum))),
            Inch = scene.Inch
        };
        var first = document.Meshes.Count;
        new Ps2GeomLayer(scene, Tint(textures.CreateTextureResolver()), place)
            .AppendTo(document, "sky__", new PsxSkyRenderMetadata(LayerIndex: 0), token);
        foreach (var vertices in document.Meshes.Skip(first).SelectMany(static mesh => mesh.Primitives).Select(static primitive => primitive.Vertices))
        {
            for (var i = 0; i < vertices.Length; i++)
            {
                vertices[i] = vertices[i] with { Position = vertices[i].Position * scale };
            }
        }
    }

    /// <summary>Gives the sky's textures its colour, each part clipped as the console clips it.</summary>
    internal MeshChecksumTextureResolver? Tint(MeshChecksumTextureResolver? textures) => textures is null
        ? null
        : checksum => textures(checksum) is { } picture ? Tint(picture) : null;

    private byte[] Tint(byte[] picture)
    {
        using var image = Image.Load<Rgba32>(picture);
        image.ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                foreach (ref var pixel in rows.GetRowSpan(y))
                {
                    pixel = new Rgba32(Times(pixel.R, Red), Times(pixel.G, Green), Times(pixel.B, Blue), pixel.A);
                }
            }
        });
        using var result = new MemoryStream();
        image.SaveAsPng(result);
        return result.ToArray();

        static byte Times(byte texel, int colour) => (byte)Math.Min(texel * colour / 128, byte.MaxValue);
    }

    // A value of a structure, or of those whose names it lists.
    private static Thps3ProQb.Value? Find(List<Thps3ProQb> scripts, Thps3ProQb.Value values, string name, int depth)
    {
        if (values.Kind != QbTokenType.StartStruct || depth == 0)
        {
            return null;
        }

        return values.Field(name) ?? values.Fields().Where(static field => field.Data is null)
            .Select(field => Global(scripts, field.Key.Key) is { } other ? Find(scripts, other, name, depth - 1) : null)
            .FirstOrDefault(static found => found is not null);
    }

    private static Thps3ProQb.Value? Global(List<Thps3ProQb> scripts, uint name) =>
        scripts.Select(script => script.Global(name)).FirstOrDefault(static found => found is not null);
}
