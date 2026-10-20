using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool;

internal static partial class AudioConverterTabOperations
{
    internal static bool IsN64RomCandidate(string path) =>
        Path.GetExtension(path).Equals(".z64", StringComparison.OrdinalIgnoreCase);

    private static N64RomAudioSession RequireN64Session(AudioFileEntry parent) =>
        parent.N64Session ?? throw new InvalidDataException("N64 audio requires its complete ROM context.");

    private static List<AudioSampleEntry> EnumerateN64Children(AudioFileEntry parent,
        CancellationToken cancellationToken)
    {
        return RequireN64Session(parent).Enumerate(cancellationToken).Select(entry => new AudioSampleEntry
        {
            Parent = parent,
            SampleIndex = entry.Id.Index,
            N64Entry = entry,
            SampleName = entry.Name,
            Encoding = entry.IsSilentReference ? "N64 silent cue reference" : "N64 effect reference",
            SampleRate = entry.SampleRateHz,
            Channels = entry.ChannelCount,
            DataSize = entry.EncodedBytes,
            DurationSeconds = entry.DurationSeconds
        }).ToList();
    }

    private static AudioConvertResult ConvertN64Rom(AudioFileEntry parent, string outputDirectory,
        string outputStem, CancellationToken cancellationToken) =>
        N64AudioOutput.ExportAll(RequireN64Session(parent), Path.Combine(outputDirectory, outputStem),
            ProtectedN64Sources(parent.Source), cancellationToken);

    private static string? ConvertN64Preview(AudioSampleEntry sample, string tempDirectory,
        CancellationToken cancellationToken)
    {
        if (sample.N64Entry is not { IsPlayable: true } entry)
        {
            return null;
        }

        string? output = null;
        RequireN64Session(sample.Parent).ConsumePreparedRender(entry.Id, (prepared, token) =>
        {
            var directory = Path.Combine(tempDirectory, Guid.NewGuid().ToString("N"));
            output = N64AudioOutput.ResolveOutputPath(directory, entry.OutputRelativePath);
            N64AudioOutput.WritePreparedRender(prepared, output, ProtectedN64Sources(sample.Parent.Source), token);
        }, cancellationToken);
        return output;
    }

    private static string?[] ProtectedN64Sources(AssetSource source) => source switch
    {
        ArchiveAssetSource archive => [archive.Backend.ArchivePath],
        _ => [source.FileSystemPath]
    };
}
