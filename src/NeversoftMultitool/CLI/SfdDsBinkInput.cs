// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Localization;

namespace NeversoftMultitool.CLI;

/// <summary>Exports Nitro filesystem Bink movies while retaining their original cartridge.</summary>
internal static class SfdDsBinkInput
{
    internal readonly record struct BatchResult(int Found, int Converted, string? ErrorMessage = null);

    internal static BatchResult Export(string input, string? entryPath, string output,
        Func<string, string, CancellationToken, SfdConvertResult>? convertOverride, IStringCatalog catalog,
        Action<string, SfdConvertResult> completed, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (!OrdinalFileName.HasExtension(input, ".nds"))
            {
                throw new ArgumentException(catalog.GetString("CLI.Video.Sfd.EntryNeedsCartridge"));
            }
            var path = entryPath is null ? null : GetEntryPath(entryPath, catalog);

            return NdsCartridgeInputs.Run<BatchResult>(inputs =>
            {
                var cartridge = ArchiveAssetBackend.TryOpen(input);
                if (cartridge is not null)
                {
                    inputs.Add(new ExploreArchiveOwner(cartridge.FileSystem));
                }
                token.ThrowIfCancellationRequested();
                if (cartridge?.Type != ArchiveAssetType.Nds)
                {
                    throw new InvalidDataException(catalog.Format("CLI.Video.Sfd.EntryInvalidCartridge", input));
                }

                ArchiveEntry[] entries = path is not null
                    ? [NdsCartridgeInputs.FindOccurrence(cartridge, path, catalog, token)]
                    : cartridge.Entries.Where(entry => OrdinalFileName.HasExtension(entry.Name, ".bik"))
                        .OrderBy(entry => entry.FullName, StringComparer.Ordinal).ToArray();
                token.ThrowIfCancellationRequested();
                if (entries.Length == 0)
                {
                    return new(0, 0);
                }
                if (path is null && convertOverride is null && SfdConverter.FindFfmpeg(token) is null)
                {
                    return new(entries.Length, 0, catalog.GetString("CLI.Video.Sfd.CartridgeFfmpegMissing"));
                }

                var stems = VideoOutputStemPlanner.Plan(entries
                    .Select(entry => new VideoOutputStemInput(entry.Name, entry.FullName)).ToArray());
                foreach (var stem in stems)
                {
                    TransactionalOutputFile.RejectSourceAliases(Path.Combine(output, stem + ".mp4"),
                        [cartridge.ArchivePath], token);
                }

                var converted = 0;
                for (var index = 0; index < entries.Length; index++)
                {
                    var entry = entries[index];
                    var source = new ArchiveAssetSource(cartridge, entry);
                    var stem = stems[index];
                    SfdConvertResult? result = null;
                    SfdCommand.ExecuteWithInputRetirement(() => result = VideoConversionOperation.ConvertEncodedSourceAsync(
                        source, entry.Name, output, outputStem: stem,
                        convert: convertOverride is null
                            ? null
                            : (staged, directory, _, _, cancellation) => convertOverride(staged, directory, cancellation),
                        cancellationToken: token).GetAwaiter().GetResult());
                    token.ThrowIfCancellationRequested();
                    converted += result!.Success ? 1 : 0;
                    completed(entry.FullName, result!);
                }
                return new(entries.Length, converted);
            }, SfdCommand.PendingRetirementDataKey);
        }
        catch (Exception failure) when (failure is (IOException or UnauthorizedAccessException or InvalidDataException
                                                    or ArgumentException or NotSupportedException) &&
                                        failure.Data[SfdCommand.PendingRetirementDataKey] is null)
        {
            token.ThrowIfCancellationRequested();
            return new(0, 0, failure.Message);
        }
    }

    private static string GetEntryPath(string entryPath, IStringCatalog catalog)
    {
        var path = AssetPath.Normalize(entryPath);
        if (string.IsNullOrWhiteSpace(path) || path.Contains("::", StringComparison.Ordinal))
        {
            throw new ArgumentException(catalog.GetString("CLI.Video.Sfd.EntryInvalid"));
        }
        if (!OrdinalFileName.HasExtension(path, ".bik"))
        {
            throw new ArgumentException(catalog.GetString("CLI.Video.Sfd.EntryUnsupported"));
        }
        return path;
    }
}
