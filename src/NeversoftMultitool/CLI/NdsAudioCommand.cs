// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Gob;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Localization;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

internal static class NdsAudioCommand
{
    private sealed record CartridgeAudioEntry(ArchiveAssetSource Source, string RelativePath, string Format);

    internal static int Execute(string input, string output, bool verbose, IStringCatalog catalog,
        CancellationToken token, IReadOnlyList<string?>? sourcePaths = null)
        => NdsCartridgeInputs.Run(
            inputs => ExportCartridgeAudio(input, output, verbose, catalog, inputs, sourcePaths, null, token),
            AudioCommand.PendingRetirementDataKey);

    internal static int ExecuteSelected(string input, string output, bool verbose, string entryPath,
        IStringCatalog catalog, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Path.GetExtension(input).Equals(".nds", StringComparison.OrdinalIgnoreCase))
        {
            AudioCommand.WriteMessage(catalog, "CLI.Audio.NdsEntryNeedsCartridge");
            return 1;
        }
        try
        {
            var selection = entryPath.Split("::", StringSplitOptions.None).Select(AssetPath.Normalize).ToArray();
            if (selection.Any(string.IsNullOrWhiteSpace))
            {
                throw new ArgumentException(catalog.GetString("CLI.Audio.NdsEntryInvalid"));
            }
            return NdsCartridgeInputs.Run(
                inputs => ExportCartridgeAudio(input, output, verbose, catalog, inputs, null, selection, token),
                AudioCommand.PendingRetirementDataKey);
        }
        catch (Exception failure) when (failure is (IOException or InvalidDataException or UnauthorizedAccessException
                                                   or ArgumentException or NotSupportedException) &&
                                        failure.Data[AudioCommand.PendingRetirementDataKey] is null)
        {
            token.ThrowIfCancellationRequested();
            AudioCommand.WriteMessage(catalog, "CLI.Audio.Error", Markup.Escape(failure.Message));
            return 1;
        }
    }

    private static int ExportCartridgeAudio(string input, string output, bool verbose, IStringCatalog catalog,
        List<IAsyncDisposable> inputs, IReadOnlyList<string?>? sourcePaths, string[]? selection, CancellationToken token)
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

        List<CartridgeAudioEntry> files = selection is null ? FindCartridgeAudio(cartridge, inputs, token)
            : [SelectCartridgeAudio(cartridge, selection, inputs, catalog, token)];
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

    private static CartridgeAudioEntry SelectCartridgeAudio(ArchiveAssetBackend cartridge, string[] selection,
        List<IAsyncDisposable> inputs, IStringCatalog catalog, CancellationToken token)
    {
        var container = cartridge;
        for (var index = 0; index < selection.Length - 1; index++)
        {
            var path = selection[index];
            var member = NdsCartridgeInputs.FindOccurrence(container, path, catalog, token);
            if (!IsAudioContainer(member))
            {
                throw new InvalidDataException(catalog.Format("CLI.Audio.NdsEntryContainer", path));
            }
            if (Path.GetExtension(member.Name).Equals(".gob", StringComparison.OrdinalIgnoreCase))
            {
                // The nested opener uses this same-directory index. Validate its identity before admission.
                _ = NdsCartridgeInputs.FindOccurrence(container, GobArchive.GetIndexPath(path).Replace('\\', '/'),
                    catalog, token);
            }
            var child = container.TryOpenNested(member, token)
                ?? throw new InvalidDataException(catalog.Format("CLI.Audio.NdsEntryContainer", path));
            inputs.Add(new ExploreArchiveOwner(child.FileSystem));
            container = child;
        }
        var entry = NdsCartridgeInputs.FindOccurrence(container, selection[^1], catalog, token);
        var format = AudioFormat(entry.Name)
            ?? throw new InvalidDataException(catalog.Format("CLI.Audio.NdsEntryUnsupported", entry.FullName));
        return new CartridgeAudioEntry(new ArchiveAssetSource(container, entry), string.Join('/', selection), format);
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
                if (AudioFormat(entry.Name) is { } format)
                {
                    var source = new ArchiveAssetSource(container.Archive, entry);
                    files.Add(new CartridgeAudioEntry(source, container.Prefix + entry.FullName, format));
                }
                else if (IsAudioContainer(entry)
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

    private static string? AudioFormat(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".swav" => "SWAV",
        ".strm" => "STRM",
        ".hwas" => "HWAS",
        _ => null
    };

    private static bool IsAudioContainer(ArchiveEntry entry) => Path.GetExtension(entry.Name).ToLowerInvariant()
        is ".gob" or ".sdat";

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
