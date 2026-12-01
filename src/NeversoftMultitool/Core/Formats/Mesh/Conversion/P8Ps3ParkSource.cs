// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Retains Skate Park's original PS3 scene and its exact paired VRAM and texture resources.</summary>
internal sealed class P8Ps3ParkSource(Ps3ParkPackage resources) : IDisposable
{
    internal const string Name = "Skate Park";
    internal const string PrimaryName = "z_cretepark.pak.ps3";
    private static readonly Ps3ParkPackage.Profile Profile = new(Name, "z_cretepark", 0x7EA7357B, null,
        0, 0x3C828389, 0x1CD4C0A7, ".mdl.ps3");

    internal AssetSource Main => resources.Main;
    internal AssetSource GeometryVram => resources.GeometryVram;
    internal AssetSource Textures => resources.Textures;
    internal AssetSource TextureVram => resources.TextureVram
        ?? throw new InvalidDataException("Project 8 PS3 requires the original texture VRAM.");
    internal static string? FindPrimaryPackage(string input) => Ps3ParkPackage.FindPrimaryPackage(Profile, input);
    internal static P8Ps3ParkSource? TryOpen(string input, CancellationToken token = default) =>
        Wrap(Ps3ParkPackage.TryOpen(Profile, input, token));
    internal static P8Ps3ParkSource? TryOpen(AssetSource main, CancellationToken token = default) =>
        Wrap(Ps3ParkPackage.TryOpen(Profile, main, token));
    internal static P8Ps3ParkSource? ReadFolderPackage(string package, ExploreSourceLifetime folder, CancellationToken token) =>
        Wrap(Ps3ParkPackage.ReadFolderPackage(Profile, package, folder, token));

    private static P8Ps3ParkSource? Wrap(Ps3ParkPackage? source) => source is null ? null : new(source);
    public void Dispose() => resources.Dispose();
}
