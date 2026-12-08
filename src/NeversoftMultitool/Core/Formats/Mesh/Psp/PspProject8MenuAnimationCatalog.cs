// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>Joins the startup-called PSP menu registers to their original PAK entries and reference rig.</summary>
internal static class PspProject8MenuAnimationCatalog
{
    internal const string MenuPackage = "worlds/worldzones/z_mainmenu/z_mainmenu.pak.psp";
    internal const string MenuScript = "worlds/worldzones/z_mainmenu/z_mainmenu_scripts.qb.psp";
    internal const string FrontEnd = "animload_THPS7_FrontEnd";
    private const string SuperModels = "animload_THPS7_SuperModels";
    private const string LoaderScript = "scripts/allanims.qb.psp";
    private const string LoaderPackage = "pak/dbgq.pak.psp";
    private const int BoneCount = 52;
    private const uint ClipFlags = 0x06834000;
    internal static readonly uint RigKey = Key.HashLower("THPS7_human");
    private static readonly uint SkaType = Key.HashLower(".ska");

    internal static Library? ReadInput(string input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!File.Exists(input))
        {
            return null;
        }
        var file = new FileInfo(input);
        if (file.Name.Equals(PspRemixParkPaths.Disc, StringComparison.OrdinalIgnoreCase))
        {
            var archive = ArchiveAssetBackend.TryOpen(file.FullName);
            if (archive is null)
            {
                return null;
            }
            using (archive.FileSystem)
            {
                return PspRemixParkSources.IsDisc(archive) ? Read(new PspRemixParkSources(archive), token) : null;
            }
        }
        if (!file.Name.Equals(Path.GetFileName(MenuPackage), StringComparison.OrdinalIgnoreCase) ||
            file.Directory?.Parent?.Parent?.Parent is not { } datap)
        {
            return null;
        }
        var sources = new PspRemixParkSources(datap.FullName);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(sources.FindFile(MenuPackage)?.FileSystemPath, file.FullName, comparison)
            ? Read(sources, token) : null;
    }

    internal static Library? Read(PspRemixParkSources sources, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (sources.FindFile(MenuPackage) is not { } menu || ReadRegistry(sources, token) is not { } registry)
        {
            return null;
        }
        var clips = PspProject8ParkPackage.ReadPackage(menu, package =>
        {
            var startup = PspProject8ParkPackage.ReadMember(package, MenuScript, token, ".sqb", 0x874A0134);
            if (startup is null)
            {
                return null;
            }
            var script = new Thps3ProQb(startup, token);
            if (!References(script, "z_mainmenu_startup", FrontEnd) || !References(script, "z_mainmenu_startup", SuperModels))
            {
                return null;
            }
            var registrations = new Dictionary<uint, Registration>();
            if (!ReadLoader(registry, FrontEnd, registrations, token) ||
                !ReadLoader(registry, SuperModels, registrations, token))
            {
                return null;
            }
            var entries = package.Entries.Where(entry => entry.PakTypeHash == SkaType)
                .ToLookup(entry => entry.PakAssetChecksum);
            var tables = ReadKeyTables(sources, token);
            var result = new List<Clip>(registrations.Count);
            foreach (var registered in registrations.Values)
            {
                token.ThrowIfCancellationRequested();
                var candidates = entries[registered.AssetKey].Take(2).ToArray();
                if (candidates is not [{ PakFlags: 0, InCompanion: false, Size: >= 20 and <= 4 * 1024 * 1024 } member])
                {
                    throw new InvalidDataException($"Missing or ambiguous Project 8 PSP menu animation '{registered.Path}'.");
                }
                using var stream = package.OpenRead(member, token);
                var bytes = new byte[(int)member.Size];
                stream.ReadExactly(bytes);
                result.Add(new Clip(registered, ParseClip(bytes, registered.Name, tables)));
            }
            return result;
        }, token);
        return clips is null ? null : new Library(ReadHumanRig(sources, token), clips);
    }

    internal static Thps3ProQb? ReadRegistry(PspRemixParkSources sources, CancellationToken token)
    {
        if (sources.FindFile(LoaderPackage) is not { } loader)
        {
            return null;
        }
        var file = PspProject8ParkPackage.ReadPackage(loader,
            package => PspProject8ParkPackage.ReadMember(package, LoaderScript, token), token);
        return file is null ? null : new Thps3ProQb(file, token);
    }

    internal static bool ReadLoader(Thps3ProQb registry, string loader,
        Dictionary<uint, Registration> destination, CancellationToken token)
    {
        if (registry.Function(Key.HashLower(loader)) is not { } body)
        {
            return false;
        }
        var count = destination.Count;
        var tokens = body.Span;
        uint reference = 0;
        for (var i = 0; i + 1 < tokens.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (Thps3ProQb.Named(tokens[i], "SetReferenceChecksum"))
            {
                reference = tokens[i + 1].Type == QbTokenType.Name ? tokens[i + 1].NameChecksum : 0;
            }
            if (reference != RigKey || i + 8 >= tokens.Length ||
                tokens[i].Type != QbTokenType.Arg || !Thps3ProQb.Named(tokens[i + 1], "LoadFunction") ||
                tokens[i + 2].Type != QbTokenType.KeywordAllArgs ||
                !Thps3ProQb.Assigns(tokens, i + 3, "name", QbTokenType.String) ||
                !Thps3ProQb.Assigns(tokens, i + 6, "descChecksum", QbTokenType.Name) ||
                tokens[i + 5].StringValue is not { } path || !path.EndsWith(".ska", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            var descriptor = tokens[i + 8].NameChecksum;
            var key = unchecked(reference + descriptor);
            var name = registry.ResolveName(descriptor);
            if (Key.HashLower(name) != descriptor)
            {
                // Stripped QB name tables may still identify the descriptor via the registered asset path.
                var stem = Path.GetFileNameWithoutExtension(path.Replace('\\', '/'));
                name = Key.HashLower(stem) == descriptor ? stem : $"0x{descriptor:X8}";
            }
            if (!destination.TryAdd(key, new Registration(key, descriptor, name, path, loader)))
            {
                throw new InvalidDataException($"Ambiguous Project 8 PSP menu animation key {key:X8}.");
            }
        }
        return destination.Count > count;
    }

    internal static bool References(Thps3ProQb script, string function, string name)
    {
        if (script.Function(Key.HashLower(function)) is not { } body)
        {
            return false;
        }
        foreach (var token in body.Span)
        {
            if (Thps3ProQb.Named(token, name)) return true;
        }
        return false;
    }

    internal static Ps2Skeleton ReadHumanRig(PspRemixParkSources sources, CancellationToken token)
    {
        var rigBytes = ReadRequiredPackage(sources, "worlds/global/global.pak.psp", package =>
            ReadAsset(package, ".ske", RigKey, 5376, token), token);
        if (!ThawSkeletonFile.IsExactLittleEndianThawSkeleton(rigBytes))
        {
            throw new InvalidDataException("Invalid Project 8 PSP THPS7_human skeleton.");
        }
        var rig = ThawSkeletonFile.Parse(rigBytes);
        if (rig.Bones.Length != BoneCount || rig.Bones[30].NameChecksum != Key.HashLower("Bone_Head"))
        {
            throw new InvalidDataException("The Project 8 PSP THPS7_human skeleton has an unexpected joint order.");
        }
        return rig;
    }

    internal static SkaCompressTable ReadKeyTables(PspRemixParkSources sources, CancellationToken token) =>
        SkaCompressTable.TryLoad(
            ReadFile(sources, "anims/standardkeyq.bin", token), ReadFile(sources, "anims/standardkeyt.bin", token))
        ?? throw new InvalidDataException("Invalid Project 8 PSP animation key tables.");

    internal static SkaAnimation ParseClip(byte[]? bytes, string name, SkaCompressTable table)
    {
        if (bytes is not { Length: >= 20 } || BinaryPrimitives.ReadUInt32LittleEndian(bytes) != SkaThawParser.ThawVersion ||
            BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)) != ClipFlags)
        {
            throw new InvalidDataException($"Invalid Project 8 PSP {name} animation header.");
        }
        var clip = SkaFile.Parse(bytes, table);
        if (clip.BoneTracks.Length != BoneCount || !float.IsFinite(clip.Duration) || clip.Duration <= 0 ||
            clip.CustomKeys.Length != 0)
        {
            throw new InvalidDataException($"Project 8 PSP {name} does not match its source rig.");
        }
        return clip;
    }

    internal static T ReadRequiredPackage<T>(PspRemixParkSources sources, string path, Func<IArchiveFileSystem, T?> read,
        CancellationToken token) where T : class
    {
        var source = sources.FindFile(path) ?? throw new InvalidDataException($"Missing Project 8 PSP package '{path}'.");
        return PspProject8ParkPackage.ReadPackage(source, read, token) ??
            throw new InvalidDataException($"Missing Project 8 PSP skater motion data in '{path}'.");
    }

    internal static byte[]? ReadAsset(IArchiveFileSystem package, string type, uint assetKey, int length, CancellationToken token)
    {
        var typeKey = Key.HashLower(type);
        var matches = package.Entries.Where(entry => entry.PakAssetChecksum == assetKey).Take(2).ToArray();
        if (matches is not [{ PakFlags: 0, InCompanion: false } member] ||
            member.PakTypeHash != typeKey || member.Size != length)
        {
            return null;
        }

        using var stream = package.OpenRead(member, token);
        var bytes = new byte[length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static byte[] ReadFile(PspRemixParkSources sources, string path, CancellationToken token) =>
        PspRemixParkSources.ReadSmall(sources.FindFile(path) ??
            throw new InvalidDataException($"Missing Project 8 PSP animation input '{path}'."), token);

    internal sealed record Registration(uint AssetKey, uint Descriptor, string Name, string Path, string Loader);
    internal sealed record Clip(Registration Registration, SkaAnimation Animation);
    internal sealed record Library(Ps2Skeleton Rig, IReadOnlyList<Clip> Clips);
}
