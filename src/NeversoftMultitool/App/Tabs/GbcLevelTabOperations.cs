using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Rendering.Level2d;

namespace NeversoftMultitool;

/// <summary>One 2D row per verified cartridge level, with no synthetic mesh counts.</summary>
internal static class GbcLevelTabOperations
{
    public static void ConfigureMapStateSelector(ComboBox selector, GbcLevel2DSource? level)
    {
        selector.Items.Clear();
        if (level == null || !level.MapStates.Any())
        {
            return;
        }

        var initial = new ComboBoxItem { Tag = level };
        LiveText.Bind(initial, ContentControl.ContentProperty, "Levels.MapState.Initial");
        selector.Items.Add(initial);
        foreach (var state in level.MapStates)
        {
            var item = new ComboBoxItem { Tag = state };
            if (state.TileStateIndex is { } tile)
            {
                LiveText.Bind(item, ContentControl.ContentProperty, "Levels.MapState.Tile", tile);
            }
            else if (state.IsGeneratedCopy)
            {
                LiveText.Bind(item, ContentControl.ContentProperty, "Levels.MapState.CopySequence");
            }
            else
            {
                LiveText.Bind(item, ContentControl.ContentProperty, "Levels.MapState.Copy", state.MapCopyContext);
            }
            selector.Items.Add(item);
        }
        selector.SelectedItem = initial;
    }

    public static (int Width, int Height) ExportPng(MeshFileEntry entry, GbcLevel2DSource level, Level2DLayer layer, string target,
        CancellationToken token = default)
    {
        if (entry.GbcLevelSource is not { } initial ||
            (!ReferenceEquals(initial, level) && !initial.MapStates.Contains(level)))
        {
            throw new ArgumentException("The selected GBC map state does not belong to this entry.", nameof(level));
        }
        var sourcePath = entry.Source.FileSystemPath ?? (entry.Source as ArchiveAssetSource)?.Backend.ArchivePath;
        using var heldSource = sourcePath == null
            ? null
            : new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (entry.Source.FileSystemPath != null && heldSource != null &&
            Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(heldSource)) != level.RomSha256)
        {
            throw new InvalidDataException("GBC cartridge changed after the level was scanned");
        }

        var sources = new List<string?> { sourcePath };
        if (sourcePath != null)
        {
            long bytes = 0;
            foreach (var adjacent in Directory.EnumerateFiles(Path.GetDirectoryName(Path.GetFullPath(sourcePath))!))
            {
                token.ThrowIfCancellationRequested();
                bytes += new FileInfo(adjacent).Length;
                if (sources.Count >= 4096 || bytes > 128 * 1024 * 1024)
                {
                    throw new InvalidDataException("GBC adjacent source inventory exceeds its bound");
                }

                sources.Add(adjacent);
            }
        }

        return level.WritePngWithDimensions(layer, target, sources, token);
    }

    public static List<MeshFileEntry> Scan(AssetSource source, string displayPath, string rootDir,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (source.FileSystemPath is { } path && new FileInfo(path).Length is not (1048576 or 2097152))
            {
                return [];
            }

            if (source is ArchiveAssetSource { Entry.Size: not (1048576 or 2097152) })
            {
                return [];
            }

            var rom = source.ReadBytes();
            if (!GbcLevel2DSource.IsSupported(rom))
            {
                return [];
            }

            var levels = GbcLevel2DSource.LoadLevels(rom, token);
            var parent = string.IsNullOrEmpty(rootDir) ? displayPath : Path.GetRelativePath(rootDir, displayPath);
            return levels.Select(level => new MeshFileEntry
            {
                FileName = level.EntryName,
                FilePath = $"{displayPath}::{level.EntryName}",
                RelativePath = $"{parent}::{level.DisplayName}",
                Format = $"{level.TitleLabel} GBC Level",
                ObjectCount = 0,
                MeshCount = 0,
                Source = source,
                GbcLevelSource = level
            }).ToList();
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
