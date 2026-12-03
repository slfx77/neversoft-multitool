// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>Metadata and source byte ranges from a Downhill Jam Wii ghost or superghost.</summary>
internal sealed record DhjWiiGhostFile(uint Id, uint HeaderWord08, int MetadataBytes, int AppearanceBytes,
    int ReplayBytes, IReadOnlyList<QbStructBuffer.Component> Metadata)
{
    private const int HeaderSize = 32;
    internal const int FileSize = 65536;
    private const uint GhostIdKey = 0x677CC9B5;
    // Names from the retail debugger_names.dbg dictionary.
    internal const uint PlayerNameKey = 0x9196D920;
    internal const uint ScoreKey = 0xCD66C8AE;

    internal int AppearanceOffset => HeaderSize + MetadataBytes;
    internal int ReplayOffset => AppearanceOffset + AppearanceBytes;

    /// <summary>Reads only the original header and complete bounded QB structure.</summary>
    internal static DhjWiiGhostFile Read(Stream source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!source.CanRead || !source.CanSeek || source.Position != 0 || source.Length != FileSize)
        {
            throw new InvalidDataException("Expected one original 65,536-byte Downhill Jam Wii ghost.");
        }

        Span<byte> header = stackalloc byte[HeaderSize];
        source.ReadExactly(header);
        Span<uint> words = stackalloc uint[HeaderSize / sizeof(uint)];
        for (var i = 0; i < words.Length; i++)
        {
            words[i] = BinaryPrimitives.ReadUInt32BigEndian(header[(i * sizeof(uint))..]);
        }
        if (words[0] != 16 || words[1] != HeaderSize || words[3] != FileSize)
        {
            throw new InvalidDataException("Invalid Downhill Jam Wii ghost header.");
        }
        var id = words[4];
        var metadataLength = words[5];
        var appearanceLength = words[6];
        var replayLength = words[7];
        if (metadataLength == 0 || appearanceLength == 0 || replayLength == 0 || replayLength % 20 != 0 ||
            HeaderSize + (ulong)metadataLength + appearanceLength + replayLength > FileSize)
        {
            throw new InvalidDataException("Invalid Downhill Jam Wii ghost metadata or replay range.");
        }

        var encodedMetadata = new byte[(int)metadataLength];
        source.ReadExactly(encodedMetadata);
        token.ThrowIfCancellationRequested();
        var metadata = QbStructBuffer.Parse(encodedMetadata);
        if (metadata.Count != 8 || metadata.Select(field => field.NameChecksum).Distinct().Count() != 8 ||
            !metadata.All(field => IsKnownField(field, id)))
        {
            throw new InvalidDataException("Invalid Downhill Jam Wii ghost metadata fields or ID.");
        }
        return new DhjWiiGhostFile(id, words[2], (int)metadataLength, (int)appearanceLength, (int)replayLength,
            metadata.AsReadOnly());
    }

    private static bool IsKnownField(QbStructBuffer.Component field, uint id) => field.NameChecksum switch
    {
        GhostIdKey => field.IsNameValue && field.Value is uint key && key == id,
        0xF643BDFD => field.IsNameValue && field.Value is uint,
        0x15688AD7 or 0x814F7F9C or 0xDD317FD5 or 0xED488C02 => field.Value is int,
        var key when key == PlayerNameKey => field.Value is string,
        var key when key == ScoreKey => field.Value is int,
        _ => false
    };
}
