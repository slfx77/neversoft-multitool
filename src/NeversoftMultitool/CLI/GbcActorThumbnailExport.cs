// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Gbc;
#if !WINDOWS_GUI
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
#endif
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Mobile;
#if !WINDOWS_GUI
using Slfx77.Multitool.Core.Assets;
#endif
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.CLI;

internal static class GbcActorThumbnailExport
{
    internal static async Task<int> RunAsync(string install, string directory, int size, TextWriter output,
        TextWriter error, CancellationToken token)
    {
        var cards = Read(install, token).Select(card => (card.Id, card.Image)).ToList();
        if (cards.Count == 0)
        {
            foreach (var actor in PspProject8SkaterPortraits.ReadInstall(install, token))
            {
                cards.Add((actor.Id, PspProject8SkaterPortraits.ReadImage(actor.Artwork, token)));
            }
        }

#if !WINDOWS_GUI
        if (cards.Count == 0 && PspRemixSkaterPortraits.ReadInstall(install, token) is { } remix)
        {
            foreach (var actor in remix)
            {
                token.ThrowIfCancellationRequested();
                cards.Add((actor.Id, PspRemixSkaterPortraits.ReadImage(actor.Artwork, token)));
            }
        }
#endif

        if (cards.Count == 0)
        {
            var target = Path.Combine(directory, "rider.png");
            IJ2meRiderPoseSource? rider = PgRiderThumbnailExport.TryOpen(install, token);
            rider ??= P8RiderThumbnailSource.TryOpen(install, token);
            rider ??= ThawRiderThumbnailSource.TryOpen(install, token);
            if (rider is not null)
            {
                rider.SavePng(target, ImageThumbnailFitter.Fit(rider.RenderDefault(token), size, token), token);
            }
            else
            {
#if WINDOWS_GUI
                return await ActorThumbnailExport.RunAsync(install, directory, size, output, error, token)
                    .ConfigureAwait(false);
#else
                if (await TryWriteProject8CollectionAsync(install, directory, size, output, token).ConfigureAwait(false))
                {
                    return 0;
                }
                await error.WriteLineAsync(CliHelp.Get("CLI.ActorThumbnails.Unsupported")).ConfigureAwait(false);
                return 2;
#endif
            }

            await output.WriteLineAsync(target).ConfigureAwait(false);
            await output.WriteLineAsync(CliHelp.Format("CLI.ActorThumbnails.Summary", 1, 1)).ConfigureAwait(false);
            return 0;
        }

        Directory.CreateDirectory(directory);
        foreach (var card in cards)
        {
            token.ThrowIfCancellationRequested();
            var target = Path.Combine(directory, card.Id + ".png");
            await WriteCardAsync(card.Image, target, size, output, token).ConfigureAwait(false);
        }
        output.WriteLine(CliHelp.Format("CLI.ActorThumbnails.Summary", cards.Count, cards.Count));
        return 0;
    }

#if !WINDOWS_GUI
    private static async Task<bool> TryWriteProject8CollectionAsync(string install, string directory, int size,
        TextWriter output, CancellationToken token)
    {
        if (!Directory.Exists(install) || PspRemixParkPaths.FindLooseSource(install) is not null ||
            PspRemixParkPaths.FindDisc(install) is not null)
        {
            return false;
        }

        await using var folder = new FolderAssetSource(install);
        var owners = new HashSet<string>(folder.PathComparer);
        var cards = new Dictionary<string, PspRemixSkaterPortraits.Actor>(folder.PathComparer);
        await foreach (var file in folder.EnumerateAsync(cancellationToken: token).ConfigureAwait(false))
        {
            if (!PspProject8SkaterPortraits.IsInstallMarker(Path.GetFileName(file.Reference.Path)) ||
                PspProject8SkaterPortraits.FindData(Path.Combine(install, file.Reference.Path)) is not { } data ||
                !owners.Add(data))
            {
                continue;
            }

            foreach (var actor in PspProject8SkaterPortraits.ReadInstall(data, token))
            {
                cards.Add(Path.Combine(data, actor.Id), actor);
            }
        }

        if (cards.Count == 0)
        {
            return false;
        }

        var sources = cards.Keys.Order(StringComparer.Ordinal).ToArray();
        var plans = MeshOutputPathPlanner.Plan(sources, path => cards[path].Id, install);
        foreach (var plan in plans)
        {
            token.ThrowIfCancellationRequested();
            var actor = cards[plan.File];
            var image = PspProject8SkaterPortraits.ReadImage(actor.Artwork, token);
            var target = Path.Combine(directory, plan.Subdirectory, plan.Stem + ".png");
            await WriteCardAsync(image, target, size, output, token).ConfigureAwait(false);
        }

        await output.WriteLineAsync(CliHelp.Format("CLI.ActorThumbnails.Summary", cards.Count, cards.Count)).ConfigureAwait(false);
        return true;
    }
#endif

    private static async Task WriteCardAsync(DecodedImage image, string path, int size, TextWriter output,
        CancellationToken token)
    {
        var fitted = ImageThumbnailFitter.Fit(image, size, token);
        await PngExporter.SavePngAsync(fitted, path, cancellationToken: token).ConfigureAwait(false);
        await output.WriteLineAsync(path).ConfigureAwait(false);
    }

    private static IReadOnlyList<GbcSkaterCards.Actor> Read(string input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Directory.Exists(input))
        {
            // A supplied build folder owns its loose cartridge. Mixed collection folders use the normal scanner.
            var cartridges = Directory.EnumerateFiles(input, "*.gbc", new EnumerationOptions
                { MatchCasing = MatchCasing.CaseInsensitive }).Take(2).ToArray();
            if (cartridges is not [var cartridge]) return [];
            try
            {
                return GbcSkaterCards.Read(new FileSystemAssetSource(cartridge), token);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                // This is an optional folder candidate. Other game sources in the folder can still contribute rows.
                return [];
            }
        }
        if (Path.GetExtension(input).Equals(".gbc", StringComparison.OrdinalIgnoreCase))
            return ReadCartridge(new FileSystemAssetSource(input), token);
        if (!Path.GetExtension(input).Equals(".zip", StringComparison.OrdinalIgnoreCase) ||
            ArchiveAssetBackend.TryOpenIncludingZip(input) is not { } archive) return [];
        using (archive.FileSystem)
        {
            var games = archive.Entries.Where(e => e.Name.EndsWith(".gbc", StringComparison.OrdinalIgnoreCase))
                .Take(2).ToArray();
            return games is [var game] ? ReadCartridge(new ArchiveAssetSource(archive, game), token) : [];
        }
    }

    private static IReadOnlyList<GbcSkaterCards.Actor> ReadCartridge(AssetSource source, CancellationToken token)
    {
        var cards = GbcSkaterCards.Read(source, token);
        return cards.Count > 0 ? cards : throw new InvalidDataException(
            CliHelp.Format("CLI.ActorThumbnails.UnsupportedGbc", source.DisplayName));
    }
}
