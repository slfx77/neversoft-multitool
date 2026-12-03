using System.Globalization;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.QbKey;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Localization;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

internal static class ProvingGroundWiiAudioCommand
{
    private const int MaximumIndexBytes = 1024 * 1024;

    internal static bool IsInput(string path) => Path.GetFileName(path).ToLowerInvariant() is
        "streamsnef.hdp" or "streamsnff.hdp" or "streamsngf.hdp" or "streamsnif.hdp" or "streamsnsf.hdp";

    internal static int Execute(string input, string output, string? entry, IStringCatalog catalog,
        CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            input = Path.GetFullPath(input);
            var directory = Path.GetDirectoryName(input)!;
            var hdsName = Path.GetFileName(Path.ChangeExtension(input, ".hds"));
            var hds = RequireCompanion(directory, hdsName);
            var wad = RequireCompanion(directory, "streamsn.wad");
            using var archive = File.OpenRead(wad);
            if (!ProvingGroundWiiStereoIndex.TryRead(ReadIndex(input, token), ReadIndex(hds, token),
                    archive.Length, out var index))
            {
                throw new InvalidDataException("The Wii stereo indexes and their WAD ranges do not agree.");
            }

            if (entry is null)
            {
                AudioCommand.WriteMessage(catalog, "CLI.Audio.Found", index.Count);
                foreach (var pair in index.EnumeratePairs())
                {
                    token.ThrowIfCancellationRequested();
                    var key = pair.Master.Checksum;
                    var name = QbKey.TryResolve(key);
                    AnsiConsole.MarkupLine($"{key:X8}  {Markup.Escape(name ?? string.Empty)}");
                }

                return 0;
            }

            var checksum = ParseCueKey(entry);
            if (!index.TryGetPair(checksum, out var selected))
            {
                throw new InvalidDataException($"No active stereo pair matches cue {checksum:X8} in this index.");
            }

            var totals = new AudioCommand.ConversionTotals(verbose: false, catalog);
            var outputName = Path.Combine(output, $"{checksum:X8}.wav");
            TransactionalOutputFile.WriteTransactionally(outputName, [input, hds, wad], staged =>
            {
                using var left = OpenChannel(archive, selected.Master);
                using var right = OpenChannel(archive, selected.Slave);
                using var destination = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                WiiDspStereoWave.Write(destination, left, right, token);
            }, token);
            totals.Observe($"{checksum:X8}", new AudioConvertResult { Success = true, SamplesWritten = 1 });
            return totals.Complete(1);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                                      or ArgumentException or NotSupportedException)
        {
            token.ThrowIfCancellationRequested();
            AudioCommand.WriteMessage(catalog, "CLI.Audio.Error", Markup.Escape(error.Message));
            return 1;
        }
    }

    private static string RequireCompanion(string directory, string name)
        => FileSystemAssetSource.FindRelativeFile(directory, name)
           ?? throw new FileNotFoundException($"The original Wii stream companion '{name}' is missing.");

    private static byte[] ReadIndex(string path, CancellationToken token)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length is <= 0 or > MaximumIndexBytes)
        {
            throw new InvalidDataException($"The Wii stream index '{Path.GetFileName(path)}' has an invalid size.");
        }

        token.ThrowIfCancellationRequested();
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        token.ThrowIfCancellationRequested();
        return bytes;
    }

    private static uint ParseCueKey(string entry)
    {
        var prefixed = entry.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        var digits = prefixed ? entry.AsSpan(2) : entry.AsSpan();
        if (digits.Length == 8 && uint.TryParse(digits, NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture, out var checksum))
        {
            return checksum;
        }

        if (prefixed || entry.Length == 0 || entry.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
        {
            throw new InvalidDataException("Select a Wii stereo cue by its script name or eight-digit checksum.");
        }

        return QbKey.HashLower(entry);
    }

    private static Stream OpenChannel(FileStream archive, ProvingGroundWiiStereoChannel channel)
        => new BufferedStream(new ReadOnlyFileRangeStream(archive.SafeFileHandle, channel.Offset, channel.Length));
}
