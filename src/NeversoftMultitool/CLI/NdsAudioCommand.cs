// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Localization;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

internal static class NdsAudioCommand
{
    private sealed record CartridgeAudioEntry(ArchiveAssetSource Source, string RelativePath, string Format);

    internal static int Execute(string input, string output, bool verbose, IStringCatalog catalog,
        CancellationToken token, IReadOnlyList<string?>? sourcePaths = null)
        => NdsCartridgeInputs.Run(
            inputs => ExportCartridgeAudio(input, output, verbose, catalog, inputs, sourcePaths, token),
            AudioCommand.PendingRetirementDataKey);

    private static int ExportCartridgeAudio(string input, string output, bool verbose, IStringCatalog catalog,
        List<IAsyncDisposable> inputs, IReadOnlyList<string?>? sourcePaths, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var cartridge = ArchiveAssetBackend.TryOpen(input);
        if (cartridge is not null)
        {
            inputs.Add(new ExploreArchiveOwner(cartridge.FileSystem));
        }
        token.ThrowIfCancellationRequested();
        if (cartridge?.Type != ArchiveAssetType.Nds)
        {
            AudioCommand.WriteMessage(catalog, "CLI.Audio.NdsInvalidCartridge", Markup.Escape(input));
            return 1;
        }

        var files = FindCartridgeAudio(cartridge, inputs, token);
        if (files.Count == 0)
        {
            AudioCommand.WriteMessage(catalog, "CLI.Audio.NdsNoFiles");
            return 0;
        }

        var stems = AudioOutputStemPlanner.Plan(files
            .Select(file => new AudioOutputStemInput(file.Source.EntryName, file.RelativePath))
            .ToArray());
        // In folder mode, any selected input may have a link or copy at a planned WAV destination.
        var protectedSources = sourcePaths ?? [cartridge.ArchivePath];
        try
        {
            foreach (var stem in stems)
            {
                token.ThrowIfCancellationRequested();
                var destination = Path.Combine(output, stem + ".wav");
                if (sourcePaths is null || File.Exists(destination))
                {
                    TransactionalOutputFile.RejectSourceAliases(destination, protectedSources, token);
                }
            }

            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(output);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidDataException
                                        or ArgumentException or NotSupportedException)
        {
            token.ThrowIfCancellationRequested();
            AudioCommand.WriteMessage(catalog, "CLI.Audio.Error", Markup.Escape(failure.Message));
            return 1;
        }

        AudioCommand.WriteMessage(catalog, "CLI.Audio.Found", files.Count);
        var totals = new AudioCommand.ConversionTotals(verbose, catalog);
        for (var index = 0; index < files.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var file = files[index];
            var request = new AudioConversionRequest(file.Source, file.Source.EntryName, file.Format,
                output, stems[index]);
            totals.Observe(file.Source.EntryName, ConvertCartridgeAudio(request, token));
        }
        return totals.Complete(files.Count);
    }

    private static List<CartridgeAudioEntry> FindCartridgeAudio(ArchiveAssetBackend cartridge,
        List<IAsyncDisposable> inputs, CancellationToken token)
    {
        var files = new List<CartridgeAudioEntry>();
        var pending = new Queue<(ArchiveAssetBackend Archive, string Prefix)>();
        pending.Enqueue((cartridge, ""));
        while (pending.TryDequeue(out var container))
        {
            token.ThrowIfCancellationRequested();
            foreach (var entry in container.Archive.Entries)
            {
                token.ThrowIfCancellationRequested();
                var extension = Path.GetExtension(entry.Name).ToLowerInvariant();
                if (extension is ".swav" or ".strm" or ".hwas")
                {
                    var source = new ArchiveAssetSource(container.Archive, entry);
                    files.Add(new CartridgeAudioEntry(source, container.Prefix + entry.FullName,
                        extension[1..].ToUpperInvariant()));
                }
                else if ((extension is ".gob" or ".sdat")
                         && container.Archive.TryOpenNested(entry, token) is { } child)
                {
                    inputs.Add(new ExploreArchiveOwner(child.FileSystem));
                    pending.Enqueue((child, container.Prefix + entry.FullName + "/"));
                }
            }
        }
        token.ThrowIfCancellationRequested();
        return files;
    }

    private static AudioConvertResult ConvertCartridgeAudio(AudioConversionRequest request, CancellationToken token)
    {
        try
        {
            return AudioCommand.ExecuteWithInputRetirement(() => AudioConversionOperations.Execute(request, token));
        }
        catch (Exception failure) when (failure is not OperationCanceledException
                                        && failure.Data[AudioCommand.PendingRetirementDataKey] is null)
        {
            token.ThrowIfCancellationRequested();
            return new AudioConvertResult { ErrorMessage = failure.Message };
        }
    }
}
