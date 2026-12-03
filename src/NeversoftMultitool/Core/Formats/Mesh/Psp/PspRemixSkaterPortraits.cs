// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture.Psp;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>Fixed Remix skaters from the original frontend with their loaded 2D select portraits.</summary>
internal static class PspRemixSkaterPortraits
{
    private const string Profile = "scripts/game/skater/skater_profile.qb";
    private const string Shop = "scripts/game/menu/skateshop.qb";
    private const string DefaultBoard = "models/skater_male/board_default.skin.psp";

    internal sealed record Actor(string Id, string Name, AssetSource Artwork, string DataDirectory)
    {
        internal PspRemixSkaterSelection? Model { get; init; }
        internal PspProject8SkaterSelection? Project8PortraitModel { get; init; }
        internal string? ModelOwner => Model?.Owner ?? Project8PortraitModel?.Owner;
        internal bool IsProject8 { get; init; }
    }

    internal static string? FindOwner(string path)
    {
        if (FindLooseOwner(path) is { } folder)
            return folder;
        if (PspRemixParkPaths.FindDisc(path) is not { } archive ||
            ArchiveAssetBackend.TryOpen(archive) is not { } backend) return null;
        using (backend.FileSystem)
        {
            return IsRemixDisc(backend, new PspRemixParkSources(backend)) ? archive : null;
        }
    }

    /// <summary>Opens one complete roster from the selected loose tree or its install's original disc.</summary>
    internal static IReadOnlyList<Actor>? ReadInstall(string input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var folder = FindLooseOwner(input);
        if (folder is not null && Read(new PspRemixParkSources(folder), folder, folder, token) is { Count: > 0 } loose)
        {
            return loose;
        }
        // FindDisc keeps an explicitly selected datap tree or profile scoped to its original owner.
        if (PspRemixParkPaths.FindDisc(input) is { } archive && ArchiveAssetBackend.TryOpen(archive) is { } backend)
        {
            using (backend.FileSystem)
            {
                var sources = new PspRemixParkSources(backend);
                if (IsRemixDisc(backend, sources))
                {
                    return Read(sources, Path.ChangeExtension(backend.ArchivePath, null), backend.ArchivePath, token);
                }
            }
        }
        return folder is null ? null : [];
    }

    private static string? FindLooseOwner(string path) =>
        FindData(path) is { } folder && FileSystemAssetSource.FindRelativeFile(folder, DefaultBoard) is not null ? folder : null;

    private static bool IsRemixDisc(ArchiveAssetBackend backend, PspRemixParkSources sources) =>
        PspRemixParkSources.IsDisc(backend) && sources.FindFile(Profile) is not null &&
        sources.FindFile(DefaultBoard) is not null;

    internal static string? FindData(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (Directory.Exists(full))
        {
            var profile = Path.GetFileName(full).Equals("datap", StringComparison.OrdinalIgnoreCase)
                ? FileSystemAssetSource.FindRelativeFile(full, Profile)
                : PspRemixParkPaths.FindUnderInstall(full, "datap/" + Profile);
            return profile is null ? null : PspRemixParkPaths.DataForMember(profile, Profile);
        }
        return File.Exists(full) && Path.GetFileName(full).Equals("skater_profile.qb", StringComparison.OrdinalIgnoreCase)
            ? PspRemixParkPaths.DataForMember(full, Profile) : null;
    }

    internal static IReadOnlyList<Actor> ReadFolder(string input, CancellationToken token) =>
        FindData(input) is { } root ? Read(new PspRemixParkSources(root), root, root, token) : [];

    internal static IReadOnlyList<Actor> ReadArchive(ArchiveAssetBackend backend, CancellationToken token)
    {
        if (!PspRemixParkSources.IsDisc(backend))
        {
            return [];
        }

        var sources = new PspRemixParkSources(backend);
        var data = Path.ChangeExtension(backend.ArchivePath, null);
        var remix = Read(sources, data, backend.ArchivePath, token);
        return remix.Count > 0 ? remix : PspProject8SkaterPortraits.Read(sources, data, token, modelOwner: backend.ArchivePath);
    }

    private static List<Actor> Read(PspRemixParkSources sources, string root, string owner, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (sources.FindFile(Profile) is not { } profile || sources.FindFile(Shop) is not { } shop ||
                PspRemixParkSigns.ReadSkaterIcons(sources, token) is not { } icons)
            {
                return [];
            }
            var rows = new List<Actor>();
            var models = PspRemixSkaterSelection.Reader(sources, owner, token);
            foreach (var actor in Thug2XbxSkaterRoster.Read(Buffered(profile), Buffered(shop), token))
            {
                token.ThrowIfCancellationRequested();
                if (actor.Hidden || actor.OpensPedMenu || !(actor.IsPro || actor.IsSecret) || actor.SelectIcon is not { } icon)
                {
                    continue;
                }
                try
                {
                    if (icons.Find(icon.Key, token) is { } image)
                    {
                        var original = image is BufferedAssetSource ? image : Buffered(image);
                        _ = ReadImage(original, token);
                        rows.Add(new Actor(actor.Id, actor.DisplayName, original, root) { Model = models(actor) });
                    }
                }
                catch (Exception error) when (PspRemixParkSources.OptionalFailure(error))
                {
                    // A missing or malformed original image disqualifies only its named card.
                }
            }
            return rows;

            BufferedAssetSource Buffered(AssetSource source) =>
                new(source.DisplayName, source.EntryName, PspRemixParkSources.ReadSmall(source, token));
        }
        catch (Exception error) when (PspRemixParkSources.OptionalFailure(error))
        {
            return [];
        }
    }

    internal static DecodedImage ReadImage(AssetSource source, CancellationToken token)
    {
        var bytes = PspRemixParkSources.ReadSmall(source, token);
        if (bytes.Length < 32 || BinaryPrimitives.ReadUInt32LittleEndian(bytes) != 2 || !PspImgFile.IsPspImg(bytes) ||
            BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8)) != 5 ||
            BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(12)) != 6)
        {
            throw new InvalidDataException($"Invalid Remix skater portrait '{source.DisplayName}'.");
        }
        var result = PspImgFile.Parse(bytes);
        token.ThrowIfCancellationRequested();
        if (!result.Success || result.Textures is not [{ Width: 32, Height: 64, Pixels: { Length: 8192 } rgba }])
        {
            throw new InvalidDataException(result.ErrorMessage ?? $"Invalid Remix skater portrait '{source.DisplayName}'.");
        }
        return new DecodedImage(32, 64, rgba);
    }
}
