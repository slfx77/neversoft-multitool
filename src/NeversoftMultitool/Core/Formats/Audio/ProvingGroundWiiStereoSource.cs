using NeversoftMultitool.Core.BinaryIO;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>One stereo cue whose two original WAD ranges borrow the retained bank's lifetime.</summary>
internal sealed class ProvingGroundWiiStereoSource(ProvingGroundWiiStreamBank bank, ProvingGroundWiiStereoPair pair,
    int sampleRate, int frameCount) : AssetSource
{
    internal string IndexPath => bank.IndexPath;
    internal string WadPath => bank.WadPath;
    internal string Title => QbChecksum.TryResolve(pair.Master.Checksum) ?? $"{pair.Master.Checksum:X8}";
    internal long Length => (long)pair.Master.Length + pair.Slave.Length;
    internal int SampleRate => sampleRate;
    internal int FrameCount => frameCount;
    internal long WaveLength => 44L + FrameCount * 2L * sizeof(short);

    public override string EntryName { get; } = $"{pair.Master.Checksum:X8}.wav";
    public override string DisplayName => $"{IndexPath}::{EntryName}";

    internal void WriteWave(Stream destination, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var left = bank.OpenChannel(pair.Master);
        using var right = bank.OpenChannel(pair.Slave);
        WiiDspStereoWave.Write(destination, left, right, token);
    }

    public override byte[] ReadBytes() => ReadWaveBytes(CancellationToken.None);

    public override Stream OpenRead(CancellationToken cancellationToken = default)
        => new MemoryStream(ReadWaveBytes(cancellationToken), writable: false);

    public override bool CompanionExists(string nameWithExtension) => false;
    public override byte[]? TryReadCompanion(string nameWithExtension) => null;
    public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
        IReadOnlyList<string>? subdirs = null) => null;

    internal AudioConvertResult Export(string outputStem, string outputDirectory, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!WiiDspAudio.IsPlainOutputStem(outputStem))
        {
            return new AudioConvertResult { ErrorMessage = "Output stem must be a plain file-name stem." };
        }

        try
        {
            var outputPath = Path.Combine(outputDirectory, outputStem + ".wav");
            TransactionalOutputFile.WriteTransactionally(outputPath, bank.ProtectedPaths, stagedPath =>
            {
                using var output = new FileStream(stagedPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                WriteWave(output, token);
            }, token);
            return new AudioConvertResult { Success = true, SamplesWritten = 1 };
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                                      or ArgumentException or NotSupportedException)
        {
            token.ThrowIfCancellationRequested();
            return new AudioConvertResult { ErrorMessage = error.Message };
        }
    }

    private byte[] ReadWaveBytes(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var bytes = new byte[checked((int)WaveLength)];
        using var destination = new MemoryStream(bytes, writable: true);
        WriteWave(destination, token);
        if (destination.Position != bytes.Length)
        {
            throw new InvalidDataException("The stereo WAD range changed after cue discovery.");
        }

        return bytes;
    }
}
