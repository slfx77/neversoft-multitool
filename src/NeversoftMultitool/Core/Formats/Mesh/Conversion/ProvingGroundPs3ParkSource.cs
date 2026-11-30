// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>The named PS3 zone, original primary scene, and sibling geometry and texture allocations.</summary>
internal sealed class ProvingGroundPs3ParkSource : IDisposable
{
    // The main keys select the terrain within each zone. BW Bridge also has a separate, empty flag-2 scene.
    private static readonly Ps3ParkPackage.Profile[] Regions =
    [
        new("Bedroom", "z_bedroom", 0x2C3B5ADC, 0xAB0B6E29, 0x99D22D81, 0x3F57C28A, 0xEA151F1C, ".scn.ps3"),
        new("BW Bridge", "z_bw_bridge", 0x2C3B5ADC, 0x73D2F188, 0x2D8C8FCF, 0x3F57C28A, 0xEA151F1C, ".scn.ps3")
    ];
    private readonly Ps3ParkPackage _resources;

    private ProvingGroundPs3ParkSource(Ps3ParkPackage.Profile profile, Ps3ParkPackage resources)
    {
        Name = profile.Name;
        Zone = profile.Zone;
        _resources = resources;
    }

    internal string Name { get; }
    internal string Zone { get; }
    internal AssetSource Main => _resources.Main;
    internal AssetSource GeometryVram => _resources.GeometryVram;

    internal XbxScene.XbxScene Parse(byte[] data, CancellationToken token) =>
        Project8Ps3ParkSceneFile.ParseProvingGround(data, GeometryVram.ReadBytes(), token);

    internal MeshChecksumTextureResolver LoadTextures(CancellationToken token) =>
        NextGenSkinTextures.FromPark(_resources.Textures, _resources.TextureVram, token);

    internal static bool TryGetRegion(string fileName, out string name, out string zone)
    {
        foreach (var profile in Regions)
        {
            if (profile.PrimaryName.Equals(Path.GetFileName(fileName), StringComparison.OrdinalIgnoreCase))
            {
                name = profile.Name;
                zone = profile.Zone;
                return true;
            }
        }
        name = zone = string.Empty;
        return false;
    }

    internal static IReadOnlyList<string> FindPackages(string input) =>
        Regions.Select(region => Ps3ParkPackage.FindPrimaryPackage(region, input)).OfType<string>().ToArray();

    internal static ProvingGroundPs3ParkSource? TryOpen(string input, CancellationToken token = default) =>
        Open(region => Ps3ParkPackage.TryOpen(region, input, token));

    internal static ProvingGroundPs3ParkSource? TryOpen(AssetSource main, CancellationToken token = default) =>
        Open(region => Ps3ParkPackage.TryOpen(region, main, token));

    internal static ProvingGroundPs3ParkSource? ReadFolderPackage(string package, ExploreSourceLifetime folder,
        CancellationToken token) => Open(region => Ps3ParkPackage.ReadFolderPackage(region, package, folder, token));

    private static ProvingGroundPs3ParkSource? Open(Func<Ps3ParkPackage.Profile, Ps3ParkPackage?> open)
    {
        foreach (var region in Regions)
        {
            if (open(region) is { } resources)
            {
                return new ProvingGroundPs3ParkSource(region, resources);
            }
        }
        return null;
    }

    public void Dispose() => _resources.Dispose();
}
