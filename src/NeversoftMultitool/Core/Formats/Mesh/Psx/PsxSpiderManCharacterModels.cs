// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>Binds an original biography name to its same-owner retail character model.</summary>
internal static class PsxSpiderManCharacterModels
{
    internal const string DiscName = "CD.WAD";
    private const string BioName = PsxSpiderManCharacterBio.FileName;
    private static readonly string[] RetailBoots = ["SLUS_008.75", "SLES_036.23", "SLUS_013.78"];
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    internal sealed record Model(PsxSpiderManCharacterBio.Entry Identity, AssetSource Source);

    internal static bool IsRetailBoot(string file) => RetailBoots.Contains(Path.GetFileName(file), Names);

    internal static IReadOnlyList<Model> ReadLoose(string install, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!HasRetailBoot(install) ||
            FileSystemAssetSource.FindRelativeFile(install, "CD/" + BioName) is not { } file)
        {
            return [];
        }

        var directory = Path.GetDirectoryName(file)!;
        return Read(new FileSystemAssetSource(file), name =>
            FileSystemAssetSource.FindRelativeFile(directory, name) is { } path ? new FileSystemAssetSource(path) : null, token);
    }

    /// <summary>The caller retains the archive and its entry table for all returned sources.</summary>
    internal static IReadOnlyList<Model> ReadArchive(ArchiveAssetBackend archive, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (archive.Type != ArchiveAssetType.Wad || archive.FileSystem.Parent is not null ||
            !Names.Equals(Path.GetFileName(archive.ArchivePath), DiscName) ||
            !HasRetailBoot(Path.GetDirectoryName(archive.ArchivePath)!) ||
            FindMember(BioName) is not { } bio)
        {
            return [];
        }
        return Read(bio, FindMember, token);

        ArchiveAssetSource? FindMember(string name)
        {
            var matches = archive.FindAllByName(name).Where(entry => Names.Equals(entry.FullName, name)).Take(2).ToArray();
            return matches is [{ IsCompressed: false, Size: > 0 } entry] ? new ArchiveAssetSource(archive, entry) : null;
        }
    }

    private static bool HasRetailBoot(string install) =>
        RetailBoots.Any(name => FileSystemAssetSource.FindRelativeFile(install, name) is not null);

    private static List<Model> Read(AssetSource bio, Func<string, AssetSource?> findModel, CancellationToken token)
    {
        try
        {
            var characters = PsxSpiderManCharacterBio.Read(bio, token);
            var models = new List<Model>(characters.Count);
            foreach (var character in characters)
            {
                token.ThrowIfCancellationRequested();
                if (findModel(character.Id + ".psx") is { } model)
                {
                    models.Add(new Model(character, model));
                }
            }
            return models;
        }
        catch (Exception failure) when (ArchiveFileSystem.IsUnmarkedInputFailure(failure) &&
            failure is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return [];
        }
    }
}
