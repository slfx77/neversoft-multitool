// SPDX-License-Identifier: 0BSD
using System.Diagnostics.CodeAnalysis;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture.NextGen;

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
        },
        CreateProfile("Cartoon", "z_cartoon", 0x7DD3D71D, 0xDA12D34F, 0x6EBF4F4B, 0xBBFD92DD),
        CreateProfile("Capitol", "z_center", 0x5080FDAF, 0xF741F9FD, 0x43EC65F9, 0x96AEB86F),
        CreateProfile("Factory", "z_factory", 0xA33AA75F, 0x04FBA30D, 0xB0563F09, 0x6514E29F),
        CreateProfile("Funpark", "z_funpark", 0x8D0D01D2, 0x2ACC0580, 0x9E619984, 0x4B234412),
        CreateProfile("Suburbia", "z_houses", 0x9E077C42, 0x39C67810, 0x8D6BE414, 0x58293982),
        CreateProfile("City Park", "z_citypark", 0xF8F44D9B, 0x5F3549C9, 0xEB98D5CD, 0x3EDA085B),
        CreateProfile("School (Exterior)", "z_outschool", 0x2D68C9E0, 0x8AA9CDB2, 0x3E0451B6, 0xEB468C20),
        CreateProfile("Training", "z_training", 0x46DD005E, 0xE11C040C, 0x55B19808, 0x80F3459E)
    ];

    private static Ps3ParkPackage.Profile CreateProfile(string name, string zone, uint scene, uint textures,
        uint geometryVram, uint textureVram) =>
        new(name, zone, 0x7EA7357B, scene, 0, 0x3C828389, 0x1CD4C0A7, ".mdl.ps3")
        {
            ParkResources = new(textures, geometryVram, textureVram)
        };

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
    internal ArchiveAssetSource OriginalMain => _resources.OriginalMain;
    internal AssetSource GeometryVram => _resources.GeometryVram;
    internal AssetSource Textures => _resources.Textures;
    internal AssetSource TextureVram => _resources.TextureVram
        ?? throw new InvalidDataException("Project 8 PS3 requires the original texture VRAM.");

    internal MeshChecksumTextureResolver LoadTextures(XbxScene.XbxScene scene, CancellationToken token) =>
        NextGenSkinTextures.ReadParkWithWaterCubes(Textures, TextureVram, scene.Materials,
            static material => P8Ps3WaterInputs.From(material)?.CubeChecksum, token).Diffuse;

    internal P8Ps3ParkTextureBank LoadTextureBank(XbxScene.XbxScene scene, CancellationToken token)
    {
        var bank = NextGenSkinTextures.ReadParkWithWaterCubes(Textures, TextureVram, scene.Materials,
            static material => P8Ps3WaterInputs.From(material)?.CubeChecksum, token);
        var textures = new HashSet<uint>();
        foreach (var material in scene.Materials)
        {
            token.ThrowIfCancellationRequested();
            if (material.NextGenPs3 is { } shader)
            {
                textures.UnionWith(shader.TextureChecksums);
            }
        }

        var mips = NextGenTexFile.ReadPs3BcMipChains(bank.Dictionary, bank.Vram, textures, token);
        return new P8Ps3ParkTextureBank(bank.Diffuse, mips);
    }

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
