// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Qb;
using Slfx77.Multitool.Core.IO;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Pairs a raw SFX bank with the exact script in the original extracted Nintendo game installation.</summary>
/// <remarks>
///     The bank keeps no file open: each sample read opens the bank for its own duration and refuses a bank whose
///     length is no longer the one its samples were read against, so a listing can outlive no handle.
/// </remarks>
internal sealed class NintendoSfxBank
{
    private const string Suffix = "_sfx.pak.ngc";
    private const int RetailDefaultRate = 22_050;
    private readonly long _length;

    private NintendoSfxBank(long length, string path, string name, IReadOnlyList<NintendoSfxSample> samples,
        IReadOnlyList<string?> protectedPaths)
    {
        _length = length;
        BankPath = path;
        Name = name;
        Samples = samples;
        ProtectedPaths = protectedPaths;
    }

    internal string Name { get; }
    internal string BankPath { get; }
    internal IReadOnlyList<NintendoSfxSample> Samples { get; }
    internal IReadOnlyList<string?> ProtectedPaths { get; }

    internal static bool HasBankName(string path) => path.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase);

    internal static NintendoSfxBank Open(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        path = Path.GetFullPath(path);
        var directory = new FileInfo(path).Directory;
        var sounds = directory?.Parent;
        if (!HasBankName(path) || directory?.Name.Equals("pak", StringComparison.OrdinalIgnoreCase) != true ||
            sounds?.Name.Equals("sounds", StringComparison.OrdinalIgnoreCase) != true || sounds.Parent is not { } root)
        {
            throw new InvalidDataException("Select an original sound bank under sounds/pak in its game installation.");
        }

        var profile = GetProfile(root.FullName);
        var bankName = Path.GetFileName(path)[..^Suffix.Length].ToLowerInvariant();
        if (bankName.Length == 0)
        {
            throw new InvalidDataException("The sound bank has no authored base name.");
        }
        var length = new FileInfo(path).Length;
        if (length == 0)
        {
            return new(length, path, bankName, [], [path, profile.Witness]);
        }

        var central = bankName == "global" ||
                      (profile.HasHeadzones && bankName.EndsWith("_headzone", StringComparison.Ordinal));
        var zone = $"worlds/worldzones/{bankName}";
        var relativePackage = central ? "pak/qb.pak.ngc" : $"{zone}/{bankName}{profile.ZoneSuffix}";
        var dataPath = FileSystemAssetSource.FindRelativeFile(root.FullName, relativePackage)
            ?? throw new InvalidDataException($"The sound bank's original metadata package '{relativePackage}' is missing.");
        var script = $"{(central ? "scripts/game/sounds" : zone)}/{bankName}_sfx_dat_ngc.qb.ngc";
        using var archive = ArchiveFileSystem.TryOpen(dataPath)
            ?? throw new InvalidDataException($"The sound metadata package '{relativePackage}' cannot be opened.");
        var entry = archive.FindByPath(script)
            ?? throw new InvalidDataException($"The original sound script '{script}' is missing from the metadata package.");
        using var metadata = archive.OpenRead(entry, token);
        var qb = QbFile.Parse(metadata, script, token);
        var samples = NintendoSfxBankMetadata.Read(qb, bankName, length, token);
        return new(length, path, bankName, samples,
            [path, dataPath, PakArchive.FindCompanionData(dataPath), profile.Witness]);
    }

    internal AudioConvertResult Export(NintendoSfxSample sample, string stem, string outputDirectory, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var source = OpenSample(sample);
        return WiiDspAudio.ConvertBankSample(source, stem, outputDirectory, ProtectedPaths, token);
    }

    internal NintendoSfxSampleSource GetSampleSource(int index) => new(this, Samples[index], index);

    internal static int ResolveRate(NintendoSfxSample sample) => sample.Frequency ?? RetailDefaultRate;

    /// <summary>Opens one sample's DSP stream, which owns the bank file it opened and closes it when disposed.</summary>
    /// <param name="sample">A sample of this bank.</param>
    /// <returns>The decoder header followed by the sample's bytes.</returns>
    /// <exception cref="InvalidDataException">The bank's length changed after its samples were read.</exception>
    /// <exception cref="IOException">The bank cannot be opened.</exception>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "The returned stream owns the file it opened; a failure before that disposes the file.")]
    internal Stream OpenSample(NintendoSfxSample sample)
    {
        var header = sample.CreateDecoderHeader(ResolveRate(sample));
        var file = File.OpenRead(BankPath);
        try
        {
            if (file.Length != _length)
            {
                throw new InvalidDataException("The sound bank changed after its samples were read.");
            }

            return new NintendoSfxSampleStream(new OwnedReadStream(
                new ReadOnlyFileRangeStream(file.SafeFileHandle, sample.Offset, sample.EncodedLength), file), header);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    private static (bool HasHeadzones, string ZoneSuffix, string Witness) GetProfile(string directory)
    {
        if (FileSystemAssetSource.FindRelativeFile(directory, "System/boot.bin") is { } boot &&
            ReadGameCubeTitle(boot))
        {
            return (false, ".apk.ngc", boot);
        }
        if (FileSystemAssetSource.FindRelativeFile(directory, "opening.bnr") is { } banner)
        {
            var title = ReadWiiTitle(banner);
            if (title == "TH Proving Ground")
            {
                return (false, ".pak.ngc", banner);
            }
            if (title == "Downhill Jam")
            {
                return (true, ".pak.ngc", banner);
            }
        }
        throw new NotSupportedException("The selected bank is outside an identified Nintendo game installation.");
    }

    private static bool ReadGameCubeTitle(string path)
    {
        using var input = File.OpenRead(path);
        Span<byte> header = stackalloc byte[0x40];
        return input.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length &&
               header[..6].SequenceEqual("GWJE52"u8) &&
               BinaryPrimitives.ReadUInt32BigEndian(header[0x1C..]) == 0xC2339F3D &&
               header[0x20..].StartsWith("Tony Hawk's American Wasteland\0"u8);
    }

    private static string? ReadWiiTitle(string path)
    {
        using var input = File.OpenRead(path);
        Span<byte> banner = stackalloc byte[0x104];
        return input.ReadAtLeast(banner, banner.Length, throwOnEndOfStream: false) == banner.Length &&
               banner.Slice(0x40, 4).SequenceEqual("IMET"u8)
            ? Encoding.BigEndianUnicode.GetString(banner[0xB0..]).TrimEnd('\0')
            : null;
    }
}
