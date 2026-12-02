// SPDX-License-Identifier: 0BSD
using System.Diagnostics.CodeAnalysis;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Retains an original Project 8 PS3 park and its paired geometry and texture resources.</summary>
internal sealed class P8Ps3ParkSource : IDisposable
{
    private static readonly Ps3ParkPackage.Profile[] Profiles =
    [
        new("Skate Park", "z_cretepark", 0x7EA7357B, null, 0, 0x3C828389, 0x1CD4C0A7, ".mdl.ps3"),
        new("Slums", "z_ghetto", 0x7EA7357B, 0x262CFA5A, 0, 0x3C828389, 0x1CD4C0A7, ".mdl.ps3")
        {
            ParkResources = new(0x81EDFE08, 0x3540620C, 0xE002BF9A)
        },
        new("Z_Skateshop", "z_skateshop", 0x7EA7357B, 0x687DD86F, 0, 0x3C828389, 0x1CD4C0A7, ".mdl.ps3")
        {
            ParkResources = new(0xCFBCDC3D, 0x7B114039, 0xAE539DAF)
        }
    ];

    private readonly Ps3ParkPackage _resources;

    private P8Ps3ParkSource(Ps3ParkPackage.Profile profile, Ps3ParkPackage resources)
    {
        ParkName = profile.Name;
        Zone = profile.Zone;
        _resources = resources;
    }

    internal string ParkName { get; }
    internal string Zone { get; }
    internal AssetSource Main => _resources.Main;
    internal AssetSource GeometryVram => _resources.GeometryVram;
    internal AssetSource Textures => _resources.Textures;
    internal AssetSource TextureVram => _resources.TextureVram
        ?? throw new InvalidDataException("Project 8 PS3 requires the original texture VRAM.");

    internal static string? FindPrimaryPackage(string input) => ResolvePackages(input)
        .Select(static park => park.Package).FirstOrDefault();

    /// <summary>Locates catalog candidates without acquiring their package owners.</summary>
    internal static IReadOnlyList<string> FindPackages(string input) => ResolvePackages(input)
        .Select(static park => park.Package).ToArray();

    /// <summary>Identifies a catalog candidate by basename. Opening the package checks its ownership.</summary>
    internal static bool TryGetPark(string input, [NotNullWhen(true)] out string? parkName,
        [NotNullWhen(true)] out string? zone)
    {
        var profile = FindProfileByBasename(input);
        parkName = profile?.Name;
        zone = profile?.Zone;
        return profile is not null;
    }

    [SuppressMessage("Reliability", "CA2000",
        Justification = "Wrap transfers a non-null package to the returned source, which retires it on disposal.")]
    internal static P8Ps3ParkSource? TryOpen(string input, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var profile = ResolvePackages(input).Select(static park => park.Profile).FirstOrDefault();
        return profile is null ? null : Wrap(profile, Ps3ParkPackage.TryOpen(profile, input, token));
    }

    [SuppressMessage("Reliability", "CA2000",
        Justification = "The matched package transfers to the returned source, which retires it on disposal.")]
    internal static P8Ps3ParkSource? TryOpen(AssetSource main, CancellationToken token = default)
    {
        foreach (var profile in Profiles)
        {
            if (Ps3ParkPackage.TryOpen(profile, main, token) is { } resources)
            {
                return new P8Ps3ParkSource(profile, resources);
            }
        }
        return null;
    }

    [SuppressMessage("Reliability", "CA2000",
        Justification = "Wrap transfers a non-null package to the returned source, which retires it on disposal.")]
    internal static P8Ps3ParkSource? ReadFolderPackage(string package, ExploreSourceLifetime folder, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var profile = FindProfileByBasename(package);
        return profile is null ? null : Wrap(profile, Ps3ParkPackage.ReadFolderPackage(profile, package, folder, token));
    }

    private static Ps3ParkPackage.Profile? FindProfileByBasename(string path)
    {
        var basename = Path.GetFileName(path);
        return Profiles.FirstOrDefault(profile => string.Equals(basename, profile.PrimaryName, StringComparison.OrdinalIgnoreCase));
    }

    private static IEnumerable<(Ps3ParkPackage.Profile Profile, string Package)> ResolvePackages(string input)
    {
        foreach (var profile in Profiles)
        {
            if (Ps3ParkPackage.FindPrimaryPackage(profile, input) is { } package)
            {
                yield return (profile, package);
            }
        }
    }

    private static P8Ps3ParkSource? Wrap(Ps3ParkPackage.Profile profile, Ps3ParkPackage? resources) =>
        resources is null ? null : new P8Ps3ParkSource(profile, resources);

    public void Dispose() => _resources.Dispose();
}
