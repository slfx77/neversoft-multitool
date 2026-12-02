// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Localization;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>Plans separate cartridge destinations alongside an existing loose-audio folder batch.</summary>
internal sealed class NdsAudioFolderBatch
{
    private readonly string[] _sourcePaths;
    private readonly string[] _cartridges;

    internal NdsAudioFolderBatch(string[] sourcePaths)
    {
        _sourcePaths = sourcePaths;
        _cartridges = sourcePaths.Where(static file =>
                Path.GetExtension(file).Equals(".nds", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal).ToArray();
    }

    internal bool HasCartridges => _cartridges.Length > 0;

    internal int Export(string output, IReadOnlyList<string> looseStems, bool verbose, IStringCatalog catalog,
        CancellationToken token)
    {
        if (!HasCartridges)
        {
            return 0;
        }

        var stems = AudioOutputStemPlanner.Plan(_cartridges.Select(static file =>
            new AudioOutputStemInput(Path.GetFileName(file), Path.GetFileName(file))).ToArray());
        var used = new HashSet<string>(stems, StringComparer.OrdinalIgnoreCase);
        var result = 0;
        for (var index = 0; index < _cartridges.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var stem = stems[index];
            if (looseStems.Contains(stem, StringComparer.OrdinalIgnoreCase) || IsLooseOutput(stem, looseStems))
            {
                do
                {
                    stem += "_nds";
                } while (looseStems.Contains(stem, StringComparer.OrdinalIgnoreCase) || !used.Add(stem));
            }

            result |= NdsAudioCommand.Execute(_cartridges[index], Path.Combine(output, stem), verbose, catalog, token,
                _sourcePaths);
        }

        return result;
    }

    internal bool PreflightLooseOutputs(string output, IReadOnlyList<string> stems, IStringCatalog catalog,
        CancellationToken token)
    {
        if (!HasCartridges || !Directory.Exists(output))
        {
            return true;
        }

        try
        {
            // Loose formats may emit a primary file, additional tracks, or a sample directory under the same stem.
            foreach (var file in Directory.EnumerateFiles(output))
            {
                token.ThrowIfCancellationRequested();
                if (IsLooseOutput(Path.GetFileName(file), stems))
                {
                    TransactionalOutputFile.RejectSourceAliases(file, _cartridges, token);
                }
            }

            foreach (var stem in stems)
            {
                token.ThrowIfCancellationRequested();
                var directory = Path.Combine(output, stem);
                if (!Directory.Exists(directory))
                {
                    continue;
                }

                foreach (var file in Directory.EnumerateFiles(directory))
                {
                    token.ThrowIfCancellationRequested();
                    if (Path.GetExtension(file).Equals(".wav", StringComparison.OrdinalIgnoreCase))
                    {
                        TransactionalOutputFile.RejectSourceAliases(file, _cartridges, token);
                    }
                }
            }

            return true;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidDataException
                                        or ArgumentException or NotSupportedException)
        {
            token.ThrowIfCancellationRequested();
            AudioCommand.WriteMessage(catalog, "CLI.Audio.Error", Markup.Escape(failure.Message));
            return false;
        }
    }

    private static bool IsLooseOutput(string fileName, IReadOnlyList<string> stems)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (extension is not (".wav" or ".json"))
        {
            return false;
        }

        var name = Path.GetFileNameWithoutExtension(fileName);
        if (stems.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            return true;
        }

        var separator = name.LastIndexOf('_');
        return extension == ".wav" && separator >= 0 &&
               IsIndexedWaveSuffix(name.AsSpan(separator + 1)) &&
               stems.Contains(name[..separator], StringComparer.OrdinalIgnoreCase);
    }

    private static bool IsIndexedWaveSuffix(ReadOnlySpan<char> suffix)
    {
        if (suffix.StartsWith("track", StringComparison.OrdinalIgnoreCase))
        {
            var track = suffix[5..];
            return !track.IsEmpty && track[0] != '0' && track.IndexOfAnyExceptInRange('0', '9') < 0;
        }

        if (suffix.StartsWith("ch", StringComparison.OrdinalIgnoreCase))
        {
            var channel = suffix[2..];
            return channel.Length >= 2 && channel.IndexOfAnyExceptInRange('0', '9') < 0;
        }

        return suffix.Length >= 3 && suffix.IndexOfAnyExceptInRange('0', '9') < 0;
    }
}
