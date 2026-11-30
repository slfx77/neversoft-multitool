// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Texture.NextGen;
using NativeScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Adds the original shared pedestrian or environment textures referenced by a PG PS3 scene.</summary>
internal static class ProvingGroundPs3GlobalTextures
{
    private sealed record Bank(string Name, uint ShortKey, uint DictionaryKey, uint VramKey);
    private static readonly Bank[] Characters = [new("global_ped_tex", 0x5736C6BB, 0x144B04AD, 0x75A4453F)];
    private static readonly Bank[] Levels =
    [
        new("global_env_tex", 0x123741F3, 0x695100C3, 0x08BE4151),
        new("global_ad_tex", 0x8874FFEA, 0x5402F5E5, 0x35EDB477)
    ];

    internal static MeshChecksumTextureResolver? WithGlobals(AssetSource source, NativeScene scene,
        MeshChecksumTextureResolver? local, bool park, CancellationToken token)
    {
        var data = FindDataRoot(source);
        if (data is null)
        {
            return local;
        }
        var missing = new HashSet<uint>();
        foreach (var material in scene.Materials)
        {
            token.ThrowIfCancellationRequested();
            if (material.NextGenPs3?.DiffuseTextureIndex is not null &&
                material.Passes is [{ TextureChecksum: > 0 } pass] && local?.Invoke(pass.TextureChecksum) is null)
            {
                missing.Add(pass.TextureChecksum);
            }
        }
        var images = new Dictionary<uint, byte[]>();
        foreach (var bank in park ? Levels : Characters)
        {
            if (missing.Count == 0)
            {
                break;
            }
            token.ThrowIfCancellationRequested();
            if (ReadBank(data, bank, token) is not { } resolve)
            {
                continue;
            }
            foreach (var key in missing.ToArray())
            {
                token.ThrowIfCancellationRequested();
                if (resolve(key) is not { Length: > 0 } png)
                {
                    continue;
                }
                images.Add(key, png);
                missing.Remove(key);
            }
        }
        return images.Count == 0 ? local : checksum => images.GetValueOrDefault(checksum) ?? local?.Invoke(checksum);
    }

    private static string? FindDataRoot(AssetSource source)
    {
        var path = source switch
        {
            FileSystemAssetSource file => file.FileSystemPath,
            ArchiveAssetSource archive when archive.Backend.FileSystem.Parent is null => archive.Backend.ArchivePath,
            _ => null
        };
        if (path is null)
        {
            return null;
        }
        for (var folder = new FileInfo(path).Directory; folder is not null; folder = folder.Parent)
        {
            if (folder.Name.Equals("MODELS", StringComparison.OrdinalIgnoreCase) ||
                folder.Name.Equals("ZONES", StringComparison.OrdinalIgnoreCase) ||
                folder.Name.Equals("PAK", StringComparison.OrdinalIgnoreCase) ||
                folder.Name.Equals("CUTSCENES", StringComparison.OrdinalIgnoreCase))
            {
                return folder.Parent?.FullName;
            }
        }
        return null;
    }

    private static MeshChecksumTextureResolver? ReadBank(string data, Bank bank, CancellationToken token)
    {
        // The primary PAK declares the graphics entry with its full length, even when the pixels
        // physically reside in the sibling VRAM package. Only read that matching original occurrence.
        var main = FileSystemAssetSource.FindRelativeFile(data, $"PAK/{bank.Name}.pak.ps3");
        var twin = FileSystemAssetSource.FindRelativeFile(data, $"PAK/{bank.Name}_vram.pak.ps3");
        if (main is null || twin is null)
        {
            return null;
        }
        using var primary = ArchiveFileSystem.TryOpen(main);
        using var vram = ArchiveFileSystem.TryOpen(twin);
        if (primary?.Type != ArchiveAssetType.Pak || vram?.Type != ArchiveAssetType.Pak)
        {
            return null;
        }
        ArchiveEntry? Find(IArchiveFileSystem pak, uint type, uint key, uint parent)
        {
            var entries = pak.Entries.Where(e => !e.InCompanion && e.Size is > 0 and <= int.MaxValue &&
                (e.PakFlags & ~0x20u) == 0 && e.PakAssetChecksum == 0 && e.PakTypeHash == type &&
                e.PakFullNameChecksum == key && e.PakNameChecksum == bank.ShortKey && e.PakParentChecksum == parent);
            using var iterator = entries.GetEnumerator();
            if (!iterator.MoveNext())
            {
                return null;
            }
            var entry = iterator.Current;
            return iterator.MoveNext() ? null : entry;
        }
        var header = Find(primary, 0x8BFA5E8E, bank.DictionaryKey, 0);
        var declared = Find(primary, 0xEA151F1C, bank.VramKey, bank.DictionaryKey);
        var pixels = Find(vram, 0xEA151F1C, bank.VramKey, bank.DictionaryKey);
        if (header is null || pixels is null || declared is null || declared.Size != pixels.Size || declared.PakFlags != pixels.PakFlags)
        {
            return null;
        }
        token.ThrowIfCancellationRequested();
        var bytes = primary.ReadEntry(header);
        if (!NextGenTexFile.TryProbe(bytes, out var isPs3, out _) || !isPs3)
        {
            return null;
        }
        return NextGenSkinTextures.FromDecoded(NextGenTexFile.Parse(bytes, vram.ReadEntry(pixels)));
    }
}
