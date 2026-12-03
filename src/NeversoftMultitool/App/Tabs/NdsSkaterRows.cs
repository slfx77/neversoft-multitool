// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Nds;

namespace NeversoftMultitool;

/// <summary>A playable DS profile alongside its independently browsable cartridge mesh members.</summary>
internal static class NdsSkaterRows
{
    internal static MeshFileEntry? Create(NdsSkaterCatalog.Entry actor, string? folder)
    {
        if (actor.PoseClipIndex is null) return null;
        var gob = actor.Source.Backend;
        var relativeCart = folder is null ? "" : Path.GetRelativePath(folder, gob.ArchivePath) + "::";
        return new MeshFileEntry
        {
            FileName = actor.DisplayName,
            FilePath = gob.ArchivePath + "::skaters/" + actor.Id,
            RelativePath = relativeCart + actor.DisplayName,
            Format = "DS Skater",
            Source = actor.Source,
            NdsSkater = actor,
            ObjectCount = actor.UncompressedParts?.Count ?? 2,
            MeshCount = 0,
            IsChecked = false
        };
    }
}
