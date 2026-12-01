// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>A selectable PSP outfit and shop action declared by QBs within a single retail owner.</summary>
internal sealed record PspRemixSkaterSelection(string Owner, Thug2XbxSkaterRoster.Profile Profile,
    Thug2XbxSkaterRecipe Outfit, Thug2XbxShopMotion Motion)
{
    internal static Func<Thug2XbxSkaterRoster.Profile, PspRemixSkaterSelection?> Reader(
        PspRemixParkSources sources, string owner, CancellationToken token)
    {
        byte[]? ReadScript(string path) => sources.FindFile(path) is { } member
            ? PspRemixParkSources.ReadSmall(member, token) : null;
        Thug2XbxShopMotion motion;
        try
        {
            motion = Thug2XbxShopMotion.Read(ReadScript, token);
            if (sources.FindFile(NativePath(motion.RigPath, "skeletons/", ".ske", ".ps2")) is null ||
                sources.FindFile(NativePath(motion.ClipPath, "anims/", ".ska", ".ps2")) is null ||
                sources.FindFile("pre/bits.pre") is null && (sources.FindFile("pre/bits/anims/standardkeyQ.bin") is null ||
                    sources.FindFile("pre/bits/anims/standardkeyT.bin") is null))
            {
                return _ => null;
            }
        }
        catch (Exception ex) when (PspRemixParkSources.OptionalFailure(ex))
        {
            return _ => null;
        }

        var readOutfit = Thug2XbxSkaterRecipe.Reader(ReadScript, remixPsp: true, token);
        return profile =>
        {
            try
            {
                var outfit = readOutfit(profile);
                foreach (var part in outfit.Parts)
                {
                    var path = NativePath(part.Mesh, "models/", ".skin", ".psp");
                    if (sources.FindFile(path) is null || sources.FindFile(CasPath(path)) is null) return null;
                }
                foreach (var art in new[] { outfit.Grip, outfit.Deck })
                {
                    if (art is not null && sources.FindFile(ImagePath(art.Image)) is null) return null;
                }
                return new PspRemixSkaterSelection(owner, profile, outfit, motion);
            }
            catch (Exception ex) when (PspRemixParkSources.OptionalFailure(ex))
            {
                // Extra head pieces, bone groups, or a missing resource leave the original image selectable.
                return null;
            }
        };
    }

    internal static string NativePath(string name, string directory, string extension, string platform)
    {
        var path = AssetSource.NormalizeRelativeCompanionPath(name);
        if (path is null || !path.StartsWith(directory, StringComparison.OrdinalIgnoreCase) ||
            !path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Invalid Remix skater asset declaration '{name}'.");
        return path + platform;
    }

    internal static string CasPath(string skinPath) => skinPath[..^".skin.psp".Length] + ".cas.ps2";

    internal static string ImagePath(string declaration) => Path.HasExtension(declaration)
        ? throw new InvalidDataException($"Invalid Remix board image '{declaration}'.")
        : NativePath(declaration, "textures/boards/", "", ".img.psp");

    internal static SkaCompressTable ReadTable(PspRemixParkSources sources, CancellationToken token)
    {
        const string rotations = "anims/standardkeyQ.bin";
        const string translations = "anims/standardkeyT.bin";
        byte[] q, t;
        if (sources.FindFile("pre/bits.pre") is { } package)
        {
            var bytes = PspRemixParkSources.ReadSmall(package, token);
            var members = CompressedPreArchive.GetFileList(bytes);
            q = Member(rotations);
            t = Member(translations);

            byte[] Member(string name)
            {
                var matches = members.Where(e => e.FullName.Replace('\\', '/').Equals(name, StringComparison.OrdinalIgnoreCase))
                    .Take(2).ToArray();
                if (matches is not [{ Size: 2048 } entry])
                    throw new InvalidDataException($"Missing or malformed {name} in Remix bits.pre.");
                var length = ArchiveEntryDecoder.GetStoredSize(ArchiveAssetType.CompressedPre, entry);
                return ArchiveEntryDecoder.Decode(ArchiveAssetType.CompressedPre, entry,
                    bytes.AsSpan(checked((int)entry.Offset), checked((int)length)).ToArray());
            }
        }
        else
        {
            q = ReadAsset(sources, "pre/bits/" + rotations, token);
            t = ReadAsset(sources, "pre/bits/" + translations, token);
        }
        return SkaCompressTable.TryLoad(q, t) ?? throw new InvalidDataException("Invalid Remix shop key tables.");
    }

    internal static byte[] ReadAsset(PspRemixParkSources sources, string path, CancellationToken token) =>
        PspRemixParkSources.ReadSmall(sources.FindFile(path) ?? throw new InvalidDataException($"Missing Remix asset '{path}'."), token);
}
