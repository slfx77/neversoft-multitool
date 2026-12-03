// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>One original sound occurrence in the retained raw bank, with its authored decoder parameters.</summary>
internal sealed class NintendoSfxSampleSource(NintendoSfxBank bank, NintendoSfxSample sample, int index) : AssetSource
{
    internal NintendoSfxSample Sample => sample;
    internal int SampleRate => NintendoSfxBank.ResolveRate(sample);
    internal long EncodedSize => WiiDspAudio.HeaderSize + (long)sample.EncodedLength;
    internal string BankPath => bank.BankPath;
    internal IReadOnlyList<string?> ProtectedPaths => bank.ProtectedPaths;

    public override string EntryName { get; } = FormattableString.Invariant($"{bank.Name}_{sample.Checksum:X8}_{index:D3}.dsp");
    public override string DisplayName => $"{BankPath}::{EntryName}";

    public override Stream OpenRead(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return bank.OpenSample(sample);
    }

    public override byte[] ReadBytes()
    {
        using var input = OpenRead();
        var bytes = new byte[checked((int)EncodedSize)];
        input.ReadExactly(bytes);
        return bytes;
    }

    internal AudioConvertResult Export(string outputStem, string outputDirectory, CancellationToken token)
        => bank.Export(sample, outputStem, outputDirectory, token);

    public override bool CompanionExists(string nameWithExtension) => false;
    public override byte[]? TryReadCompanion(string nameWithExtension) => null;
    public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
        IReadOnlyList<string>? subdirs = null) => null;
}
