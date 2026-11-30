// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Gbc;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Mobile;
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

        if (cards.Count == 0)
        {
            var target = Path.Combine(directory, "rider.png");
            if (PgRiderThumbnailExport.TryOpen(install, token) is { } provingGround)
            {
                provingGround.SavePng(target, ImageThumbnailFitter.Fit(provingGround.RenderDefault(token), size, token), token);
            }
            else if (P8RiderThumbnailSource.TryRender(install, token) is { } project8)
            {
                var image = ImageThumbnailFitter.Fit(project8.Image, size, token);
                TransactionalOutputFile.WriteTransactionally(target, [project8.ProtectedPath],
                    temporary => File.WriteAllBytes(temporary, PngExporter.Encode(image, token)), token);
            }
            else
            {
#if WINDOWS_GUI
                return await ActorThumbnailExport.RunAsync(install, directory, size, output, error, token)
                    .ConfigureAwait(false);
#else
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
            var image = ImageThumbnailFitter.Fit(card.Image, size, token);
            await PngExporter.SavePngAsync(image, target, cancellationToken: token).ConfigureAwait(false);
            output.WriteLine(target);
        }
        output.WriteLine(CliHelp.Format("CLI.ActorThumbnails.Summary", cards.Count, cards.Count));
        return 0;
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
