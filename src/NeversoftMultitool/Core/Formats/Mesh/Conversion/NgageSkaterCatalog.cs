// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Finds the original self-contained character-select banks in the N-Gage archive.</summary>
internal static class NgageSkaterCatalog
{
    private static readonly (string Id, string Name)[] Names =
    [
        ("hawk", "Tony Hawk"), ("burnq", "Bob Burnquist"), ("campb", "Kareem Campbell"),
        ("glif", "Rune Glifberg"), ("lasek", "Bucky Lasek"), ("muska", "Chad Muska"),
        ("rowley", "Geoff Rowley"), ("rynld", "Andrew Reynolds"), ("steamr", "Elissa Steamer"),
        ("thomas", "Jamie Thomas"), ("fatcop", "Officer Dick")
    ];

    internal sealed record Entry(string Id, string Name, ArchiveAssetSource Source);

    internal static string? FindArchivePath(string input)
    {
        if (File.Exists(input))
        {
            return NgageLevelCatalog.IsArchiveName(Path.GetFileName(input)) ? Path.GetFullPath(input) : null;
        }
        if (!Directory.Exists(input))
        {
            return null;
        }

        var root = Path.GetFullPath(input);
        return FileSystemAssetSource.FindRelativeFile(root, "game_data.dz") ??
            FileSystemAssetSource.FindRelativeFile(root, "system/apps/tonyhawk/game_data.dz") ??
            FileSystemAssetSource.FindRelativeFile(root, "Contents/system/apps/tonyhawk/game_data.dz");
    }

    internal static IEnumerable<Entry> ReadArchive(ArchiveAssetBackend archive, CancellationToken token)
    {
        if (archive.Type != ArchiveAssetType.Dtrz || archive.FileSystem.Parent is not null ||
            !NgageLevelCatalog.IsArchiveName(Path.GetFileName(archive.ArchivePath)))
        {
            yield break;
        }

        foreach (var (id, name) in Names)
        {
            token.ThrowIfCancellationRequested();
            if (PsxSkaterSelectPose.GetBankFileName(id + ".psx") is not { } bank)
            {
                continue;
            }
            var matches = archive.FindAllByName(bank)
                .Where(entry => entry.FullName.Equals(bank, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (matches is [var member] && member.Size is > 0 and <= NgageStartupScene.MaxResourceBytes)
            {
                yield return new Entry(id, name, new ArchiveAssetSource(archive, member));
            }
        }
    }

    // Header, rig, exact body part IDs and 29-frame source clip are checked by the shared PSX bank reader.
    internal static PsxAnimationClip? ReadSelectClip(Entry actor, CancellationToken token) =>
        PsxSkaterSelectPose.TryRead(actor.Source, token) is { } animation
            ? new PsxAnimationClip(PsxSkaterSelectPose.ClipName, animation)
            : null;
}
