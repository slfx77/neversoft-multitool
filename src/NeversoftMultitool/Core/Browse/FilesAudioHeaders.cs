// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     The first-bytes test an Extract applies to a checked .dat or unnamed file before it sends the file to the audio
///     conversion, for the sounds the Audio view found only from their bytes: a mobile sound in a .dat (SMAF, MIDI,
///     Nokia ringtone, KVAG, Ogg, AMR or MP3) and, in an unnamed file, a Wii DSP stream or a VAG or raw SPU-ADPCM
///     stream (the PS2 music and voice streams). At most <see cref="PrefixBytes" /> are read, so a large file that is
///     not audio is never read whole; the audio conversion then decides from the whole file, as the Audio view's scan
///     did, and a file it does not take is copied as it is.
/// </summary>
internal static class FilesAudioHeaders
{
    /// <summary>How many bytes of a file the test reads at most: 256 SPU-ADPCM frames.</summary>
    internal const int PrefixBytes = 4096;

    private const int SpuFrameBytes = 16;

    /// <summary>
    ///     Whether a node is a file whose sound only its bytes can show: a loose file or an archive entry named .dat or
    ///     without extension that no media rule claims. A .dat has an archive name, so it is also an Archive until an
    ///     open finds it is none; its first bytes decide all the same.
    /// </summary>
    /// <param name="node">Any node.</param>
    /// <returns>True for such a file.</returns>
    /// <exception cref="ArgumentNullException">The node is null.</exception>
    internal static bool IsCandidate(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.Kind is BrowseNodeKind.File or BrowseNodeKind.Archive && node.Media == BrowseMedia.None &&
               node.Origin is SourceEntryOrigin or ArchiveEntryOrigin && IsCandidateName(node.Name);
    }

    /// <summary>Whether a name is one the test reads: .dat, or no extension at all.</summary>
    /// <param name="name">A file name or path.</param>
    /// <returns>True for .dat and for a name without an extension.</returns>
    /// <exception cref="ArgumentNullException">The name is null.</exception>
    internal static bool IsCandidateName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var extension = Path.GetExtension(name);
        return extension.Length == 0 || extension.Equals(".dat", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Reads the first bytes of a file and tests them (<see cref="IsAudioHeader" />).</summary>
    /// <param name="input">The file's bytes at their start; it is read, never disposed.</param>
    /// <param name="name">The file's name.</param>
    /// <param name="length">The file's length when the stream cannot tell it, else null.</param>
    /// <param name="token">Stops the read.</param>
    /// <returns>True when the first bytes are one of the sounds the test knows.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    internal static bool Read(Stream input, string name, long? length, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(name);
        var prefix = new byte[PrefixBytes];
        var read = 0;
        int count;
        while (read < prefix.Length && (count = input.Read(prefix, read, prefix.Length - read)) > 0)
        {
            token.ThrowIfCancellationRequested();
            read += count;
        }

        return IsAudioHeader(prefix.AsSpan(0, read), input.CanSeek ? input.Length : length, name);
    }

    /// <summary>
    ///     Whether a file's first bytes are a sound the Audio view admitted from its bytes: in a .dat, the magic of a
    ///     mobile format; in an unnamed file, a Wii DSP header that agrees with the file's length, or a VAG, KVAG or
    ///     raw SPU-ADPCM stream a whole number of 16-byte frames long whose first frames all have valid headers
    ///     (filter 0 to 4, shift 0 to 12, flags 0 to 7).
    /// </summary>
    /// <param name="prefix">The file's first bytes, at most <see cref="PrefixBytes" />.</param>
    /// <param name="length">The file's length, or null when unknown, which no unnamed stream passes.</param>
    /// <param name="name">The file's name.</param>
    /// <returns>True for such a header; the whole file is still read before it converts.</returns>
    /// <exception cref="ArgumentNullException">The name is null.</exception>
    internal static bool IsAudioHeader(ReadOnlySpan<byte> prefix, long? length, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (Path.GetExtension(name).Length != 0)
        {
            return SmafFile.HasMagic(prefix) || StandardMidiFile.HasMagic(prefix) || NokiaOtaAudio.HasMagic(prefix) ||
                   KvagAudio.HasMagic(prefix) || MobileAudioFormatSupport.StreamedContentFormat(prefix) is not null;
        }

        if (length is not { } size)
        {
            return false;
        }

        if (WiiDspAudio.HasStreamHeader(prefix, size))
        {
            return true;
        }

        return size > 0 && size % SpuFrameBytes == 0 && prefix.Length >= SpuFrameBytes &&
               (prefix.StartsWith("VAGp"u8) || KvagAudio.HasMagic(prefix) || HasSpuFrames(prefix));
    }

    /// <summary>Whether every whole 16-byte frame of the bytes has a valid SPU-ADPCM frame header.</summary>
    /// <param name="prefix">The bytes, from a frame boundary.</param>
    /// <returns>True when no frame names a filter above 4, a shift above 12 or a flag above 7.</returns>
    private static bool HasSpuFrames(ReadOnlySpan<byte> prefix)
    {
        for (var offset = 0; offset + SpuFrameBytes <= prefix.Length; offset += SpuFrameBytes)
        {
            var filterAndShift = prefix[offset];
            if (filterAndShift >> 4 > 4 || (filterAndShift & 0x0F) > 12 || prefix[offset + 1] > 7)
            {
                return false;
            }
        }

        return true;
    }
}
