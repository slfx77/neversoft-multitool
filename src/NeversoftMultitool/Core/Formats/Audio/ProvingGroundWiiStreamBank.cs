using Slfx77.Multitool.Core.IO;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Retains an original WAD with the selected retail language's HDP/HDS table.</summary>
internal sealed class ProvingGroundWiiStreamBank : IDisposable
{
    private const string WadName = "streamsn.wad";
    private const int MaximumIndexBytes = 1024 * 1024;
    private static readonly string[] IndexNames =
        ["streamsnef.hdp", "streamsnff.hdp", "streamsngf.hdp", "streamsnif.hdp", "streamsnsf.hdp"];

    private readonly FileStream _archive;
    private readonly ProvingGroundWiiStereoIndex _index;

    private ProvingGroundWiiStreamBank(FileStream archive, ProvingGroundWiiStereoIndex index, string hdpPath,
        string hdsPath, string wadPath)
    {
        _archive = archive;
        _index = index;
        IndexPath = hdpPath;
        WadPath = wadPath;
        ProtectedPaths = [hdpPath, hdsPath, wadPath];
    }

    internal string IndexPath { get; }
    internal string WadPath { get; }
    internal IReadOnlyList<string?> ProtectedPaths { get; }
    internal int Count => _index.Count;
    internal IEnumerable<ProvingGroundWiiStereoPair> Pairs => _index.EnumeratePairs();

    internal static bool HasIndexName(string path)
        => IndexNames.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>Finds retail index pairs beside the original carrier, in English-first order.</summary>
    internal static IReadOnlyList<string> FindIndexes(string wadPath, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!string.Equals(Path.GetFileName(wadPath), WadName, StringComparison.OrdinalIgnoreCase))
        {
            return [];
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(wadPath))!;
        var result = new List<string>();
        foreach (var name in IndexNames)
        {
            token.ThrowIfCancellationRequested();
            if (FileSystemAssetSource.FindRelativeFile(directory, name) is { } hdp &&
                FileSystemAssetSource.FindRelativeFile(directory, Path.ChangeExtension(name, ".hds")) is not null)
            {
                result.Add(hdp);
            }
        }

        return result;
    }

    internal static ProvingGroundWiiStreamBank Open(string hdpPath, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        hdpPath = Path.GetFullPath(hdpPath);
        if (!HasIndexName(hdpPath))
        {
            throw new InvalidDataException("Select a retail Proving Ground Wii streamsn?f.hdp index.");
        }

        var directory = Path.GetDirectoryName(hdpPath)!;
        var hdsPath = RequireCompanion(directory, Path.ChangeExtension(Path.GetFileName(hdpPath), ".hds"));
        var wadPath = RequireCompanion(directory, WadName);
        var archive = File.OpenRead(wadPath);
        try
        {
            if (!ProvingGroundWiiStereoIndex.TryRead(ReadIndex(hdpPath, token), ReadIndex(hdsPath, token),
                    archive.Length, out var index))
            {
                throw new InvalidDataException("The Wii stereo indexes and their WAD ranges do not agree.");
            }

            return new ProvingGroundWiiStreamBank(archive, index, hdpPath, hdsPath, wadPath);
        }
        catch
        {
            archive.Dispose();
            throw;
        }
    }

    internal bool TryGetPair(uint checksum, out ProvingGroundWiiStereoPair pair)
        => _index.TryGetPair(checksum, out pair);

    internal ProvingGroundWiiStereoSource CreateCue(ProvingGroundWiiStereoPair pair, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!_index.TryGetPair(pair.Master.Checksum, out var owned) || owned != pair)
        {
            throw new InvalidDataException("The stereo cue does not belong to this Wii stream bank.");
        }

        using var left = OpenChannel(pair.Master);
        using var right = OpenChannel(pair.Slave);
        var profile = WiiDspStereoWave.ReadChannelHeaders(left, right, token);
        return new ProvingGroundWiiStereoSource(this, pair, profile.SampleRate, profile.SampleCount);
    }

    internal Stream OpenChannel(ProvingGroundWiiStereoChannel channel)
        => new BufferedStream(new ReadOnlyFileRangeStream(_archive.SafeFileHandle, channel.Offset, channel.Length));

    public void Dispose() => _archive.Dispose();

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
}
